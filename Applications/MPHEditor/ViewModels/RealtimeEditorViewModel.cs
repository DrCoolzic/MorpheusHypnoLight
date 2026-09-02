using System.Threading;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.Controls;
using MPHCore.Models;
using MPHCore.Services;
using MPHEditor.Services;
using MPHEditor.Utilities;

namespace MPHEditor.ViewModels;

/// <summary>
/// ViewModel for the realtime step editor page.
/// Loads a single zero-duration step onto the device and exposes play/stop controls.
/// </summary>
public partial class RealtimeEditorViewModel : ObservableObject
{
    private readonly IBleService _bleService;
    private readonly ILogger<RealtimeEditorViewModel> _logger;
    private readonly ISettingsService _settingsService;
    private readonly MainViewModel _mvm;
    private int _updateRequestId;
    private int _brightnessRequestId;

    [ObservableProperty]
    public partial Step CurrentStep { get; set; }

    [ObservableProperty]
    public partial double Brightness { get; set; }

    [ObservableProperty]
    public partial bool IsPlaying { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BleIcon))]
    public partial bool IsConnected { get; set; }

    [ObservableProperty]
    public partial bool IsConnecting { get; set; }

    public object BleIcon => IsConnected ? "ble_on.png" : "ble_off.png";

    // Wi-Fi status/icon/provisioning and thermal readings are owned by MainViewModel
    // (singleton); simply forward its property changes so this page stays in sync.
    public object WifiIcon => _mvm.WifiIcon;
    public string WifiStatusMessage => _mvm.WifiStatusMessage;
    public ICommand ToggleWifiCommand => _mvm.ToggleWifiCommand;
    public bool WifiNotConnected => _mvm.WifiNotConnected;
    public string ThermalTemperatureText => _mvm.ThermalTemperatureText;
    public string ThermalFanRpmText => _mvm.ThermalFanRpmText;

    public RealtimeEditorViewModel(IBleService bleService, ILogger<RealtimeEditorViewModel> logger, ISettingsService settingsService, MainViewModel mvm)
    {
        _bleService = bleService;
        _logger = logger;
        _settingsService = settingsService;
        _mvm = mvm;
        CurrentStep = CreateSampleStep();
        Brightness = 80.0;

        IsConnected = _bleService.IsConnected;
        IsConnecting = _bleService.IsConnecting;
        _bleService.ConnectedChanged += (_, isConnected) =>
            MainThread.BeginInvokeOnMainThread(() => IsConnected = isConnected);
        _bleService.ConnectingChanged += (_, isConnecting) =>
            MainThread.BeginInvokeOnMainThread(() => IsConnecting = isConnecting);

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

        _ = LoadSequenceAsync();
    }

    [RelayCommand]
    private async Task ToggleBleAsync()
    {
        if (IsConnected)
            await _bleService.ForceDisconnectAsync();
        else
            await _bleService.ConnectAsync();
    }

    private async Task LoadSequenceAsync()
    {
        if (!_bleService.IsConnected)
        {
            _logger.LogWarning("Not connected, skipping realtime sequence load");
            return;
        }

        var sequence = new Sequence
        {
            Name = "Realtime",
            Steps = new List<Step> { CurrentStep }
        };

        try
        {
            _logger.LogInformation("Loading realtime sequence");
            await _bleService.LoadSequenceAsync(sequence);
            await _bleService.SendBrightnessAsync((int)Brightness);
            _logger.LogInformation("Realtime sequence loaded");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load realtime sequence");
        }
    }

    [RelayCommand]
    private async Task PlayAsync()
    {
        if (!_bleService.IsConnected)
        {
            _logger.LogWarning("Not connected, skipping realtime play");
            return;
        }

        try
        {
            // When stopped, the step updates are not sent to the device.  Push the
            // current step and brightness now so the device starts from the values
            // currently shown in the editor, not from a stale step.
            _logger.LogInformation("Sending realtime step before play");
            await _bleService.UpdateStepAsync(0, CurrentStep);
            await _bleService.SendBrightnessAsync((int)Brightness);

            _logger.LogInformation("Sending realtime PLAY command");
            await _bleService.PlayAsync();
            IsPlaying = true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start realtime playback");
        }
    }

    [RelayCommand]
    private async Task StopAsync()
    {
        _logger.LogInformation("Sending realtime STOP command");
        await _bleService.StopAsync();
        IsPlaying = false;
    }

    [RelayCommand]
    private async Task SaveStepAsync()
    {
        string? name = await Shell.Current.DisplayPromptAsync(
            "Save Step", "Enter a name for this step:", initialValue: "Step");
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        foreach (char invalidChar in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(invalidChar, '_');
        }

        string path = Path.Combine(AppDirectories.GetStepsDirectory(), name + ".json");
        if (File.Exists(path))
        {
            bool overwrite = await Shell.Current.DisplayAlertAsync(
                "Save Step", $"'{name}' already exists. Overwrite it?", "Overwrite", "Cancel");
            if (!overwrite)
            {
                return;
            }
        }

        try
        {
            await CurrentStep.SaveJsonFileAsync(path);
            _logger.LogInformation("Step saved to {Path}", path);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save step to {Path}", path);
            await Shell.Current.DisplayAlertAsync("Save Step", $"Failed to save step: {ex.Message}", "OK");
        }
    }

    [RelayCommand]
    private async Task LoadStepAsync()
    {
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
        if (string.IsNullOrEmpty(choice) || choice == "Cancel")
        {
            return;
        }

        string path = Path.Combine(stepsDirectory, choice + ".json");
        try
        {
            CurrentStep = await JsonBase.LoadJsonFileAsync<Step>(path);
            _logger.LogInformation("Step loaded from {Path}", path);
            await UpdateStepAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load step from {Path}", path);
            await Shell.Current.DisplayAlertAsync("Load Step", $"Failed to load step: {ex.Message}", "OK");
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task UpdateStepAsync()
    {
        // "Latest request wins" debounce: bump a request id instead of cancelling a
        // CancellationTokenSource, to avoid noisy (harmless) TaskCanceledException churn
        // in the debugger output while dragging a RotaryButton.
        int requestId = Interlocked.Increment(ref _updateRequestId);
        try
        {
            _logger.LogDebug("Scheduling realtime UPDATE_STEP");
            await Task.Delay(200);
            if (requestId != _updateRequestId)
            {
                _logger.LogDebug("Realtime step update superseded");
                return;
            }
            if (!IsPlaying)
            {
                _logger.LogDebug("Skipping realtime update while stopped");
                return;
            }
            if (!_bleService.IsConnected)
            {
                _logger.LogWarning("Not connected, skipping realtime step update");
                return;
            }
            _logger.LogInformation("Sending realtime UPDATE_STEP");
            await _bleService.UpdateStepAsync(0, CurrentStep);
            _logger.LogInformation("Realtime step updated");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to update realtime step");
        }
    }

    partial void OnBrightnessChanged(double value)
    {
        _ = DebouncedSendBrightnessAsync((int)value);
    }

    private async Task DebouncedSendBrightnessAsync(int value)
    {
        int requestId = Interlocked.Increment(ref _brightnessRequestId);
        try
        {
            await Task.Delay(200);

            if (requestId != _brightnessRequestId)
            {
                // A newer brightness value arrived before the delay expired.
                return;
            }

            await _bleService.SendBrightnessAsync(value);
            _logger.LogInformation("Brightness changed to: {value}", value);
            await SaveGlobalBrightnessAsync(value);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating brightness");
        }
    }

    /// <summary>
    /// Loads the global brightness value from settings and applies it to <see cref="Brightness"/>.
    /// Should be called when the page appears so the slider reflects the last known value and
    /// the device is updated accordingly.
    /// </summary>
    public async Task LoadGlobalBrightnessAsync()
    {
        try
        {
            var settings = await _settingsService.LoadSettingsAsync();
            Brightness = settings.GlobalBrightness;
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

    private static Step CreateSampleStep()
    {
        var step = new Step { DurationSeconds = 0.0 };

        for (int i = 0; i < 5; i++)
        {
            step.Oscillators.Add(new Oscillator
            {
                Waveform = OscillatorWaveform.Sine,
                PhaseDegrees = i * 90.0,
                Frequency = new Modulator { Mode = ModulatorMode.Static, Value = 10.0 + i },
                Brightness = new Modulator { Mode = ModulatorMode.Static, Value = 0.5 },
                Duty = new Modulator { Mode = ModulatorMode.Static, Value = 0.5 },
            });
        }

        return step;
    }
}
