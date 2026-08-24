using System.Net;

namespace MPHEditor.Services;

/// <summary>
/// Wi-Fi connection state reported by the Morpheus HypnoLight device, matching
/// <c>wifi_mgr_state_t</c> in the firmware. See <c>doc/communication_protocol.md</c>.
/// </summary>
public enum WifiState : byte
{
    Disconnected = 0x00,
    Connecting = 0x01,
    Connected = 0x02,
    Failed = 0x03,
}

/// <summary>
/// Snapshot of the device's Wi-Fi connection state, as reported by the 8-byte Wi-Fi
/// status notification (opcode <c>0x33</c>) described in <c>doc/communication_protocol.md</c>.
/// </summary>
/// <param name="State">The current Wi-Fi connection state.</param>
/// <param name="Ip">The device's IPv4 address, or <see langword="null"/> when not connected.</param>
/// <param name="Port">The TCP command port advertised by the device (normally 3333).</param>
public sealed record WifiStatus(WifiState State, IPAddress? Ip, ushort Port)
{
    /// <summary>
    /// Decodes an 8-byte Wi-Fi status payload received from the device.
    /// </summary>
    /// <param name="data">The raw 8-byte payload (marker, state, 4 IP bytes, 2 port bytes).</param>
    /// <returns>The decoded <see cref="WifiStatus"/>.</returns>
    public static WifiStatus FromPayload(byte[] data)
    {
        var state = (WifiState)data[1];
        IPAddress? ip = null;
        if (state == WifiState.Connected)
        {
            ip = new IPAddress([data[2], data[3], data[4], data[5]]);
        }
        ushort port = (ushort)(data[6] | (data[7] << 8));
        return new WifiStatus(state, ip, port);
    }
}
