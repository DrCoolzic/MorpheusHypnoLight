using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using MPHEditor.Utilities;

namespace MPHEditor.Services;

/// <summary>
/// Default implementation of <see cref="IFirmwareUpdateService"/>.
/// </summary>
public sealed class FirmwareUpdateService : IFirmwareUpdateService
{
    private readonly IBleService _bleService;
    private readonly IWifiCommandService _wifiCommandService;
    private readonly ILogger<FirmwareUpdateService> _logger;

    public FirmwareUpdateService(IBleService bleService, IWifiCommandService wifiCommandService, ILogger<FirmwareUpdateService> logger)
    {
        _bleService = bleService;
        _wifiCommandService = wifiCommandService;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<FirmwarePackage>> ScanAvailableFirmwareAsync()
    {
        var firmwareDir = AppDirectories.GetFirmwareDirectory();
        var binFiles = Directory.EnumerateFiles(firmwareDir, "*.bin").ToArray();

        if (binFiles.Length == 0)
        {
            _logger.LogInformation("No firmware binaries found in {Path}", firmwareDir);
            return new List<FirmwarePackage>();
        }

        if (binFiles.Length > 1)
        {
            _logger.LogWarning("Multiple firmware binaries found in {Path}; only one is allowed", firmwareDir);
            return new List<FirmwarePackage>();
        }

        var binPath = binFiles[0];
        var fileName = Path.GetFileName(binPath);
        const string prefix = "firmware_";
        var nameWithoutExt = Path.GetFileNameWithoutExtension(fileName);

        if (!nameWithoutExt.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning("Firmware binary {FileName} does not start with '{Prefix}'", fileName, prefix);
            return new List<FirmwarePackage>();
        }

        var version = nameWithoutExt.Substring(prefix.Length).Replace('_', '.');
        if (!System.Version.TryParse(version, out _) || version.Contains(' '))
        {
            _logger.LogWarning("Could not parse firmware version from {FileName}", fileName);
            return new List<FirmwarePackage>();
        }

        var size = new FileInfo(binPath).Length;
        var sha256 = await ComputeSha256Async(binPath, default).ConfigureAwait(false);

        return new List<FirmwarePackage>
        {
            new FirmwarePackage(fileName, version, binPath, size, sha256, null)
        };
    }

    /// <inheritdoc />
    public async Task<Version?> GetDeviceVersionAsync(CancellationToken cancellationToken = default)
    {
        if (!_wifiCommandService.IsConnected)
        {
            _logger.LogInformation("Wi-Fi command connection not active; cannot read device version");
            return null;
        }

        try
        {
            var response = await _wifiCommandService.SendRawCommandAsync(0x50, Array.Empty<byte>()).ConfigureAwait(false);
            if (response.Length < 6 || response[0] != 0x50 || response[1] != 0x00)
            {
                _logger.LogWarning("Unexpected GET_VERSION reply: {Length} bytes, opcode 0x{Opcode:X2}, result 0x{Result:X2}",
                                   response.Length, response[0], response[1]);
                return null;
            }

            return new Version(response[2], response[3], response[4], response[5]);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get device firmware version");
            return null;
        }
    }

    /// <inheritdoc />
    public async Task UpdateDeviceAsync(FirmwarePackage package, IProgress<double> progress, CancellationToken cancellationToken = default)
    {
        if (package is null)
            throw new ArgumentNullException(nameof(package));
        if (!File.Exists(package.FilePath))
            throw new FileNotFoundException("Firmware binary not found", package.FilePath);
        if (!_wifiCommandService.IsConnected)
            throw new InvalidOperationException("OTA requires an active Wi-Fi command connection");

        await using var stream = File.OpenRead(package.FilePath);
        var totalSize = (uint)stream.Length;
        if (totalSize == 0)
            throw new InvalidOperationException("Firmware binary is empty");

        if (!string.IsNullOrEmpty(package.Sha256))
        {
            var expectedHash = package.Sha256.ToLowerInvariant();
            var actualHash = await ComputeSha256Async(package.FilePath, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Firmware SHA-256 mismatch: expected {expectedHash}, got {actualHash}");
        }

        _logger.LogInformation("Starting OTA for {FileName} ({TotalSize} bytes)", package.FileName, totalSize);

        var startPayload = new byte[4];
        startPayload[0] = (byte)(totalSize & 0xFF);
        startPayload[1] = (byte)((totalSize >> 8) & 0xFF);
        startPayload[2] = (byte)((totalSize >> 16) & 0xFF);
        startPayload[3] = (byte)((totalSize >> 24) & 0xFF);

        var (startOpcode, startResult) = await _wifiCommandService.SendCommandAsync(0x40, startPayload);
        if (startResult != 0x00)
            throw new InvalidOperationException($"OTA_START failed with result 0x{startResult:X2}");

        const int chunkSize = WifiCommandService.WifiTransferChunkSize;
        var chunkBuffer = new byte[chunkSize];
        long offset = 0;
        int read;
        while ((read = await stream.ReadAsync(chunkBuffer.AsMemory(0, chunkSize), cancellationToken).ConfigureAwait(false)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var chunkPayload = new byte[4 + read];
            chunkPayload[0] = (byte)(offset & 0xFF);
            chunkPayload[1] = (byte)((offset >> 8) & 0xFF);
            chunkPayload[2] = (byte)((offset >> 16) & 0xFF);
            chunkPayload[3] = (byte)((offset >> 24) & 0xFF);
            Array.Copy(chunkBuffer, 0, chunkPayload, 4, read);

            var (chunkOpcode, chunkResult) = await _wifiCommandService.SendCommandAsync(0x41, chunkPayload);
            if (chunkResult != 0x00)
                throw new InvalidOperationException($"OTA_CHUNK at offset {offset} failed with result 0x{chunkResult:X2}");

            offset += read;
            progress?.Report(offset / (double)totalSize);
        }

        await _wifiCommandService.SendCommandNoReplyAsync(0x42, Array.Empty<byte>());
        _logger.LogInformation("OTA commit sent; device will restart into the new firmware");
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        using var stream = File.OpenRead(path);
        using var sha = SHA256.Create();
        var hash = await sha.ComputeHashAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
