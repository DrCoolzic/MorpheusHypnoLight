using System.Windows.Input;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;

namespace MPHEditor.Controls;

/// <summary>
/// Displays a horizontal timeline with:
///  - Grid lines at adaptive intervals
///  - Step boundaries (from Steps collection)
///  - A yellow cursor for the current position.
/// Behaves like a slider: user can tap or drag to move the cursor.
/// </summary>
public class PositionTimelineControl : GraphicsView
{
    #region Bindable properties

    public static readonly BindableProperty StepsProperty = BindableProperty.Create(
        nameof(Steps), typeof(IEnumerable<StepInfo>), typeof(PositionTimelineControl), null,
        propertyChanged: (bindable, _, newValue) => ((PositionTimelineControl)bindable).OnStepsChanged((IEnumerable<StepInfo>?)newValue));

    public static readonly BindableProperty TotalDurationProperty = BindableProperty.Create(
        nameof(TotalDuration), typeof(double), typeof(PositionTimelineControl), 100.0,
        propertyChanged: (bindable, _, _) => ((PositionTimelineControl)bindable).Invalidate());

    public static readonly BindableProperty PositionProperty = BindableProperty.Create(
        nameof(Position), typeof(double), typeof(PositionTimelineControl), 0.0,
        BindingMode.TwoWay,
        propertyChanged: (bindable, _, _) => ((PositionTimelineControl)bindable).OnPositionChanged());

    public static readonly BindableProperty DragStartedCommandProperty = BindableProperty.Create(
        nameof(DragStartedCommand), typeof(ICommand), typeof(PositionTimelineControl));

    public static readonly BindableProperty DragCompletedCommandProperty = BindableProperty.Create(
        nameof(DragCompletedCommand), typeof(ICommand), typeof(PositionTimelineControl));

    #endregion

