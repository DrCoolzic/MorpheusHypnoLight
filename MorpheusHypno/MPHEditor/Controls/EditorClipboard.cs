using MPHCore.Models;

namespace MPHEditor.Controls;

/**
 * @brief In-memory clipboard shared by all ModulatorEditor/OscillatorEditor instances.
 *
 * Holds one copied oscillator and one copied modulator per role (Freq, Bright, Duty).
 * The different roles are independent, so copying a frequency modulator does not
 * clear a previously copied brightness modulator. Raises Changed whenever any
 * clipboard content changes, allowing open editors to refresh their state.
 */
public static class EditorClipboard
{
    private static readonly Dictionary<string, Modulator> _copiedModulators = new();
    private static readonly Dictionary<string, Modulator> _copiedModulatorSources = new();

    /// <summary>
    /// Frozen snapshot of the copied oscillator, ready to be pasted.
    /// </summary>
    public static Oscillator? CopiedOscillator { get; private set; }

    /// <summary>
    /// Reference to the original oscillator instance that was copied, used only to
    /// highlight the source editor. Not used for pasting (use <see cref="CopiedOscillator"/>).
    /// </summary>
    public static Oscillator? CopiedOscillatorSource { get; private set; }

    /// <summary>
    /// Raised whenever the modulator or oscillator clipboard content changes.
    /// </summary>
    public static event EventHandler? Changed;

    /// <summary>
    /// Returns the copied modulator for the given role, or null if none.
    /// </summary>
    /// <param name="role">Role of the modulator (e.g. "Freq", "Bright", "Duty").</param>
    public static Modulator? GetCopiedModulator(string role)
    {
        return _copiedModulators.TryGetValue(role, out var modulator) ? modulator : null;
    }

    /// <summary>
    /// Returns the original modulator source for the given role, used to highlight
    /// the editor it was copied from.
    /// </summary>
    /// <param name="role">Role of the modulator (e.g. "Freq", "Bright", "Duty").</param>
    public static Modulator? GetCopiedModulatorSource(string role)
    {
        return _copiedModulatorSources.TryGetValue(role, out var modulator) ? modulator : null;
    }

    /// <summary>
    /// Copies a modulator's values into the clipboard, tagged with its role.
    /// Does not affect modulators copied under a different role.
    /// </summary>
    /// <param name="modulator">The modulator to copy.</param>
    /// <param name="role">The role of the modulator (must match on paste).</param>
    public static void CopyModulator(Modulator modulator, string role)
    {
        ArgumentNullException.ThrowIfNull(modulator);
        ArgumentException.ThrowIfNullOrEmpty(role);

        _copiedModulators[role] = modulator.Clone();
        _copiedModulatorSources[role] = modulator;
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>
    /// Clears the copied modulator for a specific role.
    /// Called by the source editor when its modulator is modified.
    /// </summary>
    /// <param name="role">Role of the modulator to clear.</param>
    public static void ClearModulator(string role)
    {
        _copiedModulators.Remove(role);
        _copiedModulatorSources.Remove(role);
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>
    /// Copies an oscillator's values (waveform, phase, and all modulators) into the clipboard.
    /// </summary>
    /// <param name="oscillator">The oscillator to copy.</param>
    public static void CopyOscillator(Oscillator oscillator)
    {
        ArgumentNullException.ThrowIfNull(oscillator);

        CopiedOscillator = oscillator.Clone();
        CopiedOscillatorSource = oscillator;
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>
    /// Clears the oscillator clipboard and removes the source highlight.
    /// Called by the source editor when its oscillator is modified.
    /// </summary>
    public static void ClearOscillator()
    {
        CopiedOscillator = null;
        CopiedOscillatorSource = null;
        Changed?.Invoke(null, EventArgs.Empty);
    }
}
