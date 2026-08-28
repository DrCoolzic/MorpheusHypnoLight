namespace MPHCore.Localization;

/// <summary>
/// Provides the current display language for the application.
/// This is a static accessor intended for use in model classes that cannot easily
/// be injected with the <see cref="Services.ISettingsService"/>.
/// </summary>
public static class CultureService
{
    /// <summary>
    /// Current two-letter language code (e.g. "en" or "fr").
    /// Defaults to English.
    /// </summary>
    public static string CurrentLanguage { get; set; } = "en";
}
