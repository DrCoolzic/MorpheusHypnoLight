using System.ComponentModel;
using Microsoft.Extensions.Logging;

namespace MPHEditor.Services;

/// <inheritdoc cref="IThermalService"/>
public sealed class ThermalService : IThermalService, IDisposable
{
    /// <summary>
    /// Interval between two automatic polls, as requested: "environ toutes les minutes".
    /// </summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Delay before retrying after a failed poll, shorter than <see cref="PollInterval"/> so
    /// a transient failure (e.g. a momentary Wi-Fi hiccup) does not leave stale values for a
    /// full minute.
    /// </summary>
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(10);

    private readonly IBleService _bleService;
    private readonly ILogger<ThermalService> _logger;
    private CancellationTokenSource? _pollingCts;

    public ThermalService(IBleService bleService, ILogger<ThermalService> logger)
    {
        _bleService = bleService;
        _logger = logger;
        _bleService.ConnectedChanged += OnConnectedChanged;

        if (_bleService.IsConnected)
            StartPolling();
    }

    /// <inheritdoc />
    public double? TemperatureCelsius { get; private set; }

    /// <inheritdoc />
    public int? FanRpm { get; private set; }

    /// <inheritdoc />
    public DateTime? LastUpdated { get; private set; }

    /// <inheritdoc />
    public event EventHandler<ThermalStatus>? ThermalStatusUpdated;

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <inheritdoc />
    public async Task<ThermalStatus?> RefreshAsync()
    {
        if (!_bleService.IsConnected)
            return null;

        try
        {
            var status = await _bleService.GetThermalStatusAsync();
            ApplyStatus(status);
            return status;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to refresh thermal status");
            return null;
        }
    }

    private void OnConnectedChanged(object? sender, bool connected)
    {
        if (connected)
            StartPolling();
        else
            StopPolling();
    }

    private void StartPolling()
    {
        StopPolling();
        _pollingCts = new CancellationTokenSource();
        _ = PollLoopAsync(_pollingCts.Token);
    }

    private void StopPolling()
    {
        _pollingCts?.Cancel();
        _pollingCts?.Dispose();
        _pollingCts = null;
    }

    /// <summary>
    /// Loops for as long as the device stays connected, querying
    /// <see cref="IBleService.GetThermalStatusAsync"/> once immediately and then every
    /// <see cref="PollInterval"/> (or <see cref="RetryInterval"/> after a failed attempt).
    /// </summary>
    private async Task PollLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested && _bleService.IsConnected)
        {
            var delay = PollInterval;
            try
            {
                var status = await _bleService.GetThermalStatusAsync();
                ApplyStatus(status);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Thermal status poll failed, retrying in {RetryInterval}", RetryInterval);
                delay = RetryInterval;
            }

            try
            {
                await Task.Delay(delay, token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void ApplyStatus(ThermalStatus status)
    {
        TemperatureCelsius = status.TemperatureCelsius;
        FanRpm = status.FanRpm;
        LastUpdated = DateTime.Now;

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TemperatureCelsius)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FanRpm)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LastUpdated)));
        ThermalStatusUpdated?.Invoke(this, status);
    }

    public void Dispose()
    {
        _bleService.ConnectedChanged -= OnConnectedChanged;
        StopPolling();
    }
}
