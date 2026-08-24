using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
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
        var manifestPath = Path.Combine(firmwareDir, "manifest.json");

        if (!File.Exists(manifestPath))
        {
            _logger.LogInformation("No firmware manifest found at {Path}", manifestPath);
            return new List<FirmwarePackage>();
        }

        string json;
        try
        {
            json = await File.ReadAllTextAsync(manifestPath).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read firmware manifest");
            return new List<FirmwarePackage>();
        }

        List<FirmwarePackage>? entries;
        try
        {
            entries = JsonSerializer.Deserialize<List<FirmwarePackage>>(json);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to parse firmware manifest");
            return new List<FirmwarePackage>();
        }

        if (entries is null || entries.Count == 0)
        {
            return new List<FirmwarePackage>();
        }

        var packages = new List<FirmwarePackage>(entries.Count);
        foreach (var entry in entries)
        {
            var binPath = Path.Combine(firmwareDir, entry.FileName);
            if (!File.Exists(binPath))
            {
                _logger.LogWarning("Firmware binary {FileName} declared in manifest but not found", entry.FileName);
                continue;
            }

            var size = new FileInfo(binPath).Length;
            packages.Add(entry with { FilePath = binPath, Size = size });
        }

        return packages;
    }

    /// <inheritdoc />
    public Task<Version?> GetDeviceVersionAsync(CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("GetDeviceVersion not implemented yet");
        return Task.FromResult<Version?>(null);
    }

    /// <inheritdoc />
    public Task UpdateDeviceAsync(FirmwarePackage package, IProgress<double> progress, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("UpdateDevice not implemented yet");
        throw new NotImplementedException();
    }
}
