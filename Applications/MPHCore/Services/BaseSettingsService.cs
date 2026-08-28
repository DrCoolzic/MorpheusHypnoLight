using System.Text.Json;
using Microsoft.Extensions.Logging;
using MPHCore.Models;

namespace MPHCore.Services;

/// <summary>
/// Base implementation of the settings service that can be used across different platforms.
/// This abstract class provides common functionality for loading, saving, and managing application
/// settings. Platform-specific implementations should inherit from this class and provide the
/// appropriate settings file path for the target platform.
/// </summary>
public abstract class BaseSettingsService : ISettingsService
{
    private readonly ILogger _logger;
    private readonly string _settingsFilePath;
    private MPHAppSettings? _cachedSettings;
    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private Dictionary<string, object> _keyValueSettings = [];
    private bool _keyValueSettingsLoaded;
    private readonly SemaphoreSlim _kvLock = new(1, 1);

    /// <summary>
    /// Initializes a new instance of the <see cref="BaseSettingsService"/> class.
    /// </summary>
    /// <param name="logger">The logger instance for logging operations.</param>
    /// <param name="settingsFilePath">
    /// The absolute path to the settings file.
    /// This should be a platform-appropriate location that persists between application sessions.
    /// </param>
    protected BaseSettingsService(ILogger logger, string settingsFilePath)
    {
        _logger = logger;
        _settingsFilePath = settingsFilePath;

        _logger.LogInformation("Settings file path: {FilePath}", _settingsFilePath);
    }

    /// <inheritdoc />
    public string GetSettingsFilePath()
    {
        return _settingsFilePath;
    }

    /// <inheritdoc />
    public async Task<MPHAppSettings> LoadSettingsAsync()
    {
        // Use a lock to prevent multiple simultaneous loads
        await _loadLock.WaitAsync();
        try
        {
            // Return cached settings if available
            if (_cachedSettings != null)
            {
                return _cachedSettings;
            }

            if (File.Exists(_settingsFilePath))
            {
                try
                {
                    var json = await File.ReadAllTextAsync(_settingsFilePath);
                    _cachedSettings = JsonSerializer.Deserialize<MPHAppSettings>(json) ?? new MPHAppSettings();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error loading settings: {Message}", ex.Message);
                    _cachedSettings = new MPHAppSettings();
                }
            }
            else
            {
                _logger.LogInformation("No settings file found, creating default settings");
                _cachedSettings = new MPHAppSettings();
            }

            return _cachedSettings;
        }
        finally
        {
            _loadLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task SaveSettingsAsync(MPHAppSettings settings)
    {
        await _loadLock.WaitAsync();
        try
        {
            var dir = Path.GetDirectoryName(_settingsFilePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(_settingsFilePath, json);

            _cachedSettings = settings;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving settings: {Message}", ex.Message);
            throw;
        }
        finally
        {
            _loadLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task ClearSettingsAsync()
    {
        try
        {
            if (File.Exists(_settingsFilePath))
            {
                await Task.Run(() => File.Delete(_settingsFilePath));
                _logger.LogInformation("Settings file deleted");
            }

            _cachedSettings = null;
            _keyValueSettings = [];
            _keyValueSettingsLoaded = false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error clearing settings");
            throw;
        }
    }

    /// <summary>
    /// Loads the key-value settings from the <see cref="MPHAppSettings.CustomSettings"/> dictionary.
    /// </summary>
    /// <returns>A dictionary containing the key-value settings.</returns>
    private async Task<Dictionary<string, object>> LoadKeyValueSettingsAsync()
    {
        await _kvLock.WaitAsync();
        try
        {
            if (_keyValueSettingsLoaded)
            {
                return _keyValueSettings;
            }

            var appSettings = await LoadSettingsAsync();
            appSettings.CustomSettings ??= [];

            _keyValueSettings = [];
            foreach (var kvp in appSettings.CustomSettings)
            {
                object? value = kvp.Value.ValueKind switch
                {
                    JsonValueKind.String => kvp.Value.GetString() ?? string.Empty,
                    JsonValueKind.Number => kvp.Value.TryGetInt32(out var intValue) ? intValue : kvp.Value.GetDouble(),
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.Null => null,
                    _ => kvp.Value.ToString()
                };

                if (value != null)
                {
                    _keyValueSettings[kvp.Key] = value;
                }
            }

            _keyValueSettingsLoaded = true;
            return _keyValueSettings;
        }
        finally
        {
            _kvLock.Release();
        }
    }

    /// <summary>
    /// Saves the key-value settings back into the <see cref="MPHAppSettings.CustomSettings"/> dictionary.
    /// </summary>
    private async Task SaveKeyValueSettingsAsync()
    {
        await _kvLock.WaitAsync();
        try
        {
            var appSettings = await LoadSettingsAsync();

            var jsonDict = new Dictionary<string, JsonElement>();
            foreach (var kvp in _keyValueSettings)
            {
                if (kvp.Value == null) continue;

                var json = JsonSerializer.Serialize(kvp.Value);
                var element = JsonSerializer.Deserialize<JsonElement>(json);
                if (element.ValueKind != JsonValueKind.Undefined)
                {
                    jsonDict[kvp.Key] = element;
                }
            }

            appSettings.CustomSettings = jsonDict;
            await SaveSettingsAsync(appSettings);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save settings");
        }
        finally
        {
            _kvLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<T?> GetSettingAsync<T>(string key)
    {
        try
        {
            var settings = await LoadKeyValueSettingsAsync();
            if (!settings.TryGetValue(key, out var value))
            {
                return default;
            }

            if (value is JsonElement jsonElement)
            {
                return JsonSerializer.Deserialize<T>(jsonElement.GetRawText());
            }

            if (value is T typedValue)
            {
                return typedValue;
            }

            var json = JsonSerializer.Serialize(value);
            return JsonSerializer.Deserialize<T>(json);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get setting {Key}", key);
            return default;
        }
    }

    /// <inheritdoc />
    public async Task SaveSettingAsync<T>(string key, T value)
    {
        // Note: LoadKeyValueSettingsAsync and SaveKeyValueSettingsAsync each acquire
        // _kvLock internally. Do not wrap this call in an additional _kvLock.WaitAsync(),
        // since SemaphoreSlim is not reentrant and that would deadlock.
        var settings = await LoadKeyValueSettingsAsync();
        settings[key] = value!;
        await SaveKeyValueSettingsAsync();
    }
}
