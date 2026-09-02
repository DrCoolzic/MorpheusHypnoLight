namespace MPHEditor.Services;

/// <summary>
/// Snapshot of the device's thermal state, as reported by the 6-byte
/// <c>GET_THERMAL_STATUS</c> reply (opcode <c>0x51</c>) described in
/// <c>doc/communication_protocol.md</c>.
/// </summary>
/// <param name="TemperatureCelsius">
/// The most recent LED plate temperature sample, in degrees Celsius.
/// </param>
/// <param name="FanRpm">The most recent measured fan speed, in RPM.</param>
public sealed record ThermalStatus(double TemperatureCelsius, int FanRpm)
{
    /// <summary>
    /// Decodes a 6-byte thermal status payload received from the device.
    /// </summary>
    /// <param name="data">
    /// The raw 6-byte payload (echoed opcode, result, temperature x10 as a signed
    /// little-endian int16, fan RPM as an unsigned little-endian uint16).
    /// </param>
    /// <returns>The decoded <see cref="ThermalStatus"/>.</returns>
    public static ThermalStatus FromPayload(byte[] data)
    {
        short temperatureX10 = (short)(data[2] | (data[3] << 8));
        ushort fanRpm = (ushort)(data[4] | (data[5] << 8));
        return new ThermalStatus(temperatureX10 / 10.0, fanRpm);
    }
}
