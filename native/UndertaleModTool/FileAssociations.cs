using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace UndertaleModTool;

internal class FileAssociations
{
    /// <summary>
    /// All file extensions used by GameMaker WADs.
    /// </summary>
    public static readonly IReadOnlyList<string> Extensions = new string[] { ".win", ".unx", ".ios", ".droid", ".3ds", ".symbian" };

    // Windows imports
    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(long wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);
    private const long SHCNE_ASSOCCHANGED = 0x08000000;

    // Class name used for file associations
    private const string SoftwareClassName = "MewMewModTool.Native";
    private const string FriendlyName = "MewMewModTool";

    /// <summary>
    /// Sets a Windows registry subkey value.
    /// </summary>
    /// <param name="parent">Parent registry key.</param>
    /// <param name="name">Child/subkey name.</param>
    /// <param name="value">Value to set the subkey to.</param>
    /// <returns><see langword="true"/> if anything was changed; <see langword="false"/> otherwise.</returns>
    private static bool SetSubkeyValue(RegistryKey parent, string name, string value)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return false;
        }

        using RegistryKey subkey = parent.CreateSubKey(name);
        return set_reg_value(subkey, "", value);
    }

    private static bool set_reg_value(RegistryKey key, string name, string value)
    {
        if (key.GetValue(name) is string existingValue && existingValue == value)
        {
            // Existing value is the same; nothing to change
            return false;
        }

        // Change actual value
        key.SetValue(name, value, RegistryValueKind.String);
        return true;
    }

    /// <summary>
    /// Creates file associations.
    /// </summary>
    public static void CreateAssociations()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return;
        }

        // Get filename to this executable (for later launching)
        string procFileName = Environment.ProcessPath;

        // Create software class for the tool
        using RegistryKey HKCU_Classes = Registry.CurrentUser.OpenSubKey(@"Software\Classes", true);
        using RegistryKey UndertaleModTool_app = HKCU_Classes.CreateSubKey(SoftwareClassName);
        bool anythingChanged = set_reg_value(UndertaleModTool_app, "", FriendlyName);
        anythingChanged |= set_reg_value(UndertaleModTool_app, "FriendlyTypeName", FriendlyName);

        string executableName = Path.GetFileName(procFileName);
        if (!string.IsNullOrEmpty(executableName))
        {
            using RegistryKey application = HKCU_Classes.CreateSubKey(@"Applications\" + executableName);
            anythingChanged |= set_reg_value(application, "FriendlyAppName", FriendlyName);
        }

        // Create launch commands
        anythingChanged |= SetSubkeyValue(UndertaleModTool_app, @"shell\open\command", $"\"{procFileName}\" \"%1\"");
        anythingChanged |= SetSubkeyValue(UndertaleModTool_app, @"shell\launch\command", $"\"{procFileName}\" \"%1\" launch");
        anythingChanged |= SetSubkeyValue(UndertaleModTool_app, @"shell\launch", "Run game normally");
        anythingChanged |= SetSubkeyValue(UndertaleModTool_app, @"shell\special_launch\command", $"\"{procFileName}\" \"%1\" special_launch");
        anythingChanged |= SetSubkeyValue(UndertaleModTool_app, @"shell\special_launch", "Run extended options");

        // Associate with file extensions
        foreach (string extStr in Extensions)
        {
            anythingChanged |= SetSubkeyValue(HKCU_Classes, extStr, SoftwareClassName);
        }

        // If anything changed, create notification
        if (anythingChanged)
        {
            SHChangeNotify(SHCNE_ASSOCCHANGED, 0, IntPtr.Zero, IntPtr.Zero);
        }
    }

    /// <summary>
    /// Removes file associations.
    /// </summary>
    public static void RemoveAssociations()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return;
        }

        // Remove software class for the tool
        RegistryKey HKCU_Classes = Registry.CurrentUser.OpenSubKey(@"Software\Classes", true);
        HKCU_Classes.DeleteSubKeyTree(SoftwareClassName, false);

        // Unassociate with file extensions, if associated with UndertaleModTool specifically
        bool anythingRemoved = false;
        foreach (string extStr in Extensions)
        {
            RegistryKey key = HKCU_Classes.OpenSubKey(extStr);
            if (key is not null && key.GetValue("") is string value && value == SoftwareClassName)
            {
                using var writable = HKCU_Classes.OpenSubKey(extStr, true);
                writable?.DeleteValue("", false);
                anythingRemoved = true;
            }
        }

        // Create notification if any extensions were removed
        if (anythingRemoved)
        {
            SHChangeNotify(SHCNE_ASSOCCHANGED, 0, IntPtr.Zero, IntPtr.Zero);
        }
    }
}
