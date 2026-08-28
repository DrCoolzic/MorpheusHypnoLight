using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MPHEditor.Services;

/// <summary>
/// Service responsible for scanning local firmware packages and updating the
/// Morpheus HypnoLight device over the Wi-Fi TCP command transport.
/// </summary>
public interface IFirmwareUpdateService
{
    /// <summary>
    /// Scans the application's <c>Firmware</c> directory and returns the available
    /// firmware packages described by the manifest.
    /// </summary>
    Task<IReadOnlyList<FirmwarePackage>> ScanAvailableFirmwareAsync();

    /// <summary>
    /// Queries the connected device for its current firmware version.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The device firmware version, or <see langword="null"/> if it cannot be read.</returns>
    Task<Version?> GetDeviceVersionAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Performs an OTA firmware update using the selected package.
    /// </summary>
    /// <param name="package">The firmware package to send.</param>
    /// <param name="progress">Reports the fraction of the update completed, from 0.0 to 1.0.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task UpdateDeviceAsync(FirmwarePackage package, IProgress<double> progress, CancellationToken cancellationToken = default);
}
