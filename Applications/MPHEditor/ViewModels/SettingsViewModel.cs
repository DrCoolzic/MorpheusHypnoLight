using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.ApplicationModel;
using MPHCore.Localization;
using MPHCore.Services;
using MPHEditor.Services;

namespace MPHEditor.ViewModels;

/// <summary>
/// View model for the settings page.
/// Displays the application version and, when connected, the firmware version of the device.
/// </summary>
public partial class SettingsViewModel : ObservableObject
{
    private readonly IFirmwareUpdateService _firmwareUpdateService;
    private readonly ISettingsService _settingsService;
    private readonly ILogger<SettingsViewModel> _logger;

    [ObservableProperty]
    public partial string AppVersion { get; set; } = "Unknown";

    [ObservableProperty]
    public partial string DeviceFirmwareVersion { get; set; } = "Unknown";

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool IsFrench { get; set; }

    [ObservableProperty]
    public partial string SelectedLanguage { get; set; } = "en";

    public SettingsViewModel(
        IFirmwareUpdateService firmwareUpdateService,
        ISettingsService settingsService,
        ILogger<SettingsViewModel> logger)
    {
        _firmwareUpdateService = firmwareUpdateService;
        _settingsService = settingsService;
        _logger = logger;

        AppVersion = GetAppVersion();
    }

    /// <summary>
    /// Loads the persisted language from the settings file.
    /// This should be called when the settings page appears.
    /// </summary>
    public async Task LoadLanguageAsync()
    {
        try
        {
            var settings = await _settingsService.LoadSettingsAsync();
            SelectedLanguage = settings.Language;
            CultureService.CurrentLanguage = SelectedLanguage;
            IsFrench = SelectedLanguage == "fr";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load language setting");
        }
    }

    /// <summary>
    /// Persists the selected language when the switch is toggled.
    /// </summary>
    /// <param name="isFrench">The new switch value: true for French, false for English.</param>
    private async Task SaveLanguageAsync(bool isFrench)
    {
        var newLanguage = isFrench ? "fr" : "en";
        if (SelectedLanguage == newLanguage)
        {
            return;
        }

        SelectedLanguage = newLanguage;

        try
        {
            var settings = await _settingsService.LoadSettingsAsync();
            settings.Language = newLanguage;
            CultureService.CurrentLanguage = newLanguage;
            await _settingsService.SaveSettingsAsync(settings);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save language setting");
        }
    }

    partial void OnIsFrenchChanged(bool value)
    {
        _ = SaveLanguageAsync(value);
    }

    /// <summary>
    /// Loads the device firmware version asynchronously.
    /// This should be called when the settings page appears.
    /// </summary>
    public async Task LoadFirmwareVersionAsync()
    {
        IsLoading = true;
        try
        {
            var version = await _firmwareUpdateService.GetDeviceVersionAsync();
            DeviceFirmwareVersion = version?.ToString() ?? "Not available";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read device firmware version");
            DeviceFirmwareVersion = "Not available";
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>
    /// Gets the current application version, falling back to the assembly version
    /// if the MAUI <see cref="AppInfo"/> API is unavailable (e.g. unpackaged Windows).
    /// </summary>
    /// <returns>The application version string, or "Unknown" if it cannot be resolved.</returns>
    private static string GetAppVersion()
    {
        try
        {
            return AppInfo.Current.VersionString;
        }
        catch
        {
            // AppInfo may not be available in unpackaged mode.
        }

        try
        {
            var assembly = Assembly.GetExecutingAssembly();
            var version = assembly.GetName().Version;
            return version?.ToString() ?? "Unknown";
        }
        catch
        {
            return "Unknown";
        }
    }
}
