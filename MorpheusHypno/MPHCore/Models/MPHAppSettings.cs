// Ignore Spelling: App

using System.Text.Json;

namespace MPHCore.Models;

/// <summary>
/// Root container for all application settings persisted between sessions.
/// Settings are stored as a single JSON file by an <c>ISettingsService</c> implementation.
/// </summary>
public class MPHAppSettings
{
    /// <summary>
    /// Directory name of the last collection selected in the main page tree.
    /// Used to restore the user's selection on the next application start.
    /// </summary>
    public string? LastSelectedCollectionDirName { get; set; }

    /// <summary>
    /// Directory name of the last sequence selected in the main page tree.
    /// Used to restore the user's selection on the next application start.
    /// </summary>
    public string? LastSelectedSequenceDirName { get; set; }

    /// <summary>
    /// Global brightness (0-100) shared across the Edit, Player, and Realtime Editor pages.
    /// Read when a page appears and updated whenever the user changes the brightness slider,
    /// so the value persists between sessions and stays in sync across pages.
    /// </summary>
    public int GlobalBrightness { get; set; } = 70;

    /// <summary>
    /// Display language code used by the application.
    /// Supported values are "en" and "fr". Defaults to "en".
    /// </summary>
    public string Language { get; set; } = "en";

    /// <summary>
    /// Free-form application settings stored as key/value pairs.
    /// Allows storing additional preferences or session state without
    /// changing the schema of <see cref="MPHAppSettings"/>.
    /// </summary>
    public Dictionary<string, JsonElement>? CustomSettings { get; set; }
}
