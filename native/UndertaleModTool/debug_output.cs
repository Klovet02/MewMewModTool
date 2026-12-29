using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace UndertaleModTool;

internal static class DebugOutput
{
    private const uint ExceptionDebugEvent = 1;
    private const uint CreateProcessDebugEvent = 3;
    private const uint ExitProcessDebugEvent = 5;
    private const uint LoadDllDebugEvent = 6;
    private const uint OutputDebugStringEvent = 8;
    private const uint ExceptionBreakpoint = 0x80000003;
    private const uint DbgContinue = 0x00010002;
    private const uint DbgExceptionNotHandled = 0x80010001;
    private const uint ProcessVmRead = 0x0010;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    internal static Task follow_chain(int processId, string executablePath, Task lifetime, Action<string> append, bool follow_replacements = true)
    {
        if (!OperatingSystem.IsWindows() || processId <= 0)
            return Task.CompletedTask;
        return Task.Factory.StartNew(() =>
        {
            var seen = new HashSet<int>();
            int current = processId;
            bool replacement = false;
            try
            {
                while (!lifetime.IsCompleted && current > 0)
                {
                    seen.Add(current);
                    bool exited = GetMatchingProcessIds(executablePath).Contains(current) &&
                        listen_process(current, executablePath, lifetime, append, replacement, follow_replacements);
                    if (!follow_replacements || lifetime.IsCompleted)
                        break;
                    if (exited)
                        append("[MewMew] Debugged DELTARUNE PID " + current + " exited. Waiting for game_change replacement..." + Environment.NewLine);
                    current = wait_replacement(executablePath, seen, lifetime);
                    if (current > 0)
                    {
                        append("[MewMew] Following game_change to DELTARUNE PID " + current + "." + Environment.NewLine);
                        replacement = true;
                    }
                }
            }
            catch (Exception ex)
            {
                error_log.Report(nameof(follow_chain) + ": ", ex);
            }
        }, default, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    internal static HashSet<int> GetMatchingProcessIds(string targetPath)
    {
        var result = new HashSet<int>();
        string root = Path.GetDirectoryName(Path.GetFullPath(targetPath));
        foreach (Process process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(targetPath)))
        {
            using (process)
            {
                try
                {
                    string path = process.MainModule?.FileName;
                    if (string.IsNullOrWhiteSpace(path))
                        continue;
                    path = Path.GetFullPath(path);
                    string directory = Path.GetDirectoryName(path);
                    if (string.Equals(path, targetPath, StringComparison.OrdinalIgnoreCase) ||
                        (string.Equals(Path.GetFileName(path), "DELTARUNE.exe", StringComparison.OrdinalIgnoreCase) &&
                         TempRunFiles.ChapterDirectory.IsMatch(Path.GetFileName(directory) ?? "") &&
                         string.Equals(Path.GetDirectoryName(directory), root, StringComparison.OrdinalIgnoreCase)))
                        result.Add(process.Id);
                }
                catch (Exception ex)
                {
                    error_log.Report(nameof(GetMatchingProcessIds) + ": ", ex);
                }
            }
        }
        return result;
    }

    private static int wait_replacement(string executablePath, HashSet<int> seen, Task lifetime)
    {
        while (!lifetime.IsCompleted)
        {
            foreach (int pid in GetMatchingProcessIds(executablePath))
                if (!seen.Contains(pid))
                    return pid;
            lifetime.Wait(15);
        }
        return 0;
    }

    private static bool listen_process(int processId, string executablePath, Task lifetime, Action<string> append, bool surfaceDebugOutput, bool follow_replacements)
    {
        string target = follow_replacements ? "DELTARUNE" : Path.GetFileNameWithoutExtension(executablePath);
        bool attached = false;
        IntPtr readHandle = IntPtr.Zero;
        bool initialBreakpointHandled = false;
        bool rawCrashOutput = false;
        try
        {
            if (Marshal.OffsetOf<DEBUG_EVENT>(nameof(DEBUG_EVENT.u)).ToInt32() != 16 || Marshal.SizeOf<DEBUG_EVENT>() != 176)
                throw new InvalidOperationException("Windows debugger structure layout mismatch");
            append("[MewMew] Calling DebugActiveProcess(" + processId + ")..." + Environment.NewLine);
            if (!DebugActiveProcess((uint)processId))
            {
                int error = Marshal.GetLastWin32Error();
                append("[MewMew] DebugActiveProcess failed for " + target + " (Win32 " + error + ")." + Environment.NewLine);
                return false;
            }
            attached = true;
            bool capture = DebugSetProcessKillOnExit(false);
            if (!capture)
                error_log.Report(nameof(DebugSetProcessKillOnExit) + ": ", new Win32Exception(Marshal.GetLastWin32Error()));
            if (capture)
            {
                readHandle = OpenProcess(ProcessVmRead | ProcessQueryLimitedInformation, false, (uint)processId);
                capture = readHandle != IntPtr.Zero;
                if (!capture)
                    append("[MewMew] Windows debugger attached, but OpenProcess for debug-string reads failed (Win32 " + Marshal.GetLastWin32Error() + ")." + Environment.NewLine);
            }
            if (capture)
            {
                append(Environment.NewLine + "--- " + target + " debugger output" + (surfaceDebugOutput ? " (game_change)" : "") + " ---" + Environment.NewLine);
                append("[MewMew] Attached Windows debugger to PID " + processId + " for OutputDebugString capture." + Environment.NewLine);
                append("Debug target: " + executablePath + Environment.NewLine);
            }
            while (!lifetime.IsCompleted)
            {
                if (!capture)
                {
                    if (DebugActiveProcessStop((uint)processId))
                    {
                        attached = false;
                        return false;
                    }
                    error_log.Report(nameof(DebugActiveProcessStop) + ": ", new Win32Exception(Marshal.GetLastWin32Error()));
                }
                if (!WaitForDebugEvent(out DEBUG_EVENT debugEvent, 100))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == 0 || error == 121 || error == 258)
                        continue;
                    append("[MewMew] WaitForDebugEvent failed (Win32 " + error + ")." + Environment.NewLine);
                    break;
                }
                uint status = DbgContinue;
                bool exited = debugEvent.dwDebugEventCode == ExitProcessDebugEvent;
                try
                {
                    switch (debugEvent.dwDebugEventCode)
                    {
                        case OutputDebugStringEvent when capture:
                            append_debug(readHandle, debugEvent.u.DebugString, surfaceDebugOutput, ref rawCrashOutput, append);
                            break;
                        case ExceptionDebugEvent:
                            if (debugEvent.u.ExceptionCode == ExceptionBreakpoint && !initialBreakpointHandled)
                                initialBreakpointHandled = true;
                            else
                                status = DbgExceptionNotHandled;
                            break;
                        case CreateProcessDebugEvent:
                        case LoadDllDebugEvent:
                            CloseIfValid(debugEvent.u.FirstHandle);
                            break;
                    }
                }
                catch (Exception ex)
                {
                    error_log.Report(nameof(listen_process) + ": ", ex);
                }
                if (!ContinueDebugEvent(debugEvent.dwProcessId, debugEvent.dwThreadId, status))
                {
                    append("[MewMew] ContinueDebugEvent failed (Win32 " + Marshal.GetLastWin32Error() + ")." + Environment.NewLine);
                    break;
                }
                if (exited)
                {
                    attached = false;
                    append("[MewMew] " + target + " debugger output process exited (PID " + processId + ")." + Environment.NewLine);
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            error_log.Report(nameof(listen_process) + ": ", ex);
            append("[MewMew] Windows debugger output listener failed: " + ex.Message + Environment.NewLine);
        }
        finally
        {
            CloseIfValid(readHandle);
            if (attached && !DebugActiveProcessStop((uint)processId))
                error_log.Report(nameof(DebugActiveProcessStop) + ": ", new Win32Exception(Marshal.GetLastWin32Error()));
        }
        return false;
    }

    private static void append_debug(IntPtr processHandle, OUTPUT_DEBUG_STRING_INFO info, bool surfaceDebugOutput, ref bool rawCrashOutput, Action<string> append)
    {
        if (processHandle == IntPtr.Zero || info.lpDebugStringData == IntPtr.Zero || info.nDebugStringLength == 0)
            return;
        byte[] bytes = new byte[info.nDebugStringLength];
        if (!ReadProcessMemory(processHandle, info.lpDebugStringData, bytes, (UIntPtr)bytes.Length, out UIntPtr bytesRead))
            return;
        int count = (int)Math.Min((ulong)bytes.Length, bytesRead.ToUInt64());
        if (count == 0)
            return;
        string message = info.fUnicode != 0 ? System.Text.Encoding.Unicode.GetString(bytes, 0, count) : System.Text.Encoding.Default.GetString(bytes, 0, count);
        append_debug(message, surfaceDebugOutput, ref rawCrashOutput, append);
    }

    internal static void append_debug(string message, bool surfaceDebugOutput, ref bool rawCrashOutput, Action<string> append)
    {
        message = message.TrimEnd('\0');
        if (message.Length == 0)
            return;
        if (!rawCrashOutput && message.TrimStart('\r', '\n').StartsWith("ERROR!!! ::", StringComparison.Ordinal))
            rawCrashOutput = true;
        if (rawCrashOutput)
        {
            append(message);
            return;
        }
        if (!surfaceDebugOutput)
            return;
        string[] lines = message.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (int i = 0; i < lines.Length; i++)
            if (i != lines.Length - 1 || lines[i].Length != 0)
                append(lines[i] + Environment.NewLine);
    }

    private static void CloseIfValid(IntPtr handle)
    {
        if (handle != IntPtr.Zero && handle != new IntPtr(-1) && !CloseHandle(handle))
            error_log.Report(nameof(CloseHandle) + ": ", new Win32Exception(Marshal.GetLastWin32Error()));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEBUG_EVENT
    {
        public uint dwDebugEventCode;
        public uint dwProcessId;
        public uint dwThreadId;
        public DEBUG_EVENT_UNION u;
    }

    [StructLayout(LayoutKind.Explicit, Size = 160)]
    private struct DEBUG_EVENT_UNION
    {
        [FieldOffset(0)] public uint ExceptionCode;
        [FieldOffset(0)] public IntPtr FirstHandle;
        [FieldOffset(0)] public OUTPUT_DEBUG_STRING_INFO DebugString;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OUTPUT_DEBUG_STRING_INFO
    {
        public IntPtr lpDebugStringData;
        public ushort fUnicode;
        public ushort nDebugStringLength;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DebugActiveProcess(uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DebugActiveProcessStop(uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DebugSetProcessKillOnExit([MarshalAs(UnmanagedType.Bool)] bool killOnExit);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WaitForDebugEvent(out DEBUG_EVENT lpDebugEvent, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ContinueDebugEvent(uint dwProcessId, uint dwThreadId, uint dwContinueStatus);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemory(
        IntPtr hProcess,
        IntPtr lpBaseAddress,
        byte[] lpBuffer,
        UIntPtr nSize,
        out UIntPtr lpNumberOfBytesRead);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
