using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;

namespace MPHEditor.Controls;

/// <summary>
/// Displays an audio waveform using MAUI GraphicsView.
/// Shows left channel (positive values) in blue on the upper half and
/// right/negative values in red on the lower half.
/// </summary>
public class WaveformView : GraphicsView
{
    #region Bindable properties

    public static readonly BindableProperty PeaksProperty = BindableProperty.Create(
        nameof(Peaks), typeof(WaveformPeaks), typeof(WaveformView), null,
        propertyChanged: (b, _, _) => ((WaveformView)b).Invalidate());

    public static readonly BindableProperty TotalDurationProperty = BindableProperty.Create(
        nameof(TotalDuration), typeof(double), typeof(WaveformView), 0.0,
        propertyChanged: (b, _, _) => ((WaveformView)b).Invalidate());

    public static readonly BindableProperty AudioDurationProperty = BindableProperty.Create(
        nameof(AudioDuration), typeof(double), typeof(WaveformView), 0.0,
        propertyChanged: (b, _, _) => ((WaveformView)b).Invalidate());

    public static readonly BindableProperty PositionProperty = BindableProperty.Create(
        nameof(Position), typeof(double), typeof(WaveformView), 0.0,
        propertyChanged: (b, _, _) => ((WaveformView)b).Invalidate());

    public static readonly BindableProperty StepsProperty = BindableProperty.Create(
        nameof(Steps), typeof(IEnumerable<StepInfo>), typeof(WaveformView), null,
        propertyChanged: (b, _, _) => ((WaveformView)b).Invalidate());

    public static readonly BindableProperty SelectedStepIndexProperty = BindableProperty.Create(
        nameof(SelectedStepIndex), typeof(int), typeof(WaveformView), 0,
        propertyChanged: (b, _, _) => ((WaveformView)b).Invalidate());

    #endregion

    /// <summary>
    /// Waveform peak data to render.
    /// </summary>
    public WaveformPeaks? Peaks
    {
        get => (WaveformPeaks?)GetValue(PeaksProperty);
        set => SetValue(PeaksProperty, value);
    }

    /// <summary>
    /// Total sequence duration in seconds.
    /// </summary>
    public double TotalDuration
    {
        get => (double)GetValue(TotalDurationProperty);
        set => SetValue(TotalDurationProperty, value);
    }

    /// <summary>
    /// Audio file duration in seconds.
    /// </summary>
    public double AudioDuration
    {
        get => (double)GetValue(AudioDurationProperty);
        set => SetValue(AudioDurationProperty, value);
    }

    /// <summary>
    /// Current cursor position in seconds.
    /// </summary>
    public double Position
    {
        get => (double)GetValue(PositionProperty);
        set => SetValue(PositionProperty, value);
    }

    /// <summary>
    /// Step timing data for drawing step separators.
    /// </summary>
    public IEnumerable<StepInfo>? Steps
    {
        get => (IEnumerable<StepInfo>?)GetValue(StepsProperty);
        set => SetValue(StepsProperty, value);
    }

    /// <summary>
    /// Currently selected step index (1-based).
    /// </summary>
    public int SelectedStepIndex
    {
        get => (int)GetValue(SelectedStepIndexProperty);
        set => SetValue(SelectedStepIndexProperty, value);
    }

    public WaveformView()
    {
        Drawable = new WaveformDrawable(this);
    }

    /// <summary>
    /// Inner drawable that renders the waveform graphics.
    /// </summary>
    private class WaveformDrawable : IDrawable
    {
        private readonly WaveformView _parent;

        public WaveformDrawable(WaveformView parent)
        {
            _parent = parent;
        }

        /// <summary>
        /// Must match PositionTimelineControl layout constants.
        /// </summary>
        private const float LabelFontSize = 10f;
        private const float CharHeight = LabelFontSize + 2f;

        public void Draw(ICanvas canvas, RectF dirtyRect)
        {
            float width = dirtyRect.Width;
            float height = dirtyRect.Height;
            if (width <= 0 || height <= 0) return;

            // Match the timeline's bar zone: top area excluding the label strip at bottom
            float barHeight = Math.Max(8, height - (CharHeight * 1.5f));
            float barY = 0;

            float margin = barHeight * 0.05f;
            float usableHeight = barHeight - margin * 2;
            float halfHeight = usableHeight / 2f;
            float centerY = barY + margin + halfHeight;

            // Draw waveform only within the bar zone
            if (_parent.Peaks != null && _parent.Peaks.Left.Count > 0)
            {
                DrawWaveform(canvas, width, barY + margin, halfHeight, centerY);
            }

            // Draw center line within bar zone
            canvas.StrokeColor = Color.FromArgb("#40FFFFFF");
            canvas.StrokeSize = 0.5f;
            canvas.DrawLine(0, centerY, width, centerY);
        }

        private void DrawWaveform(ICanvas canvas, float width, float margin, float halfHeight, float centerY)
        {
            var peaks = _parent.Peaks!;
            int bucketCount = peaks.Left.Count;
            if (bucketCount <= 0) return;

            double totalDuration = _parent.TotalDuration;
            double audioDuration = _parent.AudioDuration;
            if (totalDuration <= 0 || audioDuration <= 0) return;

            // Scale the waveform so it shares the same time axis as the timeline.
            // The peaks cover the full audio duration; the view clips at the
            // sequence end so a shorter sequence truncates the last audio seconds
            // and a longer sequence leaves empty space after the audio ends.
            double xScale = width * audioDuration / totalDuration / bucketCount;
            float strokeSize = Math.Max(1f, (float)xScale);

            // Only draw buckets that fall within the sequence duration.
            int maxIndex = Math.Min(bucketCount, (int)Math.Ceiling(bucketCount * totalDuration / audioDuration));

            for (int i = 0; i < maxIndex; i++)
            {
                float x = (float)(i * xScale);
                if (x > width) break;

                var (lMin, lMax) = peaks.Left[i];

                // Upper half: positive values (blue)
                if (lMax > 0)
                {
                    float yTop = centerY - lMax * halfHeight;
                    canvas.StrokeColor = Colors.CornflowerBlue;
                    canvas.StrokeSize = strokeSize;
                    canvas.DrawLine(x, centerY, x, yTop);
                }

                // Lower half: negative values (red)
                if (lMin < 0)
                {
                    float yBottom = centerY - lMin * halfHeight;
                    canvas.StrokeColor = Colors.IndianRed;
                    canvas.StrokeSize = strokeSize;
                    canvas.DrawLine(x, centerY, x, yBottom);
                }
            }
        }
    }
}
