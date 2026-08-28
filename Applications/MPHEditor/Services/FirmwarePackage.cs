// Ignore Spelling: Sha

using System;

namespace MPHEditor.Services;

/// <summary>
/// Describes a local firmware update package located in the application's
/// <c>Firmware</c> directory.
/// </summary>
/// <param name="FileName">Name of the firmware binary file (e.g. <c>firmware_1.2.3.bin</c>).</param>
/// <param name="Version">Firmware version string, in <c>major.minor[.build[.revision]]</c> form.</param>
/// <param name="FilePath">Full path to the binary on disk; not serialized from the manifest.</param>
/// <param name="Size">Size of the binary file, in bytes; not serialized from the manifest.</param>
/// <param name="Sha256">SHA-256 hash of the binary for integrity verification.</param>
/// <param name="TargetHardware">Optional hardware revision this image is intended for.</param>
public sealed record FirmwarePackage(string FileName, string Version, string FilePath, long Size, string Sha256, string? TargetHardware)
{
    /// <summary>
    /// Parses <see cref="Version"/> into a <see cref="Version"/> instance when possible.
    /// </summary>
    /// <returns>The parsed version, or <see langword="null"/> if the string is invalid.</returns>
    public Version? ParsedVersion => System.Version.TryParse(Version, out var v) ? v : null;
}
