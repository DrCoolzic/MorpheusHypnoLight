namespace MPHEditor.Controls;

/// <summary>
/// Holds peak values (min/max) for each horizontal bucket of a stereo waveform.
/// Each bucket represents one time slice; values are normalized to [-1.0, 1.0].
/// </summary>
public sealed class WaveformPeaks
{
    /// <summary>
    /// Left channel peaks (min, max) per bucket.
    /// </summary>
    public IReadOnlyList<(float Min, float Max)> Left { get; }

    /// <summary>
    /// Right channel peaks (min, max) per bucket.
    /// </summary>
    public IReadOnlyList<(float Min, float Max)> Right { get; }

    public WaveformPeaks(IReadOnlyList<(float Min, float Max)> left, IReadOnlyList<(float Min, float Max)> right)
    {
        Left = left;
        Right = right;
    }
}
