// Ignore Spelling: Wifi

using System.Net;

namespace MPHEditor.Services;

/// <summary>
/// TCP counterpart of the BLE command channel, used once the Morpheus HypnoLight device is
/// connected to Wi-Fi. Implements the framed command protocol documented in
/// <c>doc/communication_protocol.md</c> (Wi-Fi Command Protocol section): a single persistent
/// TCP connection, 2-byte little-endian length-prefixed messages, and the same opcode table
/// as the BLE transport.
/// </summary>
/// <remarks>
/// This service intentionally does not expose the Wi-Fi provisioning opcodes
/// (<c>0x30</c>-<c>0x33</c>): those always go over BLE, per the app-side design in
/// <c>doc/communication_protocol.md</c>, so that provisioning and status monitoring keep
/// working even when the Wi-Fi/TCP transport is not (yet) usable.
/// </remarks>
public interface IWifiCommandService
{
    /// <summary>
    /// Gets a value indicating whether the TCP command connection is currently established.
    /// </summary>
    bool IsConnected { get; }

    /// <summary>
    /// Attempts to open the TCP command connection to the device.
    /// </summary>
    /// <param name="ip">The device's IPv4 address, as reported by the Wi-Fi status notification.</param>
    /// <param name="port">The device's TCP command port, as reported by the Wi-Fi status notification.</param>
    /// <param name="timeoutMs">The connection attempt timeout, in milliseconds.</param>
    /// <returns><see langword="true"/> if the connection was established, <see langword="false"/> otherwise.</returns>
    Task<bool> TryConnectAsync(IPAddress ip, int port, int timeoutMs = 2000);

    /// <summary>
    /// Closes the TCP command connection, if open. Safe to call when already disconnected.
    /// </summary>
    Task DisconnectAsync();

    /// <summary>
    /// Sends a single framed command and awaits the matching framed status reply on the same
    /// connection.
    /// </summary>
    /// <param name="opcode">The command opcode.</param>
    /// <param name="payload">The opcode-specific payload.</param>
    /// <returns>The echoed opcode and result code reported by the device.</returns>
    /// <exception cref="InvalidOperationException">Thrown when not connected.</exception>
    /// <exception cref="TimeoutException">Thrown when no reply is received in time.</exception>
    Task<(byte Opcode, byte ResultCode)> SendCommandAsync(byte opcode, byte[] payload);

    /// <summary>
    /// Sends a single framed command and returns the full framed reply bytes.
    /// </summary>
    /// <param name="opcode">The command opcode.</param>
    /// <param name="payload">The opcode-specific payload.</param>
    /// <returns>The full bytes of the framed reply received from the device.</returns>
    Task<byte[]> SendRawCommandAsync(byte opcode, byte[] payload);

    /// <summary>
    /// Sends a single framed command without waiting for a reply.
    /// </summary>
    /// <param name="opcode">The command opcode.</param>
    /// <param name="payload">The opcode-specific payload.</param>
    Task SendCommandNoReplyAsync(byte opcode, byte[] payload);
}
