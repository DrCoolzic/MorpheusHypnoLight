namespace MPHEditor.Controls;

/// <summary>
/// Platform-specific service that extracts min/max peaks for both channels of an audio file.
/// </summary>
public interface IAudioPeakExtractor
{
    /// <summary>
    /// Reads the audio file and returns a <see cref="WaveformPeaks"/> structure containing
    /// <paramref name="peakCount"/> buckets per channel. Each bucket holds the minimum and maximum
    /// sample value encountered in that time slice.
    /// Audio beyond the provided sequence duration is discarded; missing duration is padded with zeros.
    /// </summary>
    /// <param name="filePath">Absolute path of the audio file to analyse.</param>
    /// <param name="peakCount">Number of peak buckets to create (typically equals control width in pixels).</param>
    /// <param name="sequenceDurationSeconds">Sequence duration in seconds.</param>
    /// <param name="progressCallback">Optional callback for progressive waveform updates during processing.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    Task<WaveformPeaks> ExtractPeaksAsync(
        string filePath,
        int peakCount,
        double sequenceDurationSeconds,
        Action<WaveformPeaks>? progressCallback = null,
        CancellationToken cancellationToken = default);
}
