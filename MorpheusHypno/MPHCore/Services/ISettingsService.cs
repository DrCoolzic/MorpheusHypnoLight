using MPHCore.Models;

namespace MPHCore.Services;

/// <summary>
/// Interface for managing application settings persisted between sessions.
/// Implementations handle persistence, serialization, and retrieval of settings
/// in a platform-appropriate manner.
/// </summary>
public interface ISettingsService
{
    /// <summary>
    /// Gets the path to the settings file.
    /// This is useful for debugging and for allowing users to backup their settings.
    /// </summary>
    /// <returns>The absolute path to the settings file on the current platform.</returns>
    string GetSettingsFilePath();

    /// <summary>
    /// Loads the application settings from the settings file.
    /// If the file doesn't exist or is corrupted, returns default settings.
    /// </summary>
    /// <returns>
    /// A task that represents the asynchronous operation.
    /// The task result contains the loaded <see cref="MPHAppSettings"/> object or default settings if none exist.
    /// </returns>
    Task<MPHAppSettings> LoadSettingsAsync();

    /// <summary>
    /// Saves the application settings to the settings file.
    /// Creates the settings directory if it doesn't exist.
    /// </summary>
    /// <param name="settings">The settings object to save.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    /// <exception cref="System.IO.IOException">Thrown when the settings file cannot be written.</exception>
    Task SaveSettingsAsync(MPHAppSettings settings);

    /// <summary>
    /// Clears all settings by deleting the settings file.
    /// This effectively resets the application to its default state.
    /// </summary>
    /// <returns>A task that represents the asynchronous operation.</returns>
    /// <exception cref="System.IO.IOException">Thrown when the settings file cannot be deleted.</exception>
    Task ClearSettingsAsync();

    /// <summary>
    /// Gets a custom setting value by key.
    /// </summary>
    /// <typeparam name="T">The type of the setting value.</typeparam>
    /// <param name="key">The setting key.</param>
    /// <returns>The setting value, or default if not found.</returns>
    Task<T?> GetSettingAsync<T>(string key);

    /// <summary>
    /// Saves a custom setting value by key.
    /// </summary>
    /// <typeparam name="T">The type of the setting value.</typeparam>
    /// <param name="key">The setting key.</param>
    /// <param name="value">The setting value.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    Task SaveSettingAsync<T>(string key, T value);
}
