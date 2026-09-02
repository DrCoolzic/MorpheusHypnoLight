using System;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using MPHCore.Localization;
using MPHCore.Models;
using MPHCore.Services;
using MPHCore.Utilities;
using MPHEditor.Services;
using MPHEditor.Utilities;

namespace MPHEditor.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly ILogger<MainViewModel> _logger;
    private readonly IBleService _bleService;
    //private readonly ISequencePlayerService _sequencePlayerService;
    private readonly IMPHElementService _mes;
    private readonly IEditorModeService _editorModeService;
    private readonly ISettingsService _settingsService;
    private bool _isRestoringSelection;

    //private Sequence? _currentSequence;
    //private MPHSequence? _currentMphSequence;
    private bool _connectCommand = false;
    private WifiStatus? _lastWifiStatus;
    private readonly IFirmwareUpdateService _firmwareUpdateService;
    private FirmwarePackage? _latestFirmwarePackage;
    private readonly IThermalService _thermalService;

    public MainViewModel(
        ILogger<MainViewModel> logger,
        IBleService bleService,
        // ISequencePlayerService sequencePlayerService,
        IMPHElementService mpHElementService,
        IEditorModeService editorModeService,
        IFirmwareUpdateService firmwareUpdateService,
        IThermalService thermalService,
        ISettingsService settingsService)
    {
        _logger = logger;
        _bleService = bleService;
        _firmwareUpdateService = firmwareUpdateService;
        //_sequencePlayerService = sequencePlayerService;
        _mes = mpHElementService;
        _editorModeService = editorModeService;
        _thermalService = thermalService;
        _settingsService = settingsService;

        // Subscribe to thermal status updates (polled roughly once a minute by IThermalService).
        _thermalService.ThermalStatusUpdated += (sender, status) =>
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                ThermalTemperatureText = $"{status.TemperatureCelsius:F1} \u00b0C";
                ThermalFanRpmText = $"{status.FanRpm} RPM";
            });
        };

        IsEditorMode = _editorModeService.IsEditorMode;
        _editorModeService.PropertyChanged += (_, _) =>
        {
            MainThread.BeginInvokeOnMainThread(() => IsEditorMode = _editorModeService.IsEditorMode);
        };

        // Subscribe to ble status changes
        _bleService.StatusChanged += (sender, status) =>
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                BleStatusMessage = status;
            });
        };

        // Subscribe to connection changes
        _bleService.ConnectingChanged += (sender, isConnecting) => IsConnecting = isConnecting;
        _bleService.ConnectedChanged += (sender, isConnected) =>
        {
            IsConnected = isConnected;
            if (isConnected)
            {
                // BLE may have just (re)connected while the device already auto-reconnected
                // to Wi-Fi in the background; query the current state instead of waiting for
                // a notification that may never come. See doc/communication_protocol.md
                // (Scenario B).
                _ = RefreshWifiStatusAsync();
            }
            else
            {
                CurrentWifiState = WifiState.Disconnected;
                WifiStatusMessage = "Wi-Fi: unknown (BLE disconnected)";
            }
        };

        // Subscribe to Wi-Fi status changes (unsolicited state changes and GetWifiStatusAsync replies)
        _bleService.WifiStatusChanged += (sender, status) =>
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                _lastWifiStatus = status;
                CurrentWifiState = status.State;
                WifiStatusMessage = BuildWifiStatusMessage(status);
            });
        };

        // Subscribe to actual command transport switches (BLE <-> Wi-Fi); this can lag behind
        // or differ from WifiStatusChanged, e.g. when the device is Wi-Fi connected but the
        // phone itself cannot reach it over TCP.
        IsWifiTransportActive = _bleService.IsWifiTransportActive;
        _bleService.WifiTransportActiveChanged += (sender, active) =>
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                IsWifiTransportActive = active;
                if (_lastWifiStatus is { } status)
                    WifiStatusMessage = BuildWifiStatusMessage(status);
            });
        };

        _logger.LogInformation("Initializing MainViewModel");
        _ = InitializeAsync();

    }



    [ObservableProperty]
    public partial bool IsConnecting { get; set; } = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BleIcon))]
    public partial bool IsConnected { get; set; }
    public object BleIcon => IsConnected ? "ble_on.png" : "ble_off.png";

    [ObservableProperty]
    public partial string BleStatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WifiIcon))]
    [NotifyPropertyChangedFor(nameof(WifiNotConnected))]
    public partial WifiState CurrentWifiState { get; set; } = WifiState.Disconnected;

    public bool WifiNotConnected => CurrentWifiState == WifiState.Disconnected;

    /// <summary>
    /// Whether commands are actually being routed over Wi-Fi right now. This can be false
    /// even when <see cref="CurrentWifiState"/> is <see cref="WifiState.Connected"/> (device
    /// connected to its Wi-Fi network, but the phone/app cannot reach it over TCP, e.g. the
    /// phone's own Wi-Fi is off), in which case commands transparently fall back to BLE.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WifiIcon))]
    public partial bool IsWifiTransportActive { get; set; }

    public object WifiIcon => IsWifiTransportActive ? "wifi_on.png" : "wifi_off.png";

    [ObservableProperty]
    public partial string WifiStatusMessage { get; set; } = "Wi-Fi: unknown";

    [ObservableProperty]
    public partial string ThermalTemperatureText { get; set; } = "-- \u00b0C";

    [ObservableProperty]
    public partial string ThermalFanRpmText { get; set; } = "-- RPM";

    [ObservableProperty]
    public partial Version? DeviceFirmwareVersion { get; set; }

    [ObservableProperty]
    public partial Version? AvailableFirmwareVersion { get; set; }

    [ObservableProperty]
    public partial bool IsUpdatingFirmware { get; set; }

    [ObservableProperty]
    public partial double FirmwareUpdateProgress { get; set; }

    [ObservableProperty]
    public partial bool FirmwareUpdateButtonVisible { get; set; }

    public bool FirmwareUpdateAvailable =>
        DeviceFirmwareVersion is not null &&
        AvailableFirmwareVersion is not null &&
        IsWifiTransportActive &&
        AvailableFirmwareVersion.CompareTo(DeviceFirmwareVersion) > 0;

    public string FirmwareUpdateMessage =>
        DeviceFirmwareVersion is not null && AvailableFirmwareVersion is not null
            ? $"Device: {DeviceFirmwareVersion} → {AvailableFirmwareVersion}"
            : "No firmware update available";

    partial void OnDeviceFirmwareVersionChanged(Version? value)
    {
        OnPropertyChanged(nameof(FirmwareUpdateAvailable));
        OnPropertyChanged(nameof(FirmwareUpdateMessage));
        UpdateFirmwareButtonVisibility();
    }

    partial void OnAvailableFirmwareVersionChanged(Version? value)
    {
        OnPropertyChanged(nameof(FirmwareUpdateAvailable));
        OnPropertyChanged(nameof(FirmwareUpdateMessage));
        UpdateFirmwareButtonVisibility();
    }

    partial void OnIsWifiTransportActiveChanged(bool value)
    {
        OnPropertyChanged(nameof(FirmwareUpdateAvailable));
        OnPropertyChanged(nameof(FirmwareUpdateMessage));
        UpdateFirmwareButtonVisibility();

        if (value)
        {
            _ = CheckFirmwareUpdateAsync();
        }
    }

    partial void OnIsUpdatingFirmwareChanged(bool value)
    {
        UpdateFirmwareButtonVisibility();
    }

    private void UpdateFirmwareButtonVisibility()
    {
        FirmwareUpdateButtonVisible = FirmwareUpdateAvailable && !IsUpdatingFirmware;
    }

    [ObservableProperty]
    public partial bool IsEditorMode { get; set; }

    /// <summary>
    /// Whether playback should advance to the next sequence in the playlist when the
    /// current one ends with loop mode enabled.
    /// </summary>
    [ObservableProperty]
    public partial bool PlaylistMode { get; set; }

    [ObservableProperty]
    public partial ObservableCollection<MPHCollection> Collections { get; set; } = [];

    [ObservableProperty]
    public partial MPHCollection? SelectedCollection { get; set; }

    [ObservableProperty]
    public partial ObservableCollection<MPHSequence> Sequences { get; set; } = [];

    [ObservableProperty]
    public partial MPHSequence? SelectedSequence { get; set; }

    private MPHSequence? _expandedSequence;

    partial void OnSelectedCollectionChanged(MPHCollection? value)
    {
        Sequences = value is not null
            ? new ObservableCollection<MPHSequence>(value.SequenceItems)
            : [];
        _logger.LogInformation($"SelectedCollectionChanged: {value?.DirName}");
        SelectedSequence = null;

        if (!_isRestoringSelection)
            _ = SaveSelectionAsync();
    }

    /// <summary>
    /// Called when the selected sequence changes. Collapses the previously expanded sequence
    /// and expands the newly selected one.
    /// </summary>
    /// <param name="value">The newly selected sequence, or null if no sequence is selected.</param>
    partial void OnSelectedSequenceChanged(MPHSequence? value)
    {
        if (_expandedSequence is not null)
            _expandedSequence.IsExpanded = false;

        _expandedSequence = value;

        if (value is not null)
            value.IsExpanded = true;

        _logger.LogInformation($"SelectedSequenceChanged: {value?.DisplayName}");

        if (!_isRestoringSelection)
            _ = SaveSelectionAsync();
    }

    /// <summary>
    /// Persists the currently selected collection and sequence directory names so they can be
    /// restored the next time the application starts.
    /// </summary>
    private async Task SaveSelectionAsync()
    {
        try
        {
            var settings = await _settingsService.LoadSettingsAsync();
            settings.LastSelectedCollectionDirName = SelectedCollection?.DirName;
            settings.LastSelectedSequenceDirName = SelectedSequence?.DirName;
            await _settingsService.SaveSettingsAsync(settings);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save selection to settings");
        }
    }


    /// <summary>
    /// Initializes the view model by checking Bluetooth status and starting connection attempts.
    /// This method is called during view model construction.
    /// </summary>
    /// <returns>A task that represents the asynchronous initialization operation.</returns>
    private async Task InitializeAsync()
    {
        _logger.LogInformation("Starting MainViewModel initialization...");

        // Always check and connect BLE (asynchronous, non-blocking)
        bool bluetoothEnabled = await _bleService.CheckBluetoothStatusAsync();
        if (!bluetoothEnabled)
        {
            _logger.LogWarning("Bluetooth is not enabled or available");
            // await ShowBluetoothDisabledPopupAsync();

            // Start auto-connect attempts even when Bluetooth is initially disabled
            _logger.LogInformation("Starting auto-connect timer to retry when Bluetooth is enabled");
            _ = _bleService.ConnectAsync();
        }
        else
        {
            _logger.LogInformation("Starting Bluetooth connection");
            _ = _bleService.ConnectAsync();
        }

        // load database
        _mes.MPHRoot.RootPath = AppDirectories.GetAppDataDirectory();
        await _mes.LoadLocalDb();
        _logger.LogInformation("MPEditor database loaded");

        MPHAppSettings settings;
        try
        {
            settings = await _settingsService.LoadSettingsAsync();
            CultureService.CurrentLanguage = settings.Language;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load settings, falling back to defaults");
            settings = new MPHAppSettings();
        }

        MainThread.BeginInvokeOnMainThread(() =>
        {
            _isRestoringSelection = true;
            try
            {
                Collections = new ObservableCollection<MPHCollection>(_mes.MPHRoot.Collections);

                SelectedCollection = Collections.FirstOrDefault(c => c.DirName == settings.LastSelectedCollectionDirName)
                    ?? Collections.FirstOrDefault();

                SelectedSequence = Sequences.FirstOrDefault(s => s.DirName == settings.LastSelectedSequenceDirName);
            }
            finally
            {
                _isRestoringSelection = false;
            }
        });

    }

    [RelayCommand]

    private async Task ToggleBle()
    {
        _logger.LogInformation("Toggle BLE");
        if (_connectCommand)
        {
            await _bleService.ConnectAsync();
            _connectCommand = false;
        }
        else
        {
            await _bleService.ForceDisconnectAsync();
            _connectCommand = true;
        }
    }

    /// <summary>
    /// Queries the device's current Wi-Fi status over BLE. Used right after BLE connects, so
    /// the UI reflects a Wi-Fi connection that may have already been established in the
    /// background (e.g. auto-reconnect at boot), instead of waiting for a notification that
    /// may never come. See <c>doc/communication_protocol.md</c> (Scenario B).
    /// </summary>
    private async Task RefreshWifiStatusAsync()
    {
        try
        {
            var status = await _bleService.GetWifiStatusAsync();
            MainThread.BeginInvokeOnMainThread(() =>
            {
                _lastWifiStatus = status;
                CurrentWifiState = status.State;
                WifiStatusMessage = BuildWifiStatusMessage(status);
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to query initial Wi-Fi status");
        }
    }

    /// <summary>
    /// Builds a human-readable Wi-Fi status message, combining the device-reported Wi-Fi
    /// state with whether the app is actually routing commands over Wi-Fi right now.
    /// </summary>
    /// <param name="status">The last known device-reported Wi-Fi status.</param>
    private string BuildWifiStatusMessage(WifiStatus status)
    {
        return status.State switch
        {
            WifiState.Connected when IsWifiTransportActive => $"Wi-Fi: {status.Ip}:{status.Port}",
            WifiState.Connected => $"Wi-Fi: device connected ({status.Ip}), but unreachable from this phone - using BLE",
            WifiState.Connecting => "Wi-Fi: connecting...",
            WifiState.Failed => "Wi-Fi: connection failed",
            _ => "Wi-Fi: disconnected",
        };
    }

    /// <summary>
    /// Prompts the user for Wi-Fi credentials and provisions the device (when not connected),
    /// or disconnects Wi-Fi (when connected/failed), matching Scenarios A, E and F in
    /// <c>doc/communication_protocol.md</c>.
    /// </summary>
    [RelayCommand]
    private async Task ToggleWifi()
    {
        if (!IsConnected)
        {
            await Shell.Current.DisplayAlertAsync("Wi-Fi", "Connect to the device over BLE first.", "OK");
            return;
        }

        if (CurrentWifiState is WifiState.Connected or WifiState.Connecting)
        {
            bool confirmed = await Shell.Current.DisplayAlertAsync(
                "Disconnect Wi-Fi", "Disconnect the device from Wi-Fi and use BLE only?", "Disconnect", "Cancel");
            if (!confirmed)
                return;

            try
            {
                await _bleService.DisconnectWifiAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to disconnect Wi-Fi");
                await Shell.Current.DisplayAlertAsync("Error", "Failed to disconnect Wi-Fi.", "OK");
            }
            return;
        }

        // Disconnected or Failed: the device may still have valid stored credentials (a
        // previous WIFI_DISCONNECT does not erase them) - offer to just reconnect with those
        // (WIFI_CONNECT) before falling back to (re-)provisioning a new network.
        const string reconnectOption = "Reconnect (saved network)";
        const string newNetworkOption = "Enter new network...";
        string choice = await Shell.Current.CurrentPage.DisplayActionSheetAsync(
            "Wi-Fi", "Cancel", null, reconnectOption, newNetworkOption);

        if (choice == reconnectOption)
        {
            try
            {
                await _bleService.ConnectWifiAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to reconnect Wi-Fi");
                await Shell.Current.DisplayAlertAsync("Error", "Failed to reconnect Wi-Fi.", "OK");
            }
            return;
        }

        if (choice != newNetworkOption)
            return;

        string? ssid = await Shell.Current.CurrentPage.DisplayPromptAsync(
            "Wi-Fi Setup", "Enter the Wi-Fi network name (SSID):", "Next", "Cancel");
        if (string.IsNullOrWhiteSpace(ssid))
            return;

        string? password = await Shell.Current.CurrentPage.DisplayPromptAsync(
            "Wi-Fi Setup", $"Enter the password for '{ssid}':", "Connect", "Cancel");
        if (password is null)
            return;

        try
        {
            await _bleService.SetWifiCredentialsAsync(ssid.Trim(), password);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send Wi-Fi credentials");
            await Shell.Current.DisplayAlertAsync("Error", "Failed to send Wi-Fi credentials to the device.", "OK");
        }
    }

    [RelayCommand]

    private async Task AddCollection()
    {
        try
        {
            // Ask user for collection name
            string? collectionName = await Shell.Current.CurrentPage.DisplayPromptAsync(
                "Add New Collection",
                "Enter the name for the new collection:",
                "OK",
                "Cancel",
                "Collection Name",
                maxLength: 50);

            if (string.IsNullOrWhiteSpace(collectionName))
            {
                _logger.LogInformation("Add collection cancelled - no name provided");
                return;
            }

            collectionName = collectionName.Trim();
            string safeName = StringNormalizer.ToSafeFolderName(collectionName);
            _logger.LogInformation("Adding new collection: '{OriginalName}' -> '{SafeName}'", collectionName, safeName);

            string collectionsDir = Path.Combine(_mes.MPHRoot.RootPath, "collections");
            string newCollectionPath = Path.Combine(collectionsDir, safeName);

            // Check if a collection or directory with this safe name already exists
            if (Collections.Any(c => string.Equals(c.DirName, safeName, StringComparison.OrdinalIgnoreCase)))
            {
                await Shell.Current.DisplayAlertAsync(
                    "Collection Exists",
                    $"A collection with the name '{safeName}' already exists.",
                    "OK");
                return;
            }

            if (Directory.Exists(newCollectionPath))
            {
                await Shell.Current.DisplayAlertAsync(
                    "Directory Exists",
                    $"A directory with the name '{safeName}' already exists.",
                    "OK");
                return;
            }

            // Create the collection directory
            Directory.CreateDirectory(newCollectionPath);
            _logger.LogInformation("Created collection directory: {Path}", newCollectionPath);

            var newCollection = new MPHCollection
            {
                DirName = safeName,
                DirPath = newCollectionPath,
                SequenceItems = []
            };

            // Add to the root collection
            _mes.MPHRoot.Collections.Add(newCollection);

            // Add to the UI collection in sorted order
            int insertIndex = Collections.Count;
            for (int i = 0; i < Collections.Count; i++)
            {
                if (string.Compare(safeName, Collections[i].DirName, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    insertIndex = i;
                    break;
                }
            }
            Collections.Insert(insertIndex, newCollection);

            _logger.LogInformation("Successfully added collection '{Name}' at index {Index}", safeName, insertIndex);
            SelectedCollection = newCollection;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding new collection");
            await Shell.Current.DisplayAlertAsync(
                "Error",
                "An error occurred while creating the collection. Please try again.",
                "OK");
        }
    }

    [RelayCommand]

    private async Task DeleteCollection()
    {
        try
        {
            if (SelectedCollection is null)
            {
                await Shell.Current.DisplayAlertAsync(
                    "No Collection Selected",
                    "Please select a collection to delete.",
                    "OK");
                return;
            }

            string displayName = SelectedCollection.DirName;

            // Confirm deletion
            bool confirmed = await Shell.Current.DisplayAlertAsync(
                "Delete Collection",
                $"Are you sure you want to delete the collection '{displayName}'?\n\n" +
                "This action cannot be undone and will permanently delete the collection directory and all its sequences.",
                "Delete",
                "Cancel");

            if (!confirmed)
            {
                _logger.LogInformation("Collection deletion cancelled by user");
                return;
            }

            var collectionToDelete = SelectedCollection;
            _logger.LogInformation("Deleting collection: {Name} at path: {Path}", displayName, collectionToDelete.DirPath);

            // Remove from the UI collection
            Collections.Remove(collectionToDelete);

            // Remove from the root collection
            _mes.MPHRoot.Collections.Remove(collectionToDelete);

            // Delete the directory and all contents
            if (Directory.Exists(collectionToDelete.DirPath))
            {
                Directory.Delete(collectionToDelete.DirPath, recursive: true);
                _logger.LogInformation("Deleted collection directory: {Path}", collectionToDelete.DirPath);
            }

            // Select the first remaining collection, or null
            SelectedCollection = Collections.Count > 0 ? Collections.First() : null;

            _logger.LogInformation("Successfully deleted collection '{Name}'", displayName);

            await Shell.Current.DisplayAlertAsync(
                "Collection Deleted",
                $"Collection '{displayName}' has been successfully deleted.",
                "OK");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting collection");
            await Shell.Current.DisplayAlertAsync(
                "Error",
                "An error occurred while deleting the collection. Please try again.",
                "OK");
        }
    }

    [RelayCommand]

    private async Task AddSequence()
    {
        try
        {
            if (SelectedCollection is null)
            {
                await Shell.Current.DisplayAlertAsync(
                    "No Collection Selected",
                    "Please select a collection to add the sequence to.",
                    "OK");
                return;
            }

            // Ask user for the new sequence name
            string? sequenceName = await Shell.Current.CurrentPage.DisplayPromptAsync(
                "Add New Sequence",
                "Enter the name for the new sequence:",
                "OK",
                "Cancel",
                "Sequence Name",
                maxLength: 50);

            if (string.IsNullOrWhiteSpace(sequenceName))
            {
                _logger.LogInformation("Add sequence cancelled - no name provided");
                return;
            }

            sequenceName = sequenceName.Trim();
            _logger.LogInformation("Creating new sequence '{Name}' in collection '{Collection}'", sequenceName, SelectedCollection.DirName);

            // Determine a unique safe folder name inside the collection
            string safeName = StringNormalizer.ToSafeFolderName(sequenceName);
            string collectionDir = SelectedCollection.DirPath;
            string sequenceDirPath = Path.Combine(collectionDir, safeName);
            int suffix = 1;
            while (Directory.Exists(sequenceDirPath))
            {
                safeName = $"{StringNormalizer.ToSafeFolderName(sequenceName)}_{suffix}";
                sequenceDirPath = Path.Combine(collectionDir, safeName);
                suffix++;
            }

            Directory.CreateDirectory(sequenceDirPath);
            _logger.LogInformation("Created sequence directory: {Path}", sequenceDirPath);

            // Create the default sequence content
            var newSequence = new Sequence
            {
                Name = sequenceName,
                Author = string.Empty,
                CreatedAt = DateTime.Now,
                Version = "1.0",
                Steps =
                [
                    new Step
                    {
                        DurationSeconds = 1.0,
                        Oscillators =
                        [
                            new Oscillator(),
                            new Oscillator(),
                            new Oscillator(),
                            new Oscillator(),
                            new Oscillator()
                        ]
                    }
                ]
            };

            // Create the metadata
            var metadata = new SequenceMetadata
            {
                Parent = SelectedCollection.DirName,
                Name = sequenceName,
                SummaryItems = new Dictionary<string, string> { { "en", string.Empty }, { "fr", string.Empty } },
                DetailItems = new Dictionary<string, string> { { "en", string.Empty }, { "fr", string.Empty } },
                DurationSeconds = newSequence.DurationSeconds,
                // Category = 0,
                // Level = 0,
                Version = SequenceMetadata.MetadataVersion,
                // IsProtected = false,
                // LastUpdated = DateTime.Now
            };

            // Create the MPHSequence wrapper
            var mphSequence = new MPHSequence
            {
                DirName = safeName,
                DirPath = sequenceDirPath,
                FileName = Path.Combine(sequenceDirPath, "metadata.json"),
                Metadata = metadata,
                Sequence = newSequence,
                IsModified = false,
                HasAudio = false
            };

            // Save the sequence files
            await _mes.SaveMPHSequencesAsync(sequenceDirPath, mphSequence);
            _logger.LogInformation("Saved sequence files for '{Name}'", newSequence.Name);

            // Add to the selected collection and refresh the UI
            SelectedCollection.SequenceItems.Add(mphSequence);
            Sequences = new ObservableCollection<MPHSequence>(SelectedCollection.SequenceItems);
            SelectedSequence = mphSequence;

            _logger.LogInformation("Successfully created sequence '{Name}'", sequenceName);

            // Navigate to the editor with the new sequence
            await Shell.Current.GoToAsync(nameof(Pages.EditPage), new Dictionary<string, object>
            {
                ["MPHSequence"] = mphSequence,
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding new sequence");
            await Shell.Current.DisplayAlertAsync(
                "Error",
                "An error occurred while creating the sequence. Please try again.",
                "OK");
        }
    }

    [RelayCommand]

    private async Task DeleteSequence()
    {
        try
        {
            if (SelectedCollection is null)
            {
                await Shell.Current.DisplayAlertAsync(
                    "No Collection Selected",
                    "Please select a collection to delete the sequence from.",
                    "OK");
                return;
            }

            if (SelectedSequence is null)
            {
                await Shell.Current.DisplayAlertAsync(
                    "No Sequence Selected",
                    "Please select a sequence to delete.",
                    "OK");
                return;
            }

            string displayName = SelectedSequence.DisplayName;

            // Confirm deletion
            bool confirmed = await Shell.Current.DisplayAlertAsync(
                "Delete Sequence",
                $"Are you sure you want to delete the sequence '{displayName}'?\n\n" +
                "This action cannot be undone and will permanently delete the sequence directory and all associated files.",
                "Delete",
                "Cancel");

            if (!confirmed)
            {
                _logger.LogInformation("Sequence deletion cancelled by user");
                return;
            }

            _logger.LogInformation("Deleting sequence '{Name}' at path: {Path}", displayName, SelectedSequence.DirPath);

            // Remove from the collection and UI list
            var sequenceToDelete = SelectedSequence;
            SelectedCollection.SequenceItems.Remove(sequenceToDelete);
            SelectedSequence = null;
            Sequences = new ObservableCollection<MPHSequence>(SelectedCollection.SequenceItems);

            // Delete the directory and all contents
            if (Directory.Exists(sequenceToDelete.DirPath))
            {
                Directory.Delete(sequenceToDelete.DirPath, recursive: true);
                _logger.LogInformation("Deleted sequence directory: {Path}", sequenceToDelete.DirPath);
            }

            _logger.LogInformation("Successfully deleted sequence '{Name}'", displayName);

            await Shell.Current.DisplayAlertAsync(
                "Sequence Deleted",
                $"Sequence '{displayName}' has been successfully deleted.",
                "OK");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting sequence");
            await Shell.Current.DisplayAlertAsync(
                "Error",
                "An error occurred while deleting the sequence. Please try again.",
                "OK");
        }
    }

    [RelayCommand]
    private void Playlist(MPHSequence sequence)
    {
        // TODO: implement adding the sequence to a playlist.
    }

    [RelayCommand]
    private async Task GoToEdit(MPHSequence sequence)
    {
        await Shell.Current.GoToAsync(nameof(Pages.EditPage), new Dictionary<string, object>
        {
            ["MPHSequence"] = sequence,
        });
    }

    [RelayCommand]
    private async Task GoToPlay(MPHSequence sequence)
    {
        await Shell.Current.GoToAsync(nameof(Pages.PlayerPage), new Dictionary<string, object>
        {
            ["MPHSequence"] = sequence,
        });
    }

    [RelayCommand]
    private async Task CheckFirmwareUpdateAsync()
    {
        _logger.LogInformation("Checking for available firmware updates");

        try
        {
            var packages = await _firmwareUpdateService.ScanAvailableFirmwareAsync();
            _latestFirmwarePackage = packages
                .Where(p => p.ParsedVersion is not null)
                .OrderByDescending(p => p.ParsedVersion)
                .FirstOrDefault();

            MainThread.BeginInvokeOnMainThread(() =>
            {
                AvailableFirmwareVersion = _latestFirmwarePackage?.ParsedVersion;
            });

            var deviceVersion = await _firmwareUpdateService.GetDeviceVersionAsync();
            MainThread.BeginInvokeOnMainThread(() =>
            {
                DeviceFirmwareVersion = deviceVersion;
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to check firmware updates");
        }
    }

    [RelayCommand]
    private async Task UpdateFirmwareAsync()
    {
        if (_latestFirmwarePackage is null || !FirmwareUpdateAvailable)
        {
            _logger.LogWarning("No firmware update is available");
            return;
        }

        if (!IsWifiTransportActive)
        {
            await Shell.Current.DisplayAlertAsync("Firmware Update", "OTA requires an active Wi-Fi transport.", "OK");
            return;
        }

        _logger.LogInformation("Starting OTA firmware update to version {Version}", _latestFirmwarePackage.Version);

        MainThread.BeginInvokeOnMainThread(() =>
        {
            IsUpdatingFirmware = true;
            FirmwareUpdateProgress = 0.0;
        });

        var progress = new Progress<double>(p => MainThread.BeginInvokeOnMainThread(() => FirmwareUpdateProgress = p));

        try
        {
            await _firmwareUpdateService.UpdateDeviceAsync(_latestFirmwarePackage, progress);
            await Shell.Current.DisplayAlertAsync("Firmware Update", "Update completed successfully.", "OK");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Firmware update failed");
            await Shell.Current.DisplayAlertAsync("Firmware Update", $"Update failed: {ex.Message}", "OK");
        }
        finally
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                IsUpdatingFirmware = false;
            });
            _ = CheckFirmwareUpdateAsync();
        }
    }
}