    /// <summary>
    /// Collection of step timing information for drawing step boundaries.
    /// </summary>
    public IEnumerable<StepInfo>? Steps
    {
        get => (IEnumerable<StepInfo>?)GetValue(StepsProperty);
        set => SetValue(StepsProperty, value);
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
    /// Current position in seconds.
    /// </summary>
    public double Position
    {
        get => (double)GetValue(PositionProperty);
        set => SetValue(PositionProperty, value);
    }

    /// <summary>
    /// Raised when the user moves the cursor via touch/drag.
    /// </summary>
    public event EventHandler<double>? PositionChangedByUser;

    /// <summary>
    /// Command invoked when user starts dragging.
    /// </summary>
    public ICommand? DragStartedCommand
    {
        get => (ICommand?)GetValue(DragStartedCommandProperty);
        set => SetValue(DragStartedCommandProperty, value);
    }

    /// <summary>
    /// Command invoked when user completes dragging.
    /// </summary>
    public ICommand? DragCompletedCommand
    {
        get => (ICommand?)GetValue(DragCompletedCommandProperty);
        set => SetValue(DragCompletedCommandProperty, value);
    }

    private readonly TimelineDrawable _drawable;
    private List<StepInfo>? _cachedSteps;

    public PositionTimelineControl()
    {
        _drawable = new TimelineDrawable(this);
        Drawable = _drawable;
        HeightRequest = 40;

        StartInteraction += OnStartInteraction;
        DragInteraction += OnDragInteraction;
        EndInteraction += OnEndInteraction;
    }

    private void OnPositionChanged()
    {
        _drawable.Position = Position;
        Invalidate();
    }

    private void OnStartInteraction(object? sender, TouchEventArgs e)
    {
        UpdatePositionFromTouch(e.Touches[0].X);
        if (DragStartedCommand?.CanExecute(Position) == true)
            DragStartedCommand.Execute(Position);
    }

    private void OnDragInteraction(object? sender, TouchEventArgs e)
    {
        UpdatePositionFromTouch(e.Touches[0].X);
    }

    private void OnEndInteraction(object? sender, TouchEventArgs e)
    {
        UpdatePositionFromTouch(e.Touches[0].X);
        if (DragCompletedCommand?.CanExecute(Position) == true)
            DragCompletedCommand.Execute(Position);
    }

    private void UpdatePositionFromTouch(float x)
    {
        if (TotalDuration <= 0) return;
        Position = Math.Clamp(x / _drawable.LastWidth * TotalDuration, 0, TotalDuration);
        PositionChangedByUser?.Invoke(this, Position);
    }

    private void OnStepsChanged(IEnumerable<StepInfo>? newSteps)
    {
        if (newSteps == null)
        {
            _cachedSteps = null;
        }
        else
        {
            _cachedSteps = new List<StepInfo>();
            foreach (var s in newSteps)
                _cachedSteps.Add(new StepInfo { TimeStart = s.TimeStart, TimeEnd = s.TimeEnd });
        }
        _drawable.SetSteps(_cachedSteps);
        Invalidate();
    }

    /// <summary>
    /// Inner drawable that renders the timeline graphics.
    /// </summary>
    private class TimelineDrawable : IDrawable
    {
        private readonly PositionTimelineControl _parent;
        public double Position { get; set; }
        public float LastWidth { get; private set; }

        private readonly Color _gridColor = Colors.LightGray;
        private readonly Color _stepMarkColor = Color.FromArgb("#0000");
        private readonly Color _selectedStepColor = Color.FromArgb("#60969696");
        private readonly Color _borderColor = Colors.Black;
        private readonly Color _cursorColor = Colors.Yellow;

        private const float LabelFontSize = 10f;
        private const float CharHeight = LabelFontSize + 2f;
        private const float LabelYOffset = 10f;

        private List<StepInfo>? _steps;

        public TimelineDrawable(PositionTimelineControl parent)
        {
            _parent = parent;
        }

        public void Draw(ICanvas canvas, RectF dirtyRect)
        {
            LastWidth = dirtyRect.Width;
            float height = dirtyRect.Height;
            float barHeight = Math.Max(8, height - (CharHeight * 1.5f));
            float barY = 0;
            if (_parent.TotalDuration <= 0) return;

            canvas.FillColor = Colors.Transparent;
            canvas.FillRectangle(dirtyRect);

            // Determine grid spacing (≤ 12 divisions)
            int[] spacings = { 5, 10, 20, 30, 60, 120, 300, 600, 900, 1200 };
            int gridSpacing = 50;
            foreach (var sVal in spacings)
            {
                if (_parent.TotalDuration / sVal <= 12)
                {
                    gridSpacing = sVal;
                    break;
                }
                gridSpacing = sVal;
            }

            // Draw grid lines and time labels
            canvas.StrokeColor = _gridColor;
            canvas.StrokeSize = 1.0f;
            for (int t = 0; t <= (int)_parent.TotalDuration; t += gridSpacing)
            {
                float x = (float)(t / _parent.TotalDuration * LastWidth);
                canvas.DrawLine(x, barY, x, barY + barHeight + LabelYOffset);

                canvas.FontSize = LabelFontSize;
                canvas.FontColor = Colors.DarkSlateGray;
                var timeLabel = TimeSpan.FromSeconds(t).ToString(@"mm\:ss");
                canvas.DrawString(timeLabel, x + 2, barY + barHeight + LabelYOffset, HorizontalAlignment.Left);
            }

            // Draw step bars
            if (_steps != null)
            {
                StepInfo? activeStep = null;
                int activeIdx = -1;
                int idx = 0;

                foreach (var s in _steps)
                {
                    bool isActive = Position >= s.TimeStart && Position < s.TimeEnd;
                    if (isActive)
                    {
                        activeStep = s;
                        activeIdx = idx;
                        idx++;
                        continue;
                    }
                    DrawStep(canvas, s, idx, height, false);
                    idx++;
                }

                if (activeStep != null)
                    DrawStep(canvas, activeStep, activeIdx, height, true);
            }

            // Draw cursor
            float cursorX = (float)(Position / _parent.TotalDuration * LastWidth);
            canvas.StrokeColor = _cursorColor;
            canvas.StrokeSize = 3;
            canvas.DrawLine(cursorX, barY, cursorX, barY + barHeight);
            canvas.StrokeDashPattern = null;
        }

        private void DrawStep(ICanvas cv, StepInfo step, int index, float totalHeight, bool highlight)
        {
            float startX = (float)(step.TimeStart / _parent.TotalDuration * LastWidth);
            float endX = (float)(step.TimeEnd / _parent.TotalDuration * LastWidth);
            float width = Math.Max(endX - startX, 4);
            float barHeight = totalHeight - (CharHeight * 1.5f);
            float barY = 0;

            cv.FillColor = highlight ? _selectedStepColor : _stepMarkColor;
            cv.FillRectangle(startX, barY, width, barHeight);

            cv.StrokeColor = _borderColor;
            cv.StrokeSize = 1.5f;
            cv.DrawRectangle(startX, barY, width, barHeight);

            if (width > 12)
            {
                cv.FontSize = 10;
                cv.FontColor = highlight ? Colors.White : Colors.Black;
                cv.DrawString($"{index + 1}", startX + width / 2, barY + 10, HorizontalAlignment.Center);
            }
        }

        public void SetSteps(List<StepInfo>? steps)
        {
            _steps = steps;
        }
    }
}
