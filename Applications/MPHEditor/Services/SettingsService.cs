using Microsoft.Extensions.Logging;
using MPHCore.Services;
using MPHEditor.Utilities;

namespace MPHEditor.Services;

/// <summary>
/// MAUI implementation of the settings service for MPHEditor.
/// Extends <see cref="BaseSettingsService"/> to provide the platform-specific settings file
/// path, stored alongside the application log file.
/// </summary>
public class SettingsService : BaseSettingsService
{
    /// <summary>
    /// Initializes a new instance of the <see cref="SettingsService"/> class.
    /// </summary>
    /// <param name="logger">The logger instance for logging operations.</param>
    public SettingsService(ILogger<SettingsService> logger)
        : base(logger, Path.Combine(AppDirectories.GetUserSettingsDirectory(), "settings.json"))
    {
        logger.LogInformation("Settings will be stored at: {Path}", GetSettingsFilePath());
    }
}
