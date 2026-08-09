using System.IO;
using Microsoft.Extensions.Logging;

#if ANDROID
using Android.Media;
using Java.Nio;
#endif

namespace MPHEditor.Controls;

#if ANDROID
/// <summary>
/// Android implementation of <see cref="IAudioPeakExtractor"/> that uses MediaExtractor/MediaCodec
/// to decode audio files and produce peak values for both channels.
/// </summary>
public sealed class AndroidAudioPeakExtractor : IAudioPeakExtractor
{
    private readonly ILogger<AndroidAudioPeakExtractor> _logger;

    /// <summary>
    /// Initializes a new instance of AndroidAudioPeakExtractor.
    /// </summary>
    /// <param name="logger">Logger instance.</param>
    public AndroidAudioPeakExtractor(ILogger<AndroidAudioPeakExtractor> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<WaveformPeaks> ExtractPeaksAsync(
        string filePath, int peakCount, double sequenceDurationSeconds,
        Action<WaveformPeaks>? progressCallback = null, CancellationToken cancellationToken = default)
    {
        if (filePath is null) throw new ArgumentNullException(nameof(filePath));
        if (!File.Exists(filePath)) throw new FileNotFoundException("Audio file not found", filePath);
        if (peakCount <= 0) throw new ArgumentOutOfRangeException(nameof(peakCount));

        return await Task.Run(() => ComputePeaks(filePath, peakCount, sequenceDurationSeconds, progressCallback, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
    }

    private WaveformPeaks ComputePeaks(string filePath, int peakCount, double sequenceDurationSeconds,
        Action<WaveformPeaks>? progressCallback, CancellationToken ct)
    {
        _logger.LogInformation("AndroidAudioPeakExtractor: Starting extraction for {FilePath}", filePath);

        using var extractor = new MediaExtractor();
        extractor.SetDataSource(filePath);

        // Find audio track
        int audioTrackIndex = -1;
        MediaFormat? audioFormat = null;
        for (int i = 0; i < extractor.TrackCount; i++)
        {
            var format = extractor.GetTrackFormat(i);
            var mime = format?.GetString(MediaFormat.KeyMime);
            if (mime?.StartsWith("audio/") == true)
            {
                audioTrackIndex = i;
                audioFormat = format;
                break;
            }
        }

        if (audioTrackIndex == -1 || audioFormat == null)
            throw new InvalidOperationException("No audio track found in file");

        extractor.SelectTrack(audioTrackIndex);

        var sampleRate = audioFormat.GetInteger(MediaFormat.KeySampleRate);
        var channelCount = audioFormat.GetInteger(MediaFormat.KeyChannelCount);
        if (channelCount == 0) throw new InvalidOperationException("Audio reports zero channels.");

        long totalSampleFrames = (long)(audioFormat.GetLong(MediaFormat.KeyDuration) / 1_000_000.0 * sampleRate);
        long framesForSequence = (long)Math.Round(sequenceDurationSeconds * sampleRate);
        if (framesForSequence <= 0 || framesForSequence > totalSampleFrames)
            framesForSequence = totalSampleFrames;

        // Initialize peak arrays
        var leftMin = new float[peakCount];
        var leftMax = new float[peakCount];
        var rightMin = new float[peakCount];
        var rightMax = new float[peakCount];
        for (int i = 0; i < peakCount; i++)
        {
            leftMin[i] = rightMin[i] = float.PositiveInfinity;
            leftMax[i] = rightMax[i] = float.NegativeInfinity;
        }

        // Create MediaCodec decoder
        var mimeType = audioFormat.GetString(MediaFormat.KeyMime)!;
        using var decoder = MediaCodec.CreateDecoderByType(mimeType);
        decoder.Configure(audioFormat, null, null, 0);
        decoder.Start();

        var bufferInfo = new MediaCodec.BufferInfo();
        bool inputEOS = false;
        bool outputEOS = false;
        long globalFrameIndex = 0;
        var lastProgressUpdate = DateTime.UtcNow;

        try
        {
            while (!outputEOS && !ct.IsCancellationRequested)
            {
                // Feed input
                if (!inputEOS)
                {
                    int inputBufferIndex = decoder.DequeueInputBuffer(1000);
                    if (inputBufferIndex >= 0)
                    {
                        var inputBuffer = decoder.GetInputBuffer(inputBufferIndex);
                        int sampleSize = extractor.ReadSampleData(inputBuffer!, 0);
                        if (sampleSize < 0)
                        {
                            decoder.QueueInputBuffer(inputBufferIndex, 0, 0, 0, MediaCodecBufferFlags.EndOfStream);
                            inputEOS = true;
                        }
                        else
                        {
                            decoder.QueueInputBuffer(inputBufferIndex, 0, sampleSize, extractor.SampleTime, 0);
                            extractor.Advance();
                        }
                    }
                }

                // Get output
                int outputBufferIndex = decoder.DequeueOutputBuffer(bufferInfo, 1000);
                if (outputBufferIndex >= 0)
                {
                    var outputBuffer = decoder.GetOutputBuffer(outputBufferIndex);
                    if (bufferInfo.Size > 0 && outputBuffer != null)
                    {
                        ProcessAudioBuffer(outputBuffer, bufferInfo, channelCount, framesForSequence, peakCount,
                            leftMin, leftMax, rightMin, rightMax, ref globalFrameIndex);

                        // Progressive callback every 5 seconds
                        if (progressCallback != null && DateTime.UtcNow - lastProgressUpdate > TimeSpan.FromSeconds(5))
                        {
                            lastProgressUpdate = DateTime.UtcNow;
                            progressCallback(BuildPartialPeaks(leftMin, leftMax, rightMin, rightMax, peakCount));
                        }
                    }

                    decoder.ReleaseOutputBuffer(outputBufferIndex, false);

                    if ((bufferInfo.Flags & MediaCodecBufferFlags.EndOfStream) != 0)
                        outputEOS = true;
                }

                if (globalFrameIndex >= framesForSequence)
                    break;
            }
        }
        finally
        {
            decoder.Stop();
            decoder.Release();
        }

        _logger.LogInformation("AndroidAudioPeakExtractor: Completed - processed {Frames} frames", globalFrameIndex);
        return BuildFinalPeaks(leftMin, leftMax, rightMin, rightMax, peakCount);
    }

    private static void ProcessAudioBuffer(ByteBuffer outputBuffer, MediaCodec.BufferInfo bufferInfo,
        int channelCount, long framesForSequence, int peakCount,
        float[] leftMin, float[] leftMax, float[] rightMin, float[] rightMax,
        ref long globalFrameIndex)
    {
        outputBuffer.Position(bufferInfo.Offset);
        outputBuffer.Limit(bufferInfo.Offset + bufferInfo.Size);

        int bytesPerSample = 2; // 16-bit PCM
        int totalFrames = bufferInfo.Size / (bytesPerSample * channelCount);

        for (int frame = 0; frame < totalFrames; frame++)
        {
            if (globalFrameIndex >= framesForSequence)
                break;

            int peakIndex = (int)(globalFrameIndex * peakCount / framesForSequence);
            if (peakIndex >= peakCount) peakIndex = peakCount - 1;

            int bytePos = bufferInfo.Offset + (frame * channelCount * bytesPerSample);

            float leftFloat = outputBuffer.GetShort(bytePos) / 32768.0f;
            if (leftFloat < leftMin[peakIndex]) leftMin[peakIndex] = leftFloat;
            if (leftFloat > leftMax[peakIndex]) leftMax[peakIndex] = leftFloat;

            float rightFloat = channelCount > 1
                ? outputBuffer.GetShort(bytePos + bytesPerSample) / 32768.0f
                : leftFloat;
            if (rightFloat < rightMin[peakIndex]) rightMin[peakIndex] = rightFloat;
            if (rightFloat > rightMax[peakIndex]) rightMax[peakIndex] = rightFloat;

            globalFrameIndex++;
        }
    }

    private static WaveformPeaks BuildPartialPeaks(float[] leftMin, float[] leftMax, float[] rightMin, float[] rightMax, int peakCount)
    {
        return BuildFinalPeaks(leftMin, leftMax, rightMin, rightMax, peakCount);
    }

    private static WaveformPeaks BuildFinalPeaks(float[] leftMin, float[] leftMax, float[] rightMin, float[] rightMax, int peakCount)
    {
        var leftPeaks = new List<(float Min, float Max)>(peakCount);
        var rightPeaks = new List<(float Min, float Max)>(peakCount);
        for (int i = 0; i < peakCount; i++)
        {
            float lMin = float.IsPositiveInfinity(leftMin[i]) ? 0f : leftMin[i];
            float lMax = float.IsNegativeInfinity(leftMax[i]) ? 0f : leftMax[i];
            float rMin = float.IsPositiveInfinity(rightMin[i]) ? 0f : rightMin[i];
            float rMax = float.IsNegativeInfinity(rightMax[i]) ? 0f : rightMax[i];
            leftPeaks.Add((lMin, lMax));
            rightPeaks.Add((rMin, rMax));
        }
        return new WaveformPeaks(leftPeaks, rightPeaks);
    }
}
#else
/// <summary>
/// Stub for non-Android platforms (NaudioPeakExtractor is used on Windows).
/// </summary>
public sealed class AndroidAudioPeakExtractor : IAudioPeakExtractor
{
    public Task<WaveformPeaks> ExtractPeaksAsync(string filePath, int peakCount, double sequenceDurationSeconds,
        Action<WaveformPeaks>? progressCallback = null, CancellationToken cancellationToken = default)
    {
        throw new PlatformNotSupportedException("AndroidAudioPeakExtractor is only supported on Android.");
    }
}
#endif
