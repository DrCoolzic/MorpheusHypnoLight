namespace MPHEditor.Controls;

/// <summary>
/// Lightweight representation of a timeline step with absolute start/end times in seconds.
/// Used by PositionTimelineControl and WaveformView to share timing data.
/// </summary>
public class StepInfo
{
    /// <summary>
    /// Absolute start time of the step in seconds.
    /// </summary>
    public double TimeStart { get; set; }

    /// <summary>
    /// Absolute end time of the step in seconds.
    /// </summary>
    public double TimeEnd { get; set; }
}
