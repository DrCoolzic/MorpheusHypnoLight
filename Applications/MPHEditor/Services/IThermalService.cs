using System.ComponentModel;

namespace MPHEditor.Services;

/// <summary>
/// Periodically polls the connected Morpheus HypnoLight device for its current temperature
/// and fan speed (<c>GET_THERMAL_STATUS</c>, opcode <c>0x51</c>) and exposes the latest values.
/// Polling starts automatically while a device is connected and stops on disconnect.
/// </summary>
public interface IThermalService : INotifyPropertyChanged
{
    /// <summary>
    /// Gets the most recently measured LED plate temperature, in degrees Celsius, or
    /// <see langword="null"/> if no reading has been received yet.
    /// </summary>
    double? TemperatureCelsius { get; }

    /// <summary>
    /// Gets the most recently measured fan speed, in RPM, or <see langword="null"/> if no
    /// reading has been received yet.
    /// </summary>
    int? FanRpm { get; }

    /// <summary>
    /// Gets the timestamp of the last successful poll, or <see langword="null"/> if no
    /// reading has been received yet.
    /// </summary>
    DateTime? LastUpdated { get; }

    /// <summary>
    /// Raised whenever a new thermal status reading is successfully received, either from
    /// the periodic poll or from <see cref="RefreshAsync"/>.
    /// </summary>
    event EventHandler<ThermalStatus> ThermalStatusUpdated;

    /// <summary>
    /// Immediately queries the device for its current thermal status, updating
    /// <see cref="TemperatureCelsius"/> and <see cref="FanRpm"/> on success. Does not
    /// interfere with the periodic polling loop.
    /// </summary>
    /// <returns>The current thermal status, or <see langword="null"/> if the query failed.</returns>
    Task<ThermalStatus?> RefreshAsync();
}
