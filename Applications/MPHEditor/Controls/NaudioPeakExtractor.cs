using System.IO;
#if WINDOWS
using NAudio.Wave;
#endif

namespace MPHEditor.Controls;

#if WINDOWS
/// <summary>
/// Windows-only implementation of <see cref="IAudioPeakExtractor"/> that uses NAudio
/// to decode MP3 (or any supported format) and produce peak values for both channels.
/// </summary>
public sealed class NaudioPeakExtractor : IAudioPeakExtractor
{
    /// <inheritdoc />
    public async Task<WaveformPeaks> ExtractPeaksAsync(
        string filePath, int peakCount, double sequenceDurationSeconds,
        Action<WaveformPeaks>? progressCallback = null, CancellationToken cancellationToken = default)
    {
        if (filePath is null) throw new ArgumentNullException(nameof(filePath));
        if (!File.Exists(filePath)) throw new FileNotFoundException("Audio file not found", filePath);
        if (peakCount <= 0) throw new ArgumentOutOfRangeException(nameof(peakCount));

        return await Task.Run(() => ComputePeaks(filePath, peakCount, sequenceDurationSeconds, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
    }

    private static WaveformPeaks ComputePeaks(string filePath, int peakCount, double sequenceDurationSeconds, CancellationToken ct)
    {
        using var reader = new AudioFileReader(filePath);

        var channels = reader.WaveFormat.Channels;
        if (channels == 0) throw new InvalidOperationException("Reader reports zero channels.");
        if (channels > 2) throw new NotSupportedException("More than 2 channels are not supported.");

        long totalSampleFrames = reader.Length / reader.WaveFormat.BlockAlign;
        long framesForSequence = (long)Math.Round(sequenceDurationSeconds * reader.WaveFormat.SampleRate);
        if (framesForSequence <= 0)
            framesForSequence = totalSampleFrames;
        if (totalSampleFrames == 0) throw new InvalidOperationException("Audio contains no data");

        var leftMin = new float[peakCount];
        var leftMax = new float[peakCount];
        var rightMin = new float[peakCount];
        var rightMax = new float[peakCount];
        for (int i = 0; i < peakCount; i++)
        {
            leftMin[i] = rightMin[i] = float.PositiveInfinity;
            leftMax[i] = rightMax[i] = float.NegativeInfinity;
        }

        int bufferFrames = 4096;
        float[] buffer = new float[bufferFrames * channels];
        long globalFrameIndex = 0;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            int framesRead = reader.Read(buffer, 0, buffer.Length) / channels;
            if (framesRead == 0) break;

            for (int frame = 0; frame < framesRead; frame++)
            {
                if (globalFrameIndex >= framesForSequence)
                    break;

                int peakIndex = (int)(globalFrameIndex * peakCount / framesForSequence);
                if (peakIndex >= peakCount) peakIndex = peakCount - 1;

                float sampleL = buffer[frame * channels];
                if (sampleL < leftMin[peakIndex]) leftMin[peakIndex] = sampleL;
                if (sampleL > leftMax[peakIndex]) leftMax[peakIndex] = sampleL;

                float sampleR = channels > 1 ? buffer[frame * channels + 1] : sampleL;
                if (sampleR < rightMin[peakIndex]) rightMin[peakIndex] = sampleR;
                if (sampleR > rightMax[peakIndex]) rightMax[peakIndex] = sampleR;

                globalFrameIndex++;
            }
        }

        var leftPeaks = new List<(float Min, float Max)>(peakCount);
        var rightPeaks = new List<(float Min, float Max)>(peakCount);
        for (int i = 0; i < peakCount; i++)
        {
            if (float.IsPositiveInfinity(leftMin[i])) leftMin[i] = 0f;
            if (float.IsNegativeInfinity(leftMax[i])) leftMax[i] = 0f;
            if (float.IsPositiveInfinity(rightMin[i])) rightMin[i] = 0f;
            if (float.IsNegativeInfinity(rightMax[i])) rightMax[i] = 0f;

            leftPeaks.Add((leftMin[i], leftMax[i]));
            rightPeaks.Add((rightMin[i], rightMax[i]));
        }

        return new WaveformPeaks(leftPeaks, rightPeaks);
    }
}
#endif
