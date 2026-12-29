using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Data;
using System.Windows.Interop;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.Util;
using ImageMagick;


namespace UndertaleModTool;

internal static class code_sound_preview
{
    private static readonly object Sync = new();
    private static NAudio.Wave.WaveOutEvent Player;
    private static NAudio.Wave.WaveStream Reader;
    private static string TempPath;

    private static SequenceTimelinePlayback SequencePlayback;
    private const double PreviewStepsPerSecond = 30.0;
    private const int SequenceOutputSampleRate = 44100;
    private const int SequenceOutputChannels = 2;
    private const int EchoPreviewMaxRepeats = 16;

    private sealed class RateSampleStream : NAudio.Wave.ISampleProvider
    {
        private readonly NAudio.Wave.ISampleProvider Source;

        internal RateSampleStream(NAudio.Wave.ISampleProvider source, double rate)
        {
            Source = source;
            double scaledSampleRate = source.WaveFormat.SampleRate * rate;
            if (scaledSampleRate < 1.0)
                scaledSampleRate = 1.0;
            if (scaledSampleRate > int.MaxValue)
                scaledSampleRate = int.MaxValue;
            WaveFormat = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat((int)Math.Round(scaledSampleRate), source.WaveFormat.Channels);
        }

        public NAudio.Wave.WaveFormat WaveFormat { get; }

        public int Read(float[] buffer, int offset, int count)
            => Source.Read(buffer, offset, count);
    }


    internal sealed class SoundPreviewSequence
    {
        internal readonly List<SoundPreviewSequenceItem> Items;
        internal int Count => Items.Count;

        internal SoundPreviewSequence(List<SoundPreviewSequenceItem> items)
        {
            Items = items;
        }
    }

    internal sealed class SoundPreviewSequenceItem
    {
        internal readonly UndertaleSound Sound;
        internal readonly double DelayFrames;
        internal readonly double Volume;
        internal readonly double Pitch;

        internal SoundPreviewSequenceItem(UndertaleSound sound, double delayFrames, double volume, double pitch)
        {
            Sound = sound;
            DelayFrames = delayFrames;
            Volume = volume;
            Pitch = pitch;
        }
    }

    private sealed class SequenceTimelineVoice
    {
        internal readonly float[] Samples;
        internal readonly long StartSample;
        internal readonly float Volume;

        internal SequenceTimelineVoice(float[] samples, long startSample, float volume)
        {
            Samples = samples ?? Array.Empty<float>();
            StartSample = startSample;
            Volume = volume;
        }
    }

    private static float[] MixSequenceVoices(List<SequenceTimelineVoice> voices)
    {
        if (voices == null || voices.Count == 0)
            return Array.Empty<float>();

        long totalSamples = 0;
        foreach (SequenceTimelineVoice voice in voices)
        {
            if (voice == null || voice.Samples == null || voice.Samples.Length == 0)
                continue;
            long end = checked(voice.StartSample + voice.Samples.LongLength);
            if (end > totalSamples)
                totalSamples = end;
        }
        if (totalSamples <= 0)
            return Array.Empty<float>();
        if (totalSamples > int.MaxValue)
            throw new InvalidOperationException("Selected sound preview is too long to mix.");

        float[] mixed = new float[(int)totalSamples];
        foreach (SequenceTimelineVoice voice in voices)
        {
            if (voice == null || voice.Samples == null || voice.Samples.Length == 0)
                continue;
            int start = checked((int)voice.StartSample);
            int count = Math.Min(voice.Samples.Length, mixed.Length - start);
            for (int i = 0; i < count; i++)
                mixed[start + i] += voice.Samples[i] * voice.Volume;
        }
        return mixed;
    }

