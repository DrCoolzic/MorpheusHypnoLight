using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.Storage;
using MPHCore.Models;
using MPHCore.Services;
using MPHCore.Utilities;
using MPHEditor.Controls;
using MPHEditor.Services;
using MPHEditor.Utilities;

namespace MPHEditor.ViewModels;

[QueryProperty(nameof(MphSequence), "MPHSequence")]
public partial class EditViewModel : ObservableObject
{
    private readonly ILogger<EditViewModel> _logger;
    private readonly IBleService _bleService;
    private readonly MainViewModel _mvm;
    private readonly ISequencePlayerService _sequencePlayerService;
    private readonly IMPHElementService _mes;
    private readonly IAudioPeakExtractor _peakExtractor;
    private readonly ISettingsService _settingsService;

    private int _currentStepIndex;
    private CancellationTokenSource? _brightnessDebounceCts;
    private CancellationTokenSource? _stepUpdateDebounceCts;
    private CancellationTokenSource? _waveformExtractionCts;

    private MPHSequence? _currentMphSequence;

    [ObservableProperty]
    public partial WaveformPeaks? WaveformPeaks { get; set; }

    public EditViewModel(
        ILogger<EditViewModel> logger,
        IBleService bleService,
        MainViewModel mvm,
        ISequencePlayerService sequencePlayerService,
        IMPHElementService mpHElementService,
        IAudioPeakExtractor peakExtractor,
        ISettingsService settingsService)
    {
        _logger = logger;
        _bleService = bleService;
        _mvm = mvm;
        _sequencePlayerService = sequencePlayerService;
        _mes = mpHElementService;
        _peakExtractor = peakExtractor;
        _settingsService = settingsService;

        IsConnected = _bleService.IsConnected;
        IsConnecting = _bleService.IsConnecting;

        _bleService.ConnectedChanged += (_, isConnected) =>
            MainThread.BeginInvokeOnMainThread(() => IsConnected = isConnected);
        _bleService.ConnectingChanged += (_, isConnecting) =>
            MainThread.BeginInvokeOnMainThread(() => IsConnecting = isConnecting);

        // Wi-Fi status/icon and provisioning are owned by MainViewModel (singleton); simply
        // forward its property changes so this page's Wi-Fi icon/command stay in sync.
        _mvm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.WifiIcon))
                OnPropertyChanged(nameof(WifiIcon));
            else if (e.PropertyName == nameof(MainViewModel.WifiStatusMessage))
                OnPropertyChanged(nameof(WifiStatusMessage));
            else if (e.PropertyName == nameof(MainViewModel.WifiNotConnected))
                OnPropertyChanged(nameof(WifiNotConnected));
            else if (e.PropertyName == nameof(MainViewModel.ThermalTemperatureText))
                OnPropertyChanged(nameof(ThermalTemperatureText));
            else if (e.PropertyName == nameof(MainViewModel.ThermalFanRpmText))
                OnPropertyChanged(nameof(ThermalFanRpmText));
        };

        _sequencePlayerService.PlayerStateChanged += (_, state) =>
            MainThread.BeginInvokeOnMainThread(() => PlayerState = state);
        _sequencePlayerService.PositionChanged += (_, position) =>
            MainThread.BeginInvokeOnMainThread(() => CurrentPosition = position);
    }

    public object WifiIcon => _mvm.WifiIcon;
    public string WifiStatusMessage => _mvm.WifiStatusMessage;
    public ICommand ToggleWifiCommand => _mvm.ToggleWifiCommand;
    public bool WifiNotConnected => _mvm.WifiNotConnected;
    public string ThermalTemperatureText => _mvm.ThermalTemperatureText;
    public string ThermalFanRpmText => _mvm.ThermalFanRpmText;

    [ObservableProperty]
    public partial MPHSequence? MphSequence { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SequenceName))]
    [NotifyPropertyChangedFor(nameof(SequenceAuthor))]
    [NotifyPropertyChangedFor(nameof(SequenceVersion))]
    [NotifyPropertyChangedFor(nameof(SequenceCreatedAtFormatted))]
    [NotifyPropertyChangedFor(nameof(SequenceLastUpdatedFormatted))]
    [NotifyPropertyChangedFor(nameof(SequenceDurationFormatted))]
    [NotifyPropertyChangedFor(nameof(NumberOfSteps))]
    [NotifyPropertyChangedFor(nameof(CurrentStep))]
    [NotifyPropertyChangedFor(nameof(CurrentStepIndexDisplay))]
    [NotifyPropertyChangedFor(nameof(CurrentStepDurationText))]
    [NotifyPropertyChangedFor(nameof(CurrentStepPositionFormatted))]
    [NotifyPropertyChangedFor(nameof(TotalDurationSeconds))]
    [NotifyPropertyChangedFor(nameof(StepInfos))]
    public partial Sequence? Sequence { get; set; }

    /// <summary>
    /// Gets or sets the name of the sequence, falling back to metadata or directory name if not explicitly set.
    /// </summary>
    public string SequenceName
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Sequence?.Name))
                return Sequence!.Name;

            return MphSequence?.Metadata?.Name
                ?? MphSequence?.DirName
                ?? "New Sequence";
        }
        set
        {
            if (MphSequence is null || Sequence is null) return;
            Sequence.Name = value;
            MphSequence.IsModified = true;
            _logger.LogInformation("Sequence name set to {Name}", value);
        }
    }

    public bool CanSave => MphSequence?.IsModified == true && Sequence != null;

    public string SequenceAuthor
    {
        get => Sequence?.Author ?? string.Empty;
        set
        {
            if (MphSequence is null || Sequence is null) return;
            Sequence.Author = value;
            MphSequence.IsModified = true;
            _logger.LogInformation("Sequence author set to {Author}", value);
        }
    }

    public string SequenceVersion
    {
        get => Sequence?.Version ?? MphSequence?.Metadata?.Version.ToString("F1") ?? "1.0";
        set
        {
            if (MphSequence is null || Sequence is null) return;
            Sequence.Version = value;
            MphSequence.IsModified = true;
            _logger.LogInformation("Sequence version set to {Version}", value);
        }
    }

    public string SequenceCreatedAtFormatted => Sequence?.CreatedAt?.ToString("yyyy-MM-dd HH:mm") ?? string.Empty;

    public string SequenceLastUpdatedFormatted =>
        Sequence?.LastUpdated?.ToString("yyyy-MM-dd HH:mm")
        ?? Sequence?.CreatedAt?.ToString("yyyy-MM-dd HH:mm")
        ?? string.Empty;

    public string SequenceDurationFormatted => TimeSpan.FromSeconds(Sequence?.DurationSeconds ?? 0).ToString(@"mm\:ss\.f");

    public int NumberOfSteps => Sequence?.Steps.Count ?? 0;

    /// <summary>
    /// Total sequence duration in seconds for timeline binding.
    /// </summary>
    public double TotalDurationSeconds => Sequence?.DurationSeconds ?? 0;

    /// <summary>
    /// Step timing info for the timeline control.
    /// </summary>
    public List<StepInfo> StepInfos
    {
        get
        {
            var list = new List<StepInfo>();
            if (Sequence is null) return list;
            double pos = 0;
            foreach (var step in Sequence.Steps)
            {
                list.Add(new StepInfo { TimeStart = pos, TimeEnd = pos + step.DurationSeconds });
                pos += step.DurationSeconds;
            }
            return list;
        }
    }

    public int CurrentStepIndexDisplay => _currentStepIndex + 1;

    public Step? CurrentStep => Sequence?.Steps.ElementAtOrDefault(_currentStepIndex);

    public string CurrentStepDurationText
    {
        get => TimeSpan.FromSeconds(CurrentStep?.DurationSeconds ?? 0).ToString(@"mm\:ss\.f");
        set { /* parsed in ConfirmStepDurationChange */ }
    }

    public string CurrentStepPositionFormatted
    {
        get
        {
            if (Sequence is null || CurrentStep is null) return "00:00.0 - 00:00.0";
            double start = 0;
            for (int i = 0; i < _currentStepIndex; i++)
                start += Sequence.Steps[i].DurationSeconds;
            double end = start + CurrentStep.DurationSeconds;
            return $"{TimeSpan.FromSeconds(start):mm\\:ss\\.f} - {TimeSpan.FromSeconds(end):mm\\:ss\\.f}";
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentPositionFormatted))]
    public partial double CurrentPosition { get; set; }

    /// <summary>
    /// When position changes (e.g. during playback), update the current step index
    /// to match the position on the timeline.
    /// </summary>
    partial void OnCurrentPositionChanged(double value)
    {
        if (Sequence is null) return;
        double pos = 0;
        for (int i = 0; i < Sequence.Steps.Count; i++)
        {
            pos += Sequence.Steps[i].DurationSeconds;
            if (value < pos)
            {
                if (i != _currentStepIndex)
                    SetCurrentStepIndex(i);
                return;
            }
        }
    }

    public string CurrentPositionFormatted => TimeSpan.FromSeconds(CurrentPosition).ToString(@"mm\:ss\.f");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditDuration))]
    [NotifyPropertyChangedFor(nameof(CanEditStructure))]
    public partial PlayerStateEnum PlayerState { get; set; } = PlayerStateEnum.STOPPED;

    /// <summary>
    /// Duration entry is disabled while playing to avoid timeline inconsistency.
    /// </summary>
    public bool CanEditDuration => PlayerState != PlayerStateEnum.PLAYING;

    /// <summary>
    /// Structural commands (Insert/Append/Delete/Cut/Move/Load/Randomize) are disabled while playing.
    /// </summary>
    public bool CanEditStructure => PlayerState != PlayerStateEnum.PLAYING;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BleIcon))]
    public partial bool IsConnected { get; set; }

    [ObservableProperty]
    public partial bool IsConnecting { get; set; }

    public object BleIcon => IsConnected ? "ble_on.png" : "ble_off.png";

    public string SoundIcon => MphSequence?.HasAudio == true ? "sound.png" : "nosound.png";

    public string SoundDurationFormatted => _audioDuration > 0
        ? TimeSpan.FromSeconds(_audioDuration).ToString(@"mm\:ss")
        : "--:--";

    public double AudioDuration => _audioDuration;

    private double _audioDuration;

    [ObservableProperty]
    public partial int BrightnessValue { get; set; } = 80;

    /// <summary>
    /// Debounce delay before sending a BLE brightness command, to avoid flooding
    /// the device while the user drags the slider.
    /// </summary>
    private const int BrightnessDebounceMs = 200;

    partial void OnBrightnessValueChanged(int value)
    {
        _brightnessDebounceCts?.Cancel();
        _brightnessDebounceCts?.Dispose();
        _brightnessDebounceCts = new CancellationTokenSource();

        _ = DebouncedSendBrightnessAsync(value, _brightnessDebounceCts.Token);
    }

    private async Task DebouncedSendBrightnessAsync(int value, CancellationToken token)
    {
        try
        {
            await Task.Delay(BrightnessDebounceMs, token);
            if (token.IsCancellationRequested) return;
            await _bleService.SendBrightnessAsync(value);
            _logger.LogInformation("Brightness changed to: {Value}", value);
            await SaveGlobalBrightnessAsync(value);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating brightness");
        }
    }

    /// <summary>
    /// Loads the global brightness value from settings and applies it to <see cref="BrightnessValue"/>.
    /// Should be called when the page appears so the slider reflects the last known value and
    /// the device is updated accordingly.
    /// </summary>
    public async Task LoadGlobalBrightnessAsync()
    {
        try
        {
            var settings = await _settingsService.LoadSettingsAsync();
            BrightnessValue = settings.GlobalBrightness;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load global brightness from settings");
        }
    }

    private async Task SaveGlobalBrightnessAsync(int value)
    {
        try
        {
            var settings = await _settingsService.LoadSettingsAsync();
            settings.GlobalBrightness = value;
            await _settingsService.SaveSettingsAsync(settings);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save global brightness to settings");
        }
    }

    partial void OnMphSequenceChanged(MPHSequence? value)
    {
        _ = OnMphSequenceChangedAsync(value);
    }

    private async Task OnMphSequenceChangedAsync(MPHSequence? value)
    {
        if (_currentMphSequence != null)
            _currentMphSequence.PropertyChanged -= OnMphSequencePropertyChanged;

        _currentMphSequence = value;

        if (value is null)
        {
            Sequence = null;
            OnPropertyChanged(nameof(CanSave));
            return;
        }

        value.PropertyChanged += OnMphSequencePropertyChanged;

        try
        {
            value.Sequence ??= await _mes.LoadSequenceAsync(value.DirPath);
            Sequence = value.Sequence;
            _currentStepIndex = 0;
            value.IsModified = false;

            OnPropertyChanged(nameof(CurrentStepIndexDisplay));
            OnPropertyChanged(nameof(CurrentStep));
            OnPropertyChanged(nameof(CurrentStepDurationText));
            OnPropertyChanged(nameof(CurrentStepPositionFormatted));
            OnPropertyChanged(nameof(SequenceDurationFormatted));
            OnPropertyChanged(nameof(NumberOfSteps));
            OnPropertyChanged(nameof(SequenceName));
            OnPropertyChanged(nameof(SequenceAuthor));
            OnPropertyChanged(nameof(SequenceVersion));
            OnPropertyChanged(nameof(SequenceCreatedAtFormatted));
            OnPropertyChanged(nameof(SequenceLastUpdatedFormatted));
            OnPropertyChanged(nameof(CanSave));

            // Load audio info
            string audioPath = await _sequencePlayerService.SetPlayerAsync(value);
            _audioDuration = _sequencePlayerService.AudioDuration;
            OnPropertyChanged(nameof(AudioDuration));
            OnPropertyChanged(nameof(SoundIcon));
            OnPropertyChanged(nameof(SoundDurationFormatted));

            // Extract waveform peaks if audio exists (use full audio duration)
            WaveformPeaks = null;
            if (!string.IsNullOrEmpty(audioPath) && File.Exists(audioPath))
            {
                StartWaveformExtraction(audioPath, 0);
            }

            _logger.LogInformation("Edit sequence loaded: {Name} ({Duration}s, Audio={HasAudio})",
                value.DisplayName, Sequence?.DurationSeconds ?? 0, value.HasAudio);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load sequence from {DirPath}", value.DirPath);
        }
    }

    /// <summary>
    /// Cancels any in-flight waveform extraction and starts a new one for the given audio file.
    /// Ensures only the most recently requested extraction can update <see cref="WaveformPeaks"/>,
    /// preventing a slow/stale extraction (e.g. from a previously loaded sequence on Android) from
    /// overwriting the waveform of the currently loaded sequence.
    /// </summary>
    private void StartWaveformExtraction(string audioPath, double sequenceDuration)
    {
        _waveformExtractionCts?.Cancel();
        _waveformExtractionCts?.Dispose();
        _waveformExtractionCts = new CancellationTokenSource();
        _ = LoadWaveformPeaksAsync(audioPath, sequenceDuration, _waveformExtractionCts);
    }

    /// <summary>
    /// Asynchronously loads waveform peaks from the audio file.
    /// Updates WaveformPeaks property progressively on Android (via callback).
    /// </summary>
    private async Task LoadWaveformPeaksAsync(string audioPath, double sequenceDuration, CancellationTokenSource cts)
    {
        try
        {
            const int peakCount = 1000;
            var peaks = await _peakExtractor.ExtractPeaksAsync(
                audioPath, peakCount, sequenceDuration,
                progressPeaks => MainThread.BeginInvokeOnMainThread(() =>
                {
                    if (!cts.IsCancellationRequested)
                        WaveformPeaks = progressPeaks;
                }),
                cts.Token);

            if (cts.IsCancellationRequested)
                return;

            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (!cts.IsCancellationRequested)
                    WaveformPeaks = peaks;
            });
            _logger.LogInformation("Waveform peaks loaded: {Count} buckets", peaks.Left.Count);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Waveform extraction cancelled for {Path}", audioPath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to extract waveform peaks from {Path}", audioPath);
        }
    }

    /// <summary>
    /// Handles property changes on the current MPHSequence, updating dependent properties as needed.
    /// </summary>
    private void OnMphSequencePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MPHSequence.IsModified))
            OnPropertyChanged(nameof(CanSave));
    }

    [RelayCommand]
    private async Task SaveSequenceAsync()
    {
        if (MphSequence is null || Sequence is null) return;

        string oldDirPath = MphSequence.DirPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string currentDirName = Path.GetFileName(oldDirPath);
        string expectedDirName = StringNormalizer.ToSafeFolderName(Sequence.Name);
        string newDirPath = oldDirPath;

        try
        {
            if (currentDirName != expectedDirName && Directory.Exists(oldDirPath))
            {
                string parentDir = Path.GetDirectoryName(oldDirPath) ?? string.Empty;
                newDirPath = Path.Combine(parentDir, expectedDirName);

                if (Directory.Exists(newDirPath))
                {
                    _logger.LogWarning("Target directory exists, removing before rename: {NewDirPath}", newDirPath);
                    Directory.Delete(newDirPath, recursive: true);
                }

                await _sequencePlayerService.StopPlayerAsync();
                _sequencePlayerService.ReleaseAudioResources();
                Directory.Move(oldDirPath, newDirPath);

                MphSequence.DirPath = newDirPath;
                MphSequence.DirName = expectedDirName;
                _logger.LogInformation("Renamed sequence directory from '{OldDir}' to '{NewDir}'", oldDirPath, newDirPath);
            }

            // Sync metadata from edited values
            MphSequence.Metadata.Name = Sequence.Name;
            if (double.TryParse(Sequence.Version, out var version))
                MphSequence.Metadata.Version = (float)version;
            Sequence.LastUpdated = DateTime.Now;

            await _mes.SaveMPHSequencesAsync(MphSequence.DirPath, MphSequence);
            MphSequence.IsModified = false;
            OnPropertyChanged(nameof(SequenceName));
            OnPropertyChanged(nameof(SequenceLastUpdatedFormatted));
            _logger.LogInformation("Sequence saved to {DirPath}", MphSequence.DirPath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save sequence to {DirPath}", MphSequence.DirPath);
        }
    }

    [RelayCommand]
    private async Task ReloadOriginalSequenceAsync()
    {
        if (MphSequence is null || _mes is null) return;

        try
        {
            _logger.LogInformation("Reloading original sequence from {DirPath}", MphSequence.DirPath);
            MphSequence.Sequence = null;
            MphSequence.IsModified = false;
            await OnMphSequenceChangedAsync(MphSequence);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to reload original sequence from {DirPath}", MphSequence.DirPath);
        }
    }

    /// <summary>
    /// Debounce delay before sending an UpdateStep command.
    /// </summary>
    private const int StepUpdateDebounceMs = 300;

    [RelayCommand]
    private void StepChanged()
    {
        if (MphSequence is not null)
        {
            MphSequence.IsModified = true;
            _logger.LogInformation("Step changed, sequence marked as modified");
        }
        ScheduleStepUpdate();
    }

    /// <summary>
    /// Schedules a debounced UpdateStep command for the current step.
    /// Only sends when the device has an active session (Play or Pause, not Stop).
    /// </summary>
    /// <param name="seekAfterUpdate">If true, sends a Seek command after the update to resync firmware position.</param>
    private void ScheduleStepUpdate(bool seekAfterUpdate = false)
    {
        if (Sequence is null || CurrentStep is null) return;
        if (PlayerState == PlayerStateEnum.STOPPED) return;

        _stepUpdateDebounceCts?.Cancel();
        _stepUpdateDebounceCts?.Dispose();
        _stepUpdateDebounceCts = new CancellationTokenSource();

        int stepIndex = _currentStepIndex;
        Step step = CurrentStep;
        double positionMs = CurrentPosition * 1000.0;
        _ = DebouncedSendStepUpdateAsync(stepIndex, step, seekAfterUpdate, positionMs, _stepUpdateDebounceCts.Token);
    }

    private async Task DebouncedSendStepUpdateAsync(int stepIndex, Step step, bool seekAfter, double positionMs, CancellationToken token)
    {
        try
        {
            await Task.Delay(StepUpdateDebounceMs, token);
            if (token.IsCancellationRequested) return;
            await _bleService.UpdateStepAsync(stepIndex, step);
            _logger.LogInformation("{Transport} UpdateStep sent for step {Index}", _bleService.IsWifiTransportActive ? "WiFi" : "BLE", stepIndex);

            if (seekAfter)
            {
                await _bleService.SeekAsync((int)positionMs);
                _logger.LogInformation("{Transport} Seek sent to {PositionMs}ms after step update", _bleService.IsWifiTransportActive ? "WiFi" : "BLE", (int)positionMs);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error sending UpdateStep for step {Index}", stepIndex);
        }
    }

    [RelayCommand]
    private void FirstStep() => SetCurrentStepIndex(0, moveCursor: true);

    [RelayCommand]
    private void PreviousStep() => SetCurrentStepIndex(_currentStepIndex - 1, moveCursor: true);

    [RelayCommand]
    private void NextStep() => SetCurrentStepIndex(_currentStepIndex + 1, moveCursor: true);

    [RelayCommand]
    private void LastStep() => SetCurrentStepIndex((Sequence?.Steps.Count ?? 1) - 1, moveCursor: true);

    private void SetCurrentStepIndex(int index, bool moveCursor = false)
    {
        int count = Sequence?.Steps.Count ?? 0;
        if (count == 0) return;
        _currentStepIndex = Math.Clamp(index, 0, count - 1);
        OnPropertyChanged(nameof(CurrentStepIndexDisplay));
        OnPropertyChanged(nameof(CurrentStep));
        OnPropertyChanged(nameof(CurrentStepDurationText));
        OnPropertyChanged(nameof(CurrentStepPositionFormatted));

        if (moveCursor)
        {
            double start = GetStepStartTime(_currentStepIndex);
            CurrentPosition = start;
            _ = _sequencePlayerService.SeekToPositionAsync(start);
        }
    }

    /// <summary>
    /// Returns the start time (in seconds) of the step at the given index.
    /// </summary>
    private double GetStepStartTime(int stepIndex)
    {
        if (Sequence is null) return 0;
        double start = 0;
        for (int i = 0; i < stepIndex; i++)
            start += Sequence.Steps[i].DurationSeconds;
        return start;
    }

    [RelayCommand]
    private void AppendStep()
    {
        if (Sequence is null || MphSequence is null) return;
        var newStep = CurrentStep?.Clone() ?? new Step { DurationSeconds = 1.0 };
        Sequence.Steps.Add(newStep);
        SetCurrentStepIndex(Sequence.Steps.Count - 1);
        OnSequenceStructureChanged();
    }

    [RelayCommand]
    private void InsertStep()
    {
        if (Sequence is null || MphSequence is null) return;
        var newStep = CurrentStep?.Clone() ?? new Step { DurationSeconds = 1.0 };
        Sequence.Steps.Insert(_currentStepIndex, newStep);
        SetCurrentStepIndex(_currentStepIndex);
        OnSequenceStructureChanged();
    }

    [RelayCommand]
    private void DeleteStep()
    {
        if (Sequence is null || MphSequence is null || Sequence.Steps.Count <= 1) return;
        Sequence.Steps.RemoveAt(_currentStepIndex);
        SetCurrentStepIndex(Math.Min(_currentStepIndex, Sequence.Steps.Count - 1));
        OnSequenceStructureChanged();
    }

    /// <summary>
    /// Called after any structural change (insert/append/delete/cut).
    /// Updates local UI state and reloads the full sequence on the device.
    /// </summary>
    private void OnSequenceStructureChanged()
    {
        MphSequence!.IsModified = true;
        _logger.LogInformation("Sequence structure changed (insert/append/delete/cut)");
        OnPropertyChanged(nameof(NumberOfSteps));
        OnPropertyChanged(nameof(SequenceDurationFormatted));
        OnPropertyChanged(nameof(TotalDurationSeconds));
        OnPropertyChanged(nameof(StepInfos));
        RecalculateCurrentStepFromPosition();
        _ = ReloadSequenceOnDeviceAsync();
    }

    /// <summary>
    /// Sends the full sequence to the device. If paused, also sends a seek
    /// to maintain the current playback position.
    /// </summary>
    private async Task ReloadSequenceOnDeviceAsync()
    {
        if (Sequence is null) return;
        if (PlayerState == PlayerStateEnum.STOPPED) return;
        try
        {
            await _bleService.LoadSequenceAsync(Sequence);
            _logger.LogInformation("Full sequence reloaded on device after structural change");

            if (PlayerState == PlayerStateEnum.PAUSED)
            {
                int positionMs = (int)(CurrentPosition * 1000.0);
                await _bleService.SeekAsync(positionMs);
                _logger.LogInformation("Seek sent to {PositionMs}ms after sequence reload", positionMs);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reloading sequence on device");
        }
    }

    [RelayCommand]
    private void RandomizeStep()
    {
        // TODO: implement random step generation later
    }

    [RelayCommand]
    private void SetRandomProperties()
    {
        // TODO: implement random properties later
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task PlayPausePlayerAsync()
    {
        if (MphSequence is null) return;

        if (PlayerState == PlayerStateEnum.PLAYING)
        {
            await _sequencePlayerService.PausePlayerAsync();
        }
        else
        {
            // When starting from stopped, the device still holds the last loaded values.
            // Push the current step and brightness first so the latest edits are played.
            if (PlayerState == PlayerStateEnum.STOPPED)
            {
                if (CurrentStep is not null)
                {
                    try
                    {
                        await _bleService.UpdateStepAsync(_currentStepIndex, CurrentStep);
                        _logger.LogInformation("{Transport} UpdateStep sent before play for step {Index}", _bleService.IsWifiTransportActive ? "WiFi" : "BLE", _currentStepIndex);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to send UpdateStep before play");
                    }
                }

                try
                {
                    await _bleService.SendBrightnessAsync(BrightnessValue);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to send brightness before play");
                }
            }

            await _sequencePlayerService.StartPlayerAsync();
        }
    }

    [RelayCommand]
    private async Task StopPlayerAsync()
    {
        await _sequencePlayerService.StopPlayerAsync();
    }

    /// <summary>
    /// Called when the user starts dragging the timeline cursor.
    /// Pauses playback so the position doesn't fight with the timer loop.
    /// </summary>
    [RelayCommand]
    private async Task TimelineDragStartedAsync(double position)
    {
        _wasPlayingBeforeDrag = PlayerState == PlayerStateEnum.PLAYING;
        if (_wasPlayingBeforeDrag)
            await _sequencePlayerService.PausePlayerAsync();
    }

    /// <summary>
    /// Called when the user finishes dragging the timeline cursor.
    /// Seeks to the new position and resumes playback if it was playing before the drag.
    /// </summary>
    [RelayCommand]
    private async Task TimelineDragCompletedAsync(double position)
    {
        await _sequencePlayerService.SeekToPositionAsync(position);
        if (_wasPlayingBeforeDrag)
            await _sequencePlayerService.StartPlayerAsync();
    }

    private bool _wasPlayingBeforeDrag;

    [RelayCommand]
    private async Task ToggleBleAsync()
    {
        if (IsConnected)
            await _bleService.ForceDisconnectAsync();
        else
            await _bleService.ConnectAsync();
    }

    /// <summary>
    /// Parses a time string in "ss", "ss.f" or "mm:ss.f" format into total seconds.
    /// Returns false and logs a warning if the input is not valid.
    /// </summary>
    private bool TryParseTimeString(string? input, out double totalSeconds)
    {
        totalSeconds = 0;
        if (string.IsNullOrWhiteSpace(input)) return false;

        if (input.Contains(':'))
        {
            var parts = input.Split(':');
            if (parts.Length == 2
                && int.TryParse(parts[0], out int minutes)
                && double.TryParse(parts[1], System.Globalization.NumberStyles.Any,
                     System.Globalization.CultureInfo.InvariantCulture, out double seconds)
                && minutes >= 0 && seconds >= 0 && seconds < 60)
            {
                totalSeconds = minutes * 60 + seconds;
                return true;
            }
        }
        else if (double.TryParse(input, System.Globalization.NumberStyles.Any,
                     System.Globalization.CultureInfo.InvariantCulture, out double value))
        {
            totalSeconds = value;
            return true;
        }

        _logger.LogWarning("Invalid time format: {Input}", input);
        return false;
    }

    /// <summary>
    /// Parses user input for step duration (accepts "ss" or "mm:ss") and applies it.
    /// Updates the current step's DurationSeconds and refreshes the sequence duration display.
    /// </summary>
    [RelayCommand]
    private void ConfirmStepDurationChange(string? durationText)
    {
        if (MphSequence is null || Sequence is null || CurrentStep is null || string.IsNullOrWhiteSpace(durationText))
            return;

        if (!TryParseTimeString(durationText, out double newDurationSeconds) || newDurationSeconds <= 0)
        {
            _logger.LogWarning("Duration must be positive: {Input}", durationText);
            OnPropertyChanged(nameof(CurrentStepDurationText));
            return;
        }

        double oldDuration = CurrentStep.DurationSeconds;
        CurrentStep.DurationSeconds = newDurationSeconds;

        OnPropertyChanged(nameof(CurrentStepDurationText));
        OnPropertyChanged(nameof(CurrentStepPositionFormatted));
        OnPropertyChanged(nameof(SequenceDurationFormatted));
        OnPropertyChanged(nameof(TotalDurationSeconds));
        OnPropertyChanged(nameof(StepInfos));
        MphSequence.IsModified = true;

        _logger.LogInformation("Step {Index} duration changed from {Old}s to {New}s",
            _currentStepIndex + 1, oldDuration, newDurationSeconds);

        // Recalculate which step the cursor is now in after the duration change
        RecalculateCurrentStepFromPosition();

        // In pause mode, send seek after update so firmware repositions correctly
        bool seekAfter = PlayerState == PlayerStateEnum.PAUSED;
        ScheduleStepUpdate(seekAfter);
    }

    /// <summary>
    /// Recalculates _currentStepIndex based on CurrentPosition after a duration change.
    /// </summary>
    private void RecalculateCurrentStepFromPosition()
    {
        if (Sequence is null) return;
        double pos = 0;
        for (int i = 0; i < Sequence.Steps.Count; i++)
        {
            pos += Sequence.Steps[i].DurationSeconds;
            if (CurrentPosition < pos)
            {
                if (i != _currentStepIndex)
                {
                    _currentStepIndex = i;
                    OnPropertyChanged(nameof(CurrentStepIndexDisplay));
                    OnPropertyChanged(nameof(CurrentStep));
                    OnPropertyChanged(nameof(CurrentStepDurationText));
                    OnPropertyChanged(nameof(CurrentStepPositionFormatted));
                }
                return;
            }
        }
        // Position beyond last step — clamp to last
        int lastIdx = Sequence.Steps.Count - 1;
        if (_currentStepIndex != lastIdx)
        {
            _currentStepIndex = lastIdx;
            OnPropertyChanged(nameof(CurrentStepIndexDisplay));
            OnPropertyChanged(nameof(CurrentStep));
            OnPropertyChanged(nameof(CurrentStepDurationText));
            OnPropertyChanged(nameof(CurrentStepPositionFormatted));
        }
    }


    [RelayCommand]
    private async Task LoadStepAsync()
    {
        if (Sequence is null || MphSequence is null) return;

        string stepsDirectory = AppDirectories.GetStepsDirectory();
        string[] names = Directory.GetFiles(stepsDirectory, "*.json")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(n => n is not null)
            .Select(n => n!)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (names.Length == 0)
        {
            await Shell.Current.DisplayAlertAsync("Load Step", "No saved steps found.", "OK");
            return;
        }

        string choice = await Shell.Current.DisplayActionSheetAsync("Load Step", "Cancel", null, names);
        if (string.IsNullOrEmpty(choice) || choice == "Cancel") return;

        string path = Path.Combine(stepsDirectory, choice + ".json");
        try
        {
            var loadedStep = await JsonBase.LoadJsonFileAsync<Step>(path);
            double oldDuration = Sequence.Steps[_currentStepIndex].DurationSeconds;
            loadedStep.DurationSeconds = oldDuration;
            Sequence.Steps[_currentStepIndex] = loadedStep;

            MphSequence.IsModified = true;
            OnPropertyChanged(nameof(CurrentStep));
            OnPropertyChanged(nameof(CurrentStepDurationText));
            OnPropertyChanged(nameof(CurrentStepPositionFormatted));
            _logger.LogInformation("Step loaded from {Path} into position {Index}", path, _currentStepIndex + 1);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load step from {Path}", path);
            await Shell.Current.DisplayAlertAsync("Load Step", $"Failed to load step: {ex.Message}", "OK");
        }
    }


    [RelayCommand]
    private async Task CutStepAsync()
    {
        if (MphSequence is null || Sequence is null || CurrentStep is null) return;

        double stepStart = 0;
        for (int i = 0; i < _currentStepIndex; i++)
            stepStart += Sequence.Steps[i].DurationSeconds;

        double stepEnd = stepStart + CurrentStep.DurationSeconds;
        string defaultCutPosition = TimeSpan.FromSeconds(CurrentPosition).ToString(@"mm\:ss\.f");

        string? result = await Shell.Current.DisplayPromptAsync(
            "Cut Step",
            $"Cut the current step at position (between {TimeSpan.FromSeconds(stepStart):mm\\:ss\\.f} and {TimeSpan.FromSeconds(stepEnd):mm\\:ss\\.f}):",
            "OK",
            "Cancel",
            placeholder: "mm:ss or seconds",
            initialValue: defaultCutPosition);

        if (string.IsNullOrWhiteSpace(result) || result == "Cancel")
            return;

        if (!TryParseTimeString(result, out double cutPosition))
        {
            OnPropertyChanged(nameof(CurrentStepPositionFormatted));
            return;
        }

        double splitTime = cutPosition - stepStart;
        if (splitTime <= 0.1 || splitTime >= CurrentStep.DurationSeconds - 0.1)
        {
            _logger.LogWarning("Cut position {Position} is too close to step boundaries ({Start} - {End})",
                cutPosition, stepStart, stepEnd);
            await Shell.Current.DisplayAlertAsync("Cut Step", "Cut position is too close to the step boundaries.", "OK");
            return;
        }

        var newStep = CurrentStep.Clone();
        if (newStep is null)
        {
            _logger.LogWarning("Failed to clone current step for cut");
            return;
        }

        double originalDuration = CurrentStep.DurationSeconds;
        CurrentStep.DurationSeconds = splitTime;
        newStep.DurationSeconds = originalDuration - splitTime;
        Sequence.Steps.Insert(_currentStepIndex + 1, newStep);

        _logger.LogInformation("Cut step {Index} at {Cut}s into {First}s and {Second}s",
            _currentStepIndex + 1, splitTime, CurrentStep.DurationSeconds, newStep.DurationSeconds);

        OnSequenceStructureChanged();
    }

    [RelayCommand]
    private async Task MoveBorderAsync()
    {
        if (MphSequence is null || Sequence is null || CurrentStep is null) return;
        if (_currentStepIndex >= Sequence.Steps.Count - 1) return;

        var nextStep = Sequence.Steps[_currentStepIndex + 1];

        double stepStart = 0;
        for (int i = 0; i < _currentStepIndex; i++)
            stepStart += Sequence.Steps[i].DurationSeconds;

        double currentEnd = stepStart + CurrentStep.DurationSeconds;
        double minEnd = stepStart + 1.0;
        double maxEnd = currentEnd + nextStep.DurationSeconds - 1.0;

        string defaultPosition = TimeSpan.FromSeconds(currentEnd).ToString(@"mm\:ss\.f");

        string? result = await Shell.Current.DisplayPromptAsync(
            "Move Border",
            $"Move border between step {_currentStepIndex + 1} and {_currentStepIndex + 2} (between {TimeSpan.FromSeconds(minEnd):mm\\:ss\\.f} and {TimeSpan.FromSeconds(maxEnd):mm\\:ss\\.f}):",
            "OK",
            "Cancel",
            placeholder: "mm:ss or seconds",
            initialValue: defaultPosition);

        if (string.IsNullOrWhiteSpace(result) || result == "Cancel")
            return;

        if (!TryParseTimeString(result, out double newEndPosition))
            return;

        if (newEndPosition < minEnd || newEndPosition > maxEnd)
        {
            _logger.LogWarning("Move border rejected: {NewEnd} outside [{Min}, {Max}]", newEndPosition, minEnd, maxEnd);
            await Shell.Current.DisplayAlertAsync("Move Border", "New border position is outside the allowed range (both steps must stay at least 1 second).", "OK");
            return;
        }

        double delta = newEndPosition - currentEnd;
        CurrentStep.DurationSeconds += delta;
        nextStep.DurationSeconds -= delta;

        MphSequence.IsModified = true;
        OnPropertyChanged(nameof(CurrentStepDurationText));
        OnPropertyChanged(nameof(CurrentStepPositionFormatted));
        OnPropertyChanged(nameof(SequenceDurationFormatted));
        OnPropertyChanged(nameof(TotalDurationSeconds));
        OnPropertyChanged(nameof(StepInfos));

        _logger.LogInformation("Border moved between steps {Index1} and {Index2}: {OldEnd}s -> {NewEnd}s",
            _currentStepIndex + 1, _currentStepIndex + 2, currentEnd, newEndPosition);

        await ReloadSequenceOnDeviceAsync();
    }

    [RelayCommand]
    private async Task AddAudio()
    {
        if (MphSequence is null) return;

        try
        {
            var mp3Type = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
            {
                { DevicePlatform.iOS, new[] { "public.mp3" } },
                { DevicePlatform.Android, new[] { "audio/mpeg", "audio/mp3" } },
                { DevicePlatform.WinUI, new[] { ".mp3" } },
                { DevicePlatform.macOS, new[] { "public.mp3" } }
            });

            var options = new PickOptions
            {
                PickerTitle = "Select an MP3 file",
                FileTypes = mp3Type
            };

            var result = await FilePicker.Default.PickAsync(options);
            if (result is null)
            {
                _logger.LogInformation("Add audio cancelled - no file selected");
                return;
            }

            _logger.LogInformation("Selected audio file: {FileName}", result.FileName);

            bool useFile = await Shell.Current.DisplayAlertAsync(
                "Add Audio",
                $"Use '{result.FileName}' as audio for this sequence?",
                "Yes",
                "No");

            if (!useFile)
            {
                _logger.LogInformation("Add audio cancelled by user");
                return;
            }

            string audioPath = Path.Combine(MphSequence.DirPath, "sound.mp3");
            bool alreadyExists = File.Exists(audioPath);

            if (alreadyExists)
            {
                bool overwrite = await Shell.Current.DisplayAlertAsync(
                    "Replace Audio",
                    "A sound.mp3 file already exists for this sequence. Replace it?",
                    "Replace",
                    "Cancel");

                if (!overwrite)
                {
                    _logger.LogInformation("Add audio cancelled - user chose not to overwrite");
                    return;
                }
            }

            _logger.LogInformation("Copying audio to {Path}", audioPath);
            await using (var sourceStream = await result.OpenReadAsync())
            await using (var destinationStream = File.Create(audioPath))
            {
                await sourceStream.CopyToAsync(destinationStream);
                await destinationStream.FlushAsync();
            }

            MphSequence.HasAudio = true;
            MphSequence.IsModified = true;

            // Load the audio into the player and refresh the waveform
            string loadedPath = await _sequencePlayerService.SetPlayerAsync(MphSequence);
            _audioDuration = _sequencePlayerService.AudioDuration;
            OnPropertyChanged(nameof(AudioDuration));
            OnPropertyChanged(nameof(SoundIcon));
            OnPropertyChanged(nameof(SoundDurationFormatted));

            WaveformPeaks = null;
            if (!string.IsNullOrEmpty(loadedPath) && File.Exists(loadedPath))
            {
                StartWaveformExtraction(loadedPath, 0);
            }

            _logger.LogInformation("Audio added successfully: {Path}", audioPath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding audio");
            await Shell.Current.DisplayAlertAsync(
                "Error",
                $"Failed to add audio: {ex.Message}",
                "OK");
        }
    }
}
