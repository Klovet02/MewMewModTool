using System;
using System.Threading;
using NAudio.Wave;

namespace UndertaleModTool;

internal sealed class SoundWaveform
{
    internal readonly record struct Peak(float Minimum, float Maximum);

    internal TimeSpan Duration { get; }
    internal int SampleRate { get; }
    internal int Channels { get; }
    internal Peak[][] ChannelPeaks { get; }

    private SoundWaveform(TimeSpan duration, int sampleRate, int channels, Peak[][] peaks)
    {
        Duration = duration;
        SampleRate = sampleRate;
        Channels = channels;
        ChannelPeaks = peaks;
    }

    internal static SoundWaveform read(WaveStream reader, int columns, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        cancellationToken.ThrowIfCancellationRequested();
        if (columns < 1 || columns > 16384)
            throw new ArgumentOutOfRangeException(nameof(columns));
        int channels = reader.WaveFormat.Channels;
        int rate = reader.WaveFormat.SampleRate;
        if (channels < 1 || channels > 32 || rate < 1)
            throw new InvalidOperationException();
        TimeSpan duration = reader.TotalTime;
        if (duration <= TimeSpan.Zero)
        {
            var empty = new Peak[channels][];
            for (int channel = 0; channel < channels; channel++)
                empty[channel] = Array.Empty<Peak>();
            return new SoundWaveform(duration, rate, channels, empty);
        }

        long expectedFrames = Math.Max(1, (long)Math.Ceiling(duration.TotalSeconds * rate));
        var peaks = new Peak[channels][];
        var seen = new bool[columns];
        for (int channel = 0; channel < channels; channel++)
            peaks[channel] = new Peak[columns];

        reader.Position = 0;
        ISampleProvider samples = reader.ToSampleProvider();
        float[] buffer = new float[4096 * channels];
        long sampleIndex = 0;
        int count;
        while ((count = samples.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int i = 0; i < count; i++, sampleIndex++)
            {
                long frame = sampleIndex / channels;
                int channel = (int)(sampleIndex % channels);
                int column = (int)Math.Min(columns - 1, frame * (double)columns / expectedFrames);
                float value = float.IsFinite(buffer[i]) ? Math.Clamp(buffer[i], -1f, 1f) : 0f;
                Peak old = peaks[channel][column];
                peaks[channel][column] = new Peak(Math.Min(old.Minimum, value), Math.Max(old.Maximum, value));
                seen[column] = true;
            }
        }
        cancellationToken.ThrowIfCancellationRequested();

        int last = -1;
        for (int column = 0; column < columns; column++)
        {
            if (seen[column])
                last = column;
            else if (last >= 0 && expectedFrames < columns &&
                column < Math.Ceiling(sampleIndex / (double)channels * columns / expectedFrames))
                for (int channel = 0; channel < channels; channel++)
                    peaks[channel][column] = peaks[channel][last];
        }

        return new SoundWaveform(duration, rate, channels, peaks);
    }
}
