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
    /// Default global brightness (0.0 - 1.0) applied when the player starts,
    /// used to pre-fill the brightness slider on startup.
    /// </summary>
    public float DefaultBrightness { get; set; } = 0.7f;

    /// <summary>
    /// Free-form application settings stored as key/value pairs.
    /// Allows storing additional preferences or session state without
    /// changing the schema of <see cref="MPHAppSettings"/>.
    /// </summary>
    public Dictionary<string, JsonElement>? CustomSettings { get; set; }
}