    private static void WriteSequencePcm16Wave(string path, float[] samples)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("A sequence preview output path is required.", nameof(path));
        samples ??= Array.Empty<float>();
        long dataBytes = checked(samples.LongLength * 2L);
        if (dataBytes > uint.MaxValue - 36L)
            throw new InvalidOperationException("Selected sound preview is too long to write as WAV audio.");

        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: false);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write((uint)(36L + dataBytes));
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write((uint)16);
        writer.Write((ushort)1);
        writer.Write((ushort)SequenceOutputChannels);
        writer.Write((uint)SequenceOutputSampleRate);
        writer.Write((uint)(SequenceOutputSampleRate * SequenceOutputChannels * 2));
        writer.Write((ushort)(SequenceOutputChannels * 2));
        writer.Write((ushort)16);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write((uint)dataBytes);

        byte[] bytes = new byte[16384];
        int sampleIndex = 0;
        while (sampleIndex < samples.Length)
        {
            int sampleCount = Math.Min(bytes.Length / 2, samples.Length - sampleIndex);
            int byteIndex = 0;
            for (int i = 0; i < sampleCount; i++)
            {
                float value = samples[sampleIndex + i];
                if (float.IsNaN(value) || float.IsInfinity(value))
                    value = 0f;
                value = Math.Max(-1f, Math.Min(1f, value));
                int scaled = value >= 0f
                    ? (int)Math.Round(value * short.MaxValue)
                    : (int)Math.Round(value * 32768f);
                short pcm = (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, scaled));
                bytes[byteIndex++] = (byte)(pcm & 0xFF);
                bytes[byteIndex++] = (byte)((pcm >> 8) & 0xFF);
            }
            writer.Write(bytes, 0, byteIndex);
            sampleIndex += sampleCount;
        }
    }

    private static float[] render_seq_stream(NAudio.Wave.ISampleProvider provider, long expectedSamples)
    {
        if (provider == null || expectedSamples <= 0)
            return Array.Empty<float>();
        if (expectedSamples > int.MaxValue)
            throw new InvalidOperationException("Selected sound preview is too long to render.");

        float[] rendered = new float[(int)expectedSamples];
        int totalRead = 0;
        while (totalRead < rendered.Length)
        {
            int request = Math.Min(8192, rendered.Length - totalRead);
            int read = provider.Read(rendered, totalRead, request);
            if (read <= 0)
                break;
            totalRead += read;
        }
        if (totalRead == rendered.Length)
            return rendered;
        if (totalRead <= 0)
            return Array.Empty<float>();
        Array.Resize(ref rendered, totalRead);
        return rendered;
    }

    private sealed class SequenceTimelinePlayback : IDisposable
    {
        internal readonly NAudio.Wave.WaveOutEvent Player;
        internal readonly List<NAudio.Wave.WaveStream> Readers;
        internal readonly List<string> TempPaths;
        private int Disposed;

        internal SequenceTimelinePlayback(NAudio.Wave.WaveOutEvent player, List<NAudio.Wave.WaveStream> readers, List<string> tempPaths)
        {
            Player = player;
            Readers = readers ?? new List<NAudio.Wave.WaveStream>();
            TempPaths = tempPaths ?? new List<string>();
        }

        public void Dispose()
        {
            if (System.Threading.Interlocked.Exchange(ref Disposed, 1) != 0)
                return;
            stop_player(Player);
            dispose_quiet(Player);
            foreach (NAudio.Wave.WaveStream reader in Readers)
                dispose_quiet(reader);
            foreach (string tempPath in TempPaths)
                delete_temp(tempPath);
        }
    }

    internal static bool parse_sel_seq(string source, Func<string, UndertaleSound> resolveSound, out SoundPreviewSequence sequence)
    {
        sequence = null;
        if (string.IsNullOrWhiteSpace(source) || resolveSound == null)
            return false;

        var items = new List<SoundPreviewSequenceItem>();
        bool lineComment = false;
        bool blockComment = false;
        char quote = '\0';
        bool escaped = false;

        for (int i = 0; i < source.Length; i++)
        {
            char c = source[i];
            char next = i + 1 < source.Length ? source[i + 1] : '\0';
            if (lineComment)
            {
                if (c == '\n' || c == '\r')
                    lineComment = false;
                continue;
            }
            if (blockComment)
            {
                if (c == '*' && next == '/')
                {
                    blockComment = false;
                    i++;
                }
                continue;
            }
            if (quote != '\0')
            {
                if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == quote)
                    quote = '\0';
                continue;
            }
            if (c == '/' && next == '/')
            {
                lineComment = true;
                i++;
                continue;
            }
            if (c == '/' && next == '*')
            {
                blockComment = true;
                i++;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                quote = c;
                continue;
            }
            if (!(char.IsLetter(c) || c == '_'))
                continue;

            int identifierStart = i;
            int identifierEnd = i + 1;
            while (identifierEnd < source.Length && (char.IsLetterOrDigit(source[identifierEnd]) || source[identifierEnd] == '_'))
                identifierEnd++;
            string functionName = source.Substring(identifierStart, identifierEnd - identifierStart);
            int openParen = identifierEnd;
            while (openParen < source.Length && char.IsWhiteSpace(source[openParen]))
                openParen++;
            bool immediate = IsSequenceImmediateFunction(functionName);
            bool delayed = IsSequenceDelayedFunction(functionName);
            bool echo = IsSequenceEchoFunction(functionName);
            if ((!immediate && !delayed && !echo) || openParen >= source.Length || source[openParen] != '(')
            {
                i = identifierEnd - 1;
                continue;
            }

            if (!get_call_args(source, openParen, out List<(int Start, int End)> arguments) || arguments.Count == 0)
                return false;
            int closeParen = arguments[arguments.Count - 1].End;
            if (echo)
            {
                if (!make_echo_seq_items(source, arguments, resolveSound, out List<SoundPreviewSequenceItem> echoItems))
                    return false;
                items.AddRange(echoItems);
            }
            else
            {
                if (!make_seq_item(source, functionName, arguments, immediate, delayed, resolveSound, out SoundPreviewSequenceItem item))
                    return false;
                items.Add(item);
            }
            i = closeParen;
        }

        if (items.Count == 0)
            return false;
        sequence = new SoundPreviewSequence(items);
        return true;
    }

    private static bool IsSequenceImmediateFunction(string functionName)
    {
        switch (functionName?.ToLowerInvariant())
        {
            case "snd_play":
            case "soundplay":
            case "sound_play":
            case "audio_play_sound":
            case "snd_play_x":
            case "soundplay_x":
            case "sound_play_x":
            case "c_soundplay_x":
            case "c_snd_play_x":
            case "c_sndplay_x":
            case "c_sound_play_x":
                return true;
            default:
                return false;
        }
    }

    private static bool is_immediate_audio_fn(string functionName)
    {
        switch (functionName?.ToLowerInvariant())
        {
            case "snd_play":
            case "soundplay":
            case "sound_play":
                return true;
            default:
                return false;
        }
    }

    private static bool is_audio_play_fn(string functionName)
        => string.Equals(functionName, "audio_play_sound", StringComparison.OrdinalIgnoreCase);

    private static bool IsOmittedSequenceArgument(string value)
        => string.IsNullOrWhiteSpace(value) || value.Equals("undefined", StringComparison.OrdinalIgnoreCase);

    private static bool IsSequenceDelayedFunction(string functionName)
    {
        switch (functionName?.ToLowerInvariant())
        {
            case "snd_play_delay":
            case "snd_play_delayed":
            case "soundplay_delay":
            case "sound_play_delay":
                return true;
            default:
                return false;
        }
    }

    private static bool IsSequenceEchoFunction(string functionName)
        => string.Equals(functionName, "snd_play_echo", StringComparison.OrdinalIgnoreCase);

    private static bool make_echo_seq_items(string source, List<(int Start, int End)> arguments, Func<string, UndertaleSound> resolveSound, out List<SoundPreviewSequenceItem> items)
    {
        items = new List<SoundPreviewSequenceItem>();
        if (arguments == null || arguments.Count < 1 || resolveSound == null)
            return false;

        string soundName = GetArgumentText(source, arguments[0]);
        if (!IsSimpleGmlIdentifier(soundName))
            return false;
        UndertaleSound sound = resolveSound(soundName);
        if (sound == null)
            return false;

        double delay = 15.0;
        double decay = 0.25;
        double volume = 1.0;
        double pitch = 1.0;
        double pitchShift = 0.0;
        double[] values = { delay, decay, volume, pitch, pitchShift };
        for (int argumentIndex = 1; argumentIndex <= 5 && argumentIndex < arguments.Count; argumentIndex++)
        {
            string valueText = GetArgumentText(source, arguments[argumentIndex]);
            if (IsOmittedSequenceArgument(valueText))
                continue;
            if (!eval_seq_num(valueText, out values[argumentIndex - 1]))
                return false;
        }
        delay = values[0];
        decay = values[1];
        volume = values[2];
        pitch = values[3];
        pitchShift = values[4];

        if (double.IsNaN(delay) || double.IsInfinity(delay) || delay < 0.0 ||
            double.IsNaN(decay) || double.IsInfinity(decay) ||
            double.IsNaN(volume) || double.IsInfinity(volume) ||
            double.IsNaN(pitch) || double.IsInfinity(pitch) || pitch <= 0.0 ||
            double.IsNaN(pitchShift) || double.IsInfinity(pitchShift))
            return false;

        double currentVolume = volume;
        double currentPitch = pitch;
        for (int repeat = 0; repeat < EchoPreviewMaxRepeats; repeat++)
        {
            if (!(currentPitch > 0.0) || double.IsNaN(currentPitch) || double.IsInfinity(currentPitch))
                break;

            double startFrames = repeat == 0 ? 0.0 : repeat * (delay + 1.0);
            items.Add(new SoundPreviewSequenceItem(sound, startFrames, currentVolume, currentPitch));

            currentVolume -= decay;
            currentPitch += pitchShift;
            if (currentVolume <= 0.0)
                break;
        }
        return items.Count > 0;
    }

    private static bool make_seq_item(string source, string functionName, List<(int Start, int End)> arguments, bool immediate, bool delayed, Func<string, UndertaleSound> resolveSound, out SoundPreviewSequenceItem item)
    {
        item = null;
        bool nativeAudioPlay = immediate && is_audio_play_fn(functionName);
        bool defaultedImmediate = immediate && is_immediate_audio_fn(functionName);
        if (nativeAudioPlay && arguments.Count < 3)
            return false;
        if (immediate && !defaultedImmediate && !nativeAudioPlay && arguments.Count < 3)
            return false;
        if (delayed && arguments.Count < 2)
            return false;

        string soundName = GetArgumentText(source, arguments[0]);
        if (!IsSimpleGmlIdentifier(soundName))
            return false;
        UndertaleSound sound = resolveSound(soundName);
        if (sound == null)
            return false;

        double delayFrames = 0.0;
        double volume;
        double pitch;
        if (immediate)
        {
            if (nativeAudioPlay)
            {
                volume = 1.0;
                pitch = 1.0;
                if (arguments.Count >= 4)
                {
                    string gainText = GetArgumentText(source, arguments[3]);
                    if (!IsOmittedSequenceArgument(gainText) && !eval_seq_num(gainText, out volume))
                        return false;
                }
                if (arguments.Count >= 6)
                {
                    string pitchText = GetArgumentText(source, arguments[5]);
                    if (!IsOmittedSequenceArgument(pitchText) && !eval_seq_num(pitchText, out pitch))
                        return false;
                }
            }
            else if (defaultedImmediate)
            {
                volume = 1.0;
                pitch = 1.0;
                if (arguments.Count >= 2)
                {
                    string volumeText = GetArgumentText(source, arguments[1]);
                    if (!IsOmittedSequenceArgument(volumeText) && !eval_seq_num(volumeText, out volume))
                        return false;
                }
                if (arguments.Count >= 3)
                {
                    string pitchText = GetArgumentText(source, arguments[2]);
                    if (!IsOmittedSequenceArgument(pitchText) && !eval_seq_num(pitchText, out pitch))
                        return false;
                }
            }
            else
            {
                if (!eval_seq_num(GetArgumentText(source, arguments[1]), out volume))
                    return false;
                if (!eval_seq_num(GetArgumentText(source, arguments[2]), out pitch))
                    return false;
            }
        }
        else
        {
            if (!eval_seq_num(GetArgumentText(source, arguments[1]), out delayFrames) || delayFrames < 0.0)
                return false;
            volume = 0.7;
            pitch = 1.0;
            if (arguments.Count >= 3 && !string.IsNullOrWhiteSpace(GetArgumentText(source, arguments[2])) &&
                !eval_seq_num(GetArgumentText(source, arguments[2]), out volume))
                return false;
            if (arguments.Count >= 4 && !string.IsNullOrWhiteSpace(GetArgumentText(source, arguments[3])) &&
                !eval_seq_num(GetArgumentText(source, arguments[3]), out pitch))
                return false;
        }

        if (double.IsNaN(volume) || double.IsInfinity(volume) || double.IsNaN(pitch) || double.IsInfinity(pitch) || pitch <= 0.0)
            return false;
        item = new SoundPreviewSequenceItem(sound, delayFrames, volume, pitch);
        return true;
    }

    internal static string GetArgumentText(string source, (int Start, int End) range)
        => source.Substring(range.Start, Math.Max(0, range.End - range.Start)).Trim();

    internal static bool IsSimpleGmlIdentifier(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || !(char.IsLetter(text[0]) || text[0] == '_'))
            return false;
        for (int i = 1; i < text.Length; i++)
        {
            if (!(char.IsLetterOrDigit(text[i]) || text[i] == '_'))
                return false;
        }
        return true;
    }

    private static bool eval_seq_num(string expression, out double value)
    {
        value = 0.0;
        if (string.IsNullOrWhiteSpace(expression))
            return false;
        var parser = new GmlPitchExpressionParser(expression);
        return parser.parse_expr(out value) && !double.IsNaN(value) && !double.IsInfinity(value);
    }

    internal static bool infer_echo_seq(string source, int contextOffset, UndertaleSound sound, out SoundPreviewSequence sequence)
    {
        sequence = null;
        if (sound == null || string.IsNullOrEmpty(source) || contextOffset < 0 || contextOffset > source.Length)
            return false;

        List<int> openParentheses = GetOpenParenthesesAtOffset(source, contextOffset);
        for (int stackIndex = openParentheses.Count - 1; stackIndex >= 0; stackIndex--)
        {
            int openParen = openParentheses[stackIndex];
            string candidateFunction = GetIdentifierBeforeOpenParen(source, openParen);
            if (!IsSequenceEchoFunction(candidateFunction))
                continue;
            if (!get_call_args(source, openParen, out List<(int Start, int End)> arguments) || arguments.Count == 0)
                continue;
            if (!(contextOffset >= arguments[0].Start && contextOffset <= arguments[0].End))
                continue;

            if (!make_echo_seq_items(source, arguments, _ => sound, out List<SoundPreviewSequenceItem> items))
                return false;
            sequence = new SoundPreviewSequence(items);
            return true;
        }
        return false;
    }

    internal static bool infer_pitch(string source, int contextOffset, out double pitch, out string functionName, out bool randomized)
    {
        pitch = 1.0;
        functionName = null;
        randomized = false;
        if (contextOffset < 0)
            return false;

        int offset = contextOffset;
        if (string.IsNullOrEmpty(source) || offset < 0 || offset > source.Length)
            return false;

        List<int> openParentheses = GetOpenParenthesesAtOffset(source, offset);
        for (int stackIndex = openParentheses.Count - 1; stackIndex >= 0; stackIndex--)
        {
            int openParen = openParentheses[stackIndex];
            string candidateFunction = GetIdentifierBeforeOpenParen(source, openParen);
            if (string.IsNullOrEmpty(candidateFunction))
                continue;
            if (!get_call_args(source, openParen, out List<(int Start, int End)> arguments))
                continue;

            int soundArgumentIndex = -1;
            for (int i = 0; i < arguments.Count; i++)
            {
                if (offset >= arguments[i].Start && offset <= arguments[i].End)
                {
                    soundArgumentIndex = i;
                    break;
                }
            }
            if (soundArgumentIndex < 0)
                continue;

            if (!get_pitch_rule(candidateFunction, soundArgumentIndex, out int pitchArgumentIndex, out double defaultPitch, out bool hasDefaultPitch))
                continue;

            functionName = candidateFunction;
            if (pitchArgumentIndex < 0)
            {
                pitch = defaultPitch;
                return true;
            }

            if (pitchArgumentIndex >= arguments.Count)
            {
                if (!hasDefaultPitch)
                    return false;
                pitch = defaultPitch;
                return true;
            }

            var pitchRange = arguments[pitchArgumentIndex];
            string expression = source.Substring(pitchRange.Start, Math.Max(0, pitchRange.End - pitchRange.Start)).Trim();
            if (!eval_pitch(expression, out pitch, out randomized))
                return false;
            return pitch > 0.0 && !double.IsNaN(pitch) && !double.IsInfinity(pitch);
        }

        return false;
    }

    private static List<int> GetOpenParenthesesAtOffset(string source, int offset)
    {
        var stack = new List<int>();
        bool lineComment = false;
        bool blockComment = false;
        char quote = '\0';
        bool escaped = false;
        int limit = Math.Min(Math.Max(offset, 0), source.Length);

        for (int i = 0; i < limit; i++)
        {
            char c = source[i];
            char next = i + 1 < limit ? source[i + 1] : '\0';

            if (lineComment)
            {
                if (c == '\n' || c == '\r')
                    lineComment = false;
                continue;
            }
            if (blockComment)
            {
                if (c == '*' && next == '/')
                {
                    blockComment = false;
                    i++;
                }
                continue;
            }
            if (quote != '\0')
            {
                if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == quote)
                    quote = '\0';
                continue;
            }
            if (c == '/' && next == '/')
            {
                lineComment = true;
                i++;
                continue;
            }
            if (c == '/' && next == '*')
            {
                blockComment = true;
                i++;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                quote = c;
                continue;
            }
            if (c == '(')
                stack.Add(i);
            else if (c == ')' && stack.Count > 0)
                stack.RemoveAt(stack.Count - 1);
        }
        return stack;
    }

    private static string GetIdentifierBeforeOpenParen(string source, int openParen)
    {
        int end = openParen - 1;
        while (end >= 0 && char.IsWhiteSpace(source[end]))
            end--;
        int start = end;
        while (start >= 0 && (char.IsLetterOrDigit(source[start]) || source[start] == '_'))
            start--;
        start++;
        if (start > end)
            return null;
        return source.Substring(start, end - start + 1);
    }

    internal static bool get_call_args(string source, int openParen, out List<(int Start, int End)> arguments)
    {
        arguments = new List<(int Start, int End)>();
        int argumentStart = openParen + 1;
        int parenDepth = 0;
        int bracketDepth = 0;
        int braceDepth = 0;
        bool lineComment = false;
        bool blockComment = false;
        char quote = '\0';
        bool escaped = false;

        for (int i = openParen + 1; i < source.Length; i++)
        {
            char c = source[i];
            char next = i + 1 < source.Length ? source[i + 1] : '\0';

            if (lineComment)
            {
                if (c == '\n' || c == '\r')
                    lineComment = false;
                continue;
            }
            if (blockComment)
            {
                if (c == '*' && next == '/')
                {
                    blockComment = false;
                    i++;
                }
                continue;
            }
            if (quote != '\0')
            {
                if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == quote)
                    quote = '\0';
                continue;
            }
            if (c == '/' && next == '/')
            {
                lineComment = true;
                i++;
                continue;
            }
            if (c == '/' && next == '*')
            {
                blockComment = true;
                i++;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                quote = c;
                continue;
            }

            if (c == '(')
            {
                parenDepth++;
                continue;
            }
            if (c == ')')
            {
                if (parenDepth > 0)
                {
                    parenDepth--;
                    continue;
                }
                if (bracketDepth == 0 && braceDepth == 0)
                {
                    arguments.Add((argumentStart, i));
                    return true;
                }
                continue;
            }
            if (c == '[')
            {
                bracketDepth++;
                continue;
            }
            if (c == ']')
            {
                if (bracketDepth > 0)
                    bracketDepth--;
                continue;
            }
            if (c == '{')
            {
                braceDepth++;
                continue;
            }
            if (c == '}')
            {
                if (braceDepth > 0)
                    braceDepth--;
                continue;
            }
            if (c == ',' && parenDepth == 0 && bracketDepth == 0 && braceDepth == 0)
            {
                arguments.Add((argumentStart, i));
                argumentStart = i + 1;
            }
        }
        return false;
    }

    private static bool get_pitch_rule(string functionName, int soundArgumentIndex, out int pitchArgumentIndex, out double defaultPitch, out bool hasDefaultPitch)
    {
        pitchArgumentIndex = -1;
        defaultPitch = 1.0;
        hasDefaultPitch = true;
        string name = functionName?.ToLowerInvariant();
        switch (name)
        {
            case "snd_play":
            case "soundplay":
            case "sound_play":
            case "snd_play_flowery":
                if (soundArgumentIndex != 0)
                    return false;
                pitchArgumentIndex = 2;
                return true;
            case "audio_play_sound":
                if (soundArgumentIndex != 0)
                    return false;
                pitchArgumentIndex = 5;
                return true;
            case "snd_play_x":
            case "soundplay_x":
            case "sound_play_x":
            case "c_soundplay_x":
            case "c_snd_play_x":
            case "c_sndplay_x":
            case "c_sound_play_x":
                if (soundArgumentIndex != 0)
                    return false;
                pitchArgumentIndex = 2;
                hasDefaultPitch = false;
                return true;
            case "snd_play_pitch":
            case "soundplay_pitch":
            case "sound_play_pitch":
                if (soundArgumentIndex != 0)
                    return false;
                pitchArgumentIndex = 1;
                hasDefaultPitch = false;
                return true;
            case "snd_play_volume":
            case "soundplay_volume":
            case "sound_play_volume":
            case "c_soundplay":
            case "c_sndplay":
            case "c_snd_play":
            case "c_sound_play":
                if (soundArgumentIndex != 0)
                    return false;
                pitchArgumentIndex = -1;
                return true;
            case "snd_play_delay":
            case "snd_play_delayed":
            case "soundplay_delay":
            case "sound_play_delay":
                if (soundArgumentIndex != 0)
                    return false;
                pitchArgumentIndex = 3;
                return true;
            case "snd_play_echo":
                if (soundArgumentIndex != 0)
                    return false;
                pitchArgumentIndex = 4;
                return true;
            case "snd_play_random":
                if (soundArgumentIndex < 3)
                    return false;
                pitchArgumentIndex = 2;
                return true;
            case "snd_add_complex":
                if (soundArgumentIndex != 2)
                    return false;
                pitchArgumentIndex = 3;
                return true;
            default:
                return false;
        }
    }

    private sealed class GmlPitchExpressionParser
    {
        private readonly string text;
        private int position;
        internal bool UsesRandom { get; private set; }

        internal GmlPitchExpressionParser(string expression)
        {
            text = expression ?? string.Empty;
        }

        internal bool parse_expr(out double value)
        {
            value = 1.0;
            position = 0;
            UsesRandom = false;
            try
            {
                if (!parse_add(out value))
                    return false;
                SkipWhitespace();
                return position == text.Length && !double.IsNaN(value) && !double.IsInfinity(value);
            }
            catch
            {
                value = 1.0;
                return false;
            }
        }

        private bool parse_add(out double value)
        {
            if (!parse_mul(out value))
                return false;
            while (true)
            {
                SkipWhitespace();
                if (Match('+'))
                {
                    if (!parse_mul(out double right))
                        return false;
                    value += right;
                }
                else if (Match('-'))
                {
                    if (!parse_mul(out double right))
                        return false;
                    value -= right;
                }
                else
                    return true;
            }
        }

        private bool parse_mul(out double value)
        {
            if (!parse_unary(out value))
                return false;
            while (true)
            {
                SkipWhitespace();
                if (Match('*'))
                {
                    if (!parse_unary(out double right))
                        return false;
                    value *= right;
                }
                else if (Match('/'))
                {
                    if (!parse_unary(out double right) || right == 0.0)
                        return false;
                    value /= right;
                }
                else if (Match('%'))
                {
                    if (!parse_unary(out double right) || right == 0.0)
                        return false;
                    value %= right;
                }
                else
                    return true;
            }
        }

        private bool parse_unary(out double value)
        {
            SkipWhitespace();
            if (Match('+'))
                return parse_unary(out value);
            if (Match('-'))
            {
                if (!parse_unary(out value))
                    return false;
                value = -value;
                return true;
            }
            return parse_primary(out value);
        }

        private bool parse_primary(out double value)
        {
            value = 0.0;
            SkipWhitespace();
            if (Match('('))
            {
                if (!parse_add(out value))
                    return false;
                SkipWhitespace();
                return Match(')');
            }

            if (position < text.Length && (char.IsDigit(text[position]) || text[position] == '.'))
                return parse_num(out value);

            if (position < text.Length && (char.IsLetter(text[position]) || text[position] == '_'))
            {
                string identifier = ParseIdentifier();
                SkipWhitespace();
                if (!Match('('))
                {
                    if (identifier.Equals("pi", StringComparison.OrdinalIgnoreCase))
                    {
                        value = Math.PI;
                        return true;
                    }
                    return false;
                }

                var arguments = new List<double>();
                SkipWhitespace();
                if (!Match(')'))
                {
                    while (true)
                    {
                        if (!parse_add(out double argument))
                            return false;
                        arguments.Add(argument);
                        SkipWhitespace();
                        if (Match(')'))
                            break;
                        if (!Match(','))
                            return false;
                    }
                }
                return eval_fn(identifier, arguments, out value);
            }
            return false;
        }

        private bool parse_num(out double value)
        {
            value = 0.0;
            int start = position;
            bool sawDigit = false;
            while (position < text.Length && char.IsDigit(text[position]))
            {
                sawDigit = true;
                position++;
            }
            if (position < text.Length && text[position] == '.')
            {
                position++;
                while (position < text.Length && char.IsDigit(text[position]))
                {
                    sawDigit = true;
                    position++;
                }
            }
            if (!sawDigit)
            {
                position = start;
                return false;
            }
            if (position < text.Length && (text[position] == 'e' || text[position] == 'E'))
            {
                int exponentStart = position;
                position++;
                if (position < text.Length && (text[position] == '+' || text[position] == '-'))
                    position++;
                int digitsStart = position;
                while (position < text.Length && char.IsDigit(text[position]))
                    position++;
                if (position == digitsStart)
                    position = exponentStart;
            }
            return double.TryParse(text.Substring(start, position - start), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value);
        }

        private string ParseIdentifier()
        {
            int start = position;
            while (position < text.Length && (char.IsLetterOrDigit(text[position]) || text[position] == '_'))
                position++;
            return text.Substring(start, position - start);
        }

        private bool eval_fn(string identifier, List<double> arguments, out double value)
        {
            value = 0.0;
            string name = identifier.ToLowerInvariant();
            switch (name)
            {
                case "irandom":
                    if (arguments.Count != 1)
                        return false;
                    UsesRandom = true;
                    return rand_int_range(0.0, arguments[0], out value);
                case "irandom_range":
                    if (arguments.Count != 2)
                        return false;
                    UsesRandom = true;
                    return rand_int_range(arguments[0], arguments[1], out value);
                case "irandomx":
                case "randint":
                    if (arguments.Count != 1)
                        return false;
                    UsesRandom = true;
                    return rand_int_range(0.0, arguments[0] - 1.0, out value);
                case "irandomx_range":
                case "randint_range":
                    if (arguments.Count != 2)
                        return false;
                    UsesRandom = true;
                    return rand_int_range(arguments[0], arguments[1] - 1.0, out value);
                case "random":
                    if (arguments.Count != 1)
                        return false;
                    UsesRandom = true;
                    value = System.Random.Shared.NextDouble() * arguments[0];
                    return true;
                case "random_range":
                    if (arguments.Count != 2)
                        return false;
                    UsesRandom = true;
                    value = arguments[0] + (System.Random.Shared.NextDouble() * (arguments[1] - arguments[0]));
                    return true;
                case "choose":
                    if (arguments.Count < 1)
                        return false;
                    UsesRandom = true;
                    value = arguments[System.Random.Shared.Next(arguments.Count)];
                    return true;
                case "seconds":
                case "scr_seconds":
                    if (arguments.Count != 1)
                        return false;
                    value = arguments[0] * PreviewStepsPerSecond;
                    return true;
                case "abs":
                    if (arguments.Count != 1)
                        return false;
                    value = Math.Abs(arguments[0]);
                    return true;
                case "min":
                    if (arguments.Count < 1)
                        return false;
                    value = arguments.Min();
                    return true;
                case "max":
                    if (arguments.Count < 1)
                        return false;
                    value = arguments.Max();
                    return true;
                case "clamp":
                    if (arguments.Count != 3)
                        return false;
                    value = Math.Max(arguments[1], Math.Min(arguments[2], arguments[0]));
                    return true;
                case "round":
                    if (arguments.Count != 1)
                        return false;
                    value = Math.Round(arguments[0], MidpointRounding.AwayFromZero);
                    return true;
                case "floor":
                    if (arguments.Count != 1)
                        return false;
                    value = Math.Floor(arguments[0]);
                    return true;
                case "ceil":
                case "ceiling":
                    if (arguments.Count != 1)
                        return false;
                    value = Math.Ceiling(arguments[0]);
                    return true;
                case "frac":
                    if (arguments.Count != 1)
                        return false;
                    value = arguments[0] - Math.Truncate(arguments[0]);
                    return true;
                case "sqrt":
                    if (arguments.Count != 1 || arguments[0] < 0.0)
                        return false;
                    value = Math.Sqrt(arguments[0]);
                    return true;
                case "power":
                    if (arguments.Count != 2)
                        return false;
                    value = Math.Pow(arguments[0], arguments[1]);
                    return true;
                case "lerp":
                    if (arguments.Count != 3)
                        return false;
                    value = arguments[0] + ((arguments[1] - arguments[0]) * arguments[2]);
                    return true;
                default:
                    return false;
            }
        }

        private static bool rand_int_range(double first, double second, out double value)
        {
            value = 0.0;
            if (double.IsNaN(first) || double.IsInfinity(first) || double.IsNaN(second) || double.IsInfinity(second))
                return false;
            long a = (long)Math.Floor(first);
            long b = (long)Math.Floor(second);
            long low = Math.Min(a, b);
            long high = Math.Max(a, b);
            double span = (double)high - low + 1.0;
            if (span <= 0.0 || double.IsInfinity(span))
                return false;
            value = low + Math.Floor(System.Random.Shared.NextDouble() * span);
            return true;
        }

        private void SkipWhitespace()
        {
            while (position < text.Length && char.IsWhiteSpace(text[position]))
                position++;
        }

        private bool Match(char expected)
        {
            if (position >= text.Length || text[position] != expected)
                return false;
            position++;
            return true;
        }
    }

    internal static bool eval_pitch(string expression, out double value, out bool randomized)
    {
        value = 1.0;
        randomized = false;
        if (string.IsNullOrWhiteSpace(expression))
            return false;
        var parser = new GmlPitchExpressionParser(expression);
        if (!parser.parse_expr(out value))
            return false;
        randomized = parser.UsesRandom;
        return true;
    }

    private static void Stop()
    {
        NAudio.Wave.WaveOutEvent player;
        NAudio.Wave.WaveStream reader;
        string tempPath;
        SequenceTimelinePlayback sequencePlayback;
        lock (Sync)
        {
            player = Player;
            reader = Reader;
            tempPath = TempPath;
            sequencePlayback = SequencePlayback;
            Player = null;
            Reader = null;
            TempPath = null;
            SequencePlayback = null;
        }
        dispose_quiet(sequencePlayback);
        stop_player(player);
        dispose_quiet(player);
        dispose_quiet(reader);
        delete_temp(tempPath);
    }

    private static void stop_player(NAudio.Wave.WaveOutEvent player)
    {
        try { player?.Stop(); }
        catch { }
    }

    private static void dispose_quiet(IDisposable resource)
    {
        try { resource?.Dispose(); }
        catch { }
    }

    private static void delete_temp(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch { }
    }

    internal static NAudio.Wave.WaveStream OpenAudioReader(string path, string extension)
    {
        return extension switch
        {
            ".wav" => new NAudio.Wave.WaveFileReader(path),
            ".ogg" => CreateVorbisReader(path),
            ".mp3" => new NAudio.Wave.Mp3FileReader(path),
            _ => throw new NotSupportedException(Path.GetExtension(path))
        };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static NAudio.Wave.WaveStream CreateVorbisReader(string path)
    {
        try
        {
            Assembly assembly = Assembly.Load("NAudio.Vorbis");
            Type readerType = assembly.GetType("NAudio.Vorbis.VorbisWaveReader", throwOnError: true);
            object instance = Activator.CreateInstance(readerType, new object[] { path });
            if (instance is NAudio.Wave.WaveStream reader)
                return reader;
            (instance as IDisposable)?.Dispose();
            throw new InvalidOperationException("The Vorbis decoder did not return a WaveStream.");
        }
        catch (FileNotFoundException ex)
        {
            throw new FileNotFoundException("Vorbis sound preview support is missing. Make sure NAudio.Vorbis.dll and NVorbis.dll are beside MewMewModTool.exe.", ex.FileName, ex);
        }
        catch (FileLoadException ex)
        {
            throw new FileLoadException("Vorbis sound preview support could not be loaded. Make sure NAudio.Vorbis.dll and NVorbis.dll beside MewMewModTool.exe match this build.", ex.FileName, ex);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is FileNotFoundException || ex.InnerException is FileLoadException)
        {
            throw new FileNotFoundException("A Vorbis sound preview dependency is missing or could not be loaded. Make sure NAudio.Vorbis.dll and NVorbis.dll are beside MewMewModTool.exe.", ex.InnerException);
        }
    }


    internal static void Play(SoundPreviewSequence sequence, UndertaleData data, string openedGamePath, Window owner, Action<Window, string, string, MessageBoxImage> showMessage)
    {
        if (sequence == null || sequence.Items == null || sequence.Items.Count == 0 || data == null)
            return;

        Stop();
        var readers = new List<NAudio.Wave.WaveStream>();
        var tempPaths = new List<string>();
        NAudio.Wave.WaveOutEvent player = null;
        SequenceTimelinePlayback playback = null;
        try
        {
            var voices = new List<SequenceTimelineVoice>();
            foreach (SoundPreviewSequenceItem item in sequence.Items)
            {
                if (item?.Sound == null)
                    continue;

                SoundAudioSource source = SoundAudioSource.find(item.Sound, data, openedGamePath);
                string path = source.preview_path(item.Sound.Name?.Content, out bool temporary);
                if (string.IsNullOrWhiteSpace(path))
                    throw new FileNotFoundException("The sound data could not be resolved.");
                if (temporary)
                    tempPaths.Add(path);

                NAudio.Wave.WaveStream reader = OpenAudioReader(path, source.Extension);
                readers.Add(reader);

                double effectivePitch = item.Pitch > 0.0 && !double.IsNaN(item.Pitch) && !double.IsInfinity(item.Pitch) ? item.Pitch : 1.0;
                NAudio.Wave.ISampleProvider provider = NAudio.Wave.WaveExtensionMethods.ToSampleProvider(reader);
                if (Math.Abs(effectivePitch - 1.0) > 0.000001)
                    provider = new RateSampleStream(provider, effectivePitch);
                if (provider.WaveFormat.SampleRate != SequenceOutputSampleRate)
                    provider = new NAudio.Wave.SampleProviders.WdlResamplingSampleProvider(provider, SequenceOutputSampleRate);
                if (provider.WaveFormat.Channels == 1)
                    provider = new NAudio.Wave.SampleProviders.MonoToStereoSampleProvider(provider);
                else if (provider.WaveFormat.Channels != SequenceOutputChannels)
                    throw new NotSupportedException("Selected sound preview supports mono or stereo audio only.");

                double sourceSeconds = reader.TotalTime.TotalSeconds;
                if (!(sourceSeconds > 0.0) && reader.WaveFormat.AverageBytesPerSecond > 0)
                    sourceSeconds = (double)reader.Length / reader.WaveFormat.AverageBytesPerSecond;
                if (!(sourceSeconds > 0.0) || double.IsNaN(sourceSeconds) || double.IsInfinity(sourceSeconds))
                    throw new InvalidOperationException("The selected sound duration could not be determined.");
                long expectedFrames = (long)Math.Ceiling((sourceSeconds / effectivePitch) * SequenceOutputSampleRate);
                long expectedSamples = checked(expectedFrames * SequenceOutputChannels);
                float[] renderedSamples = render_seq_stream(provider, expectedSamples);

                double delayFrames = Math.Max(0.0, item.DelayFrames);
                long startFrame = (long)Math.Round(delayFrames * SequenceOutputSampleRate / PreviewStepsPerSecond, MidpointRounding.AwayFromZero);
                long startSample = startFrame * SequenceOutputChannels;
                float volume = (float)Math.Max(0.0, Math.Min(1.0, item.Volume));
                voices.Add(new SequenceTimelineVoice(renderedSamples, startSample, volume));
            }

            if (voices.Count == 0)
                return;

            float[] mixedSamples = MixSequenceVoices(voices);
            if (mixedSamples.Length == 0)
                return;

            string mixedPath = Path.Combine(Path.GetTempPath(), "MewMewSoundPreviewSequence_" + Guid.NewGuid().ToString("N") + ".wav");
            WriteSequencePcm16Wave(mixedPath, mixedSamples);
            tempPaths.Add(mixedPath);
            var mixedReader = new NAudio.Wave.WaveFileReader(mixedPath);
            readers.Add(mixedReader);

            player = new NAudio.Wave.WaveOutEvent();
            player.Init(mixedReader);
            playback = new SequenceTimelinePlayback(player, readers, tempPaths);
            SequenceTimelinePlayback localPlayback = playback;
            player.PlaybackStopped += (_, _) =>
            {
                lock (Sync)
                {
                    if (ReferenceEquals(SequencePlayback, localPlayback))
                        SequencePlayback = null;
                }
                localPlayback.Dispose();
            };
            lock (Sync)
                SequencePlayback = playback;
            player.Play();
        }
        catch (Exception ex)
        {
            if (playback != null)
            {
                lock (Sync)
                {
                    if (ReferenceEquals(SequencePlayback, playback))
                        SequencePlayback = null;
                }
                dispose_quiet(playback);
            }
            else
            {
                dispose_quiet(player);
                foreach (NAudio.Wave.WaveStream reader in readers)
                    dispose_quiet(reader);
                foreach (string tempPath in tempPaths)
                    delete_temp(tempPath);
            }
            showMessage?.Invoke(owner,
                ex.GetType().Name + ": " + ex.Message,
                "Play Sound Failed", MessageBoxImage.Error);
        }
    }

    internal static void Play(UndertaleSound sound, UndertaleData data, string openedGamePath, Window owner, Action<Window, string, string, MessageBoxImage> showMessage, double pitch = 1.0)
    {
        if (sound == null || data == null)
            return;

        Stop();
        string path = null;
        bool temporary = false;
        NAudio.Wave.WaveStream reader = null;
        NAudio.Wave.WaveOutEvent player = null;
        try
        {
            SoundAudioSource source = SoundAudioSource.find(sound, data, openedGamePath);
            path = source.preview_path(sound.Name?.Content, out temporary);
            if (string.IsNullOrWhiteSpace(path))
                throw new FileNotFoundException("The sound data could not be resolved.");

            reader = OpenAudioReader(path, source.Extension);

            player = new NAudio.Wave.WaveOutEvent();
            NAudio.Wave.WaveOutEvent localPlayer = player;
            NAudio.Wave.WaveStream localReader = reader;
            string localTempPath = temporary ? path : null;
            player.PlaybackStopped += (_, _) =>
            {
                bool ownsActive;
                lock (Sync)
                {
                    ownsActive = ReferenceEquals(Player, localPlayer);
                    if (ownsActive)
                    {
                        Player = null;
                        Reader = null;
                        TempPath = null;
                    }
                }
                dispose_quiet(localPlayer);
                dispose_quiet(localReader);
                delete_temp(localTempPath);
            };
            if (pitch > 0.0 && !double.IsNaN(pitch) && !double.IsInfinity(pitch) && Math.Abs(pitch - 1.0) > 0.000001)
            {
                var sampleProvider = NAudio.Wave.WaveExtensionMethods.ToSampleProvider(reader);
                var rateProvider = new RateSampleStream(sampleProvider, pitch);
                var resampledProvider = new NAudio.Wave.SampleProviders.WdlResamplingSampleProvider(rateProvider, sampleProvider.WaveFormat.SampleRate);
                player.Init(new NAudio.Wave.SampleProviders.SampleToWaveProvider(resampledProvider));
            }
            else
            {
                player.Init(reader);
            }
            lock (Sync)
            {
                Player = player;
                Reader = reader;
                TempPath = temporary ? path : null;
            }
            player.Play();
        }
        catch (Exception ex)
        {
            dispose_quiet(player);
            dispose_quiet(reader);
            if (temporary)
                delete_temp(path);
            showMessage?.Invoke(owner,
                ex.GetType().Name + ": " + ex.Message,
                "Play Sound Failed", MessageBoxImage.Error);
        }
    }

}
