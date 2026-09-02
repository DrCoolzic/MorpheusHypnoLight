// Ignore Spelling: Ble

using MPHCore.Models;

namespace MPHEditor.Services;

/// <summary>
/// Operating modes of the Morpheus HypnoLight device.
/// </summary>
public enum BleMode : byte
{
    Player = 0,
    Editor = 1
}

/// <summary>
/// Service for managing Morpheus HypnoLight device communications.
/// Routes commands over Wi-Fi when a Wi-Fi command channel is active, otherwise over Bluetooth Low Energy (BLE).
/// Handles device discovery, connection management, and command transmission.
/// </summary>
public interface IBleService
{
    /// <summary>
    /// Gets a value indicating whether a Morpheus HypnoLight device is currently connected.
    /// </summary>
    bool IsConnected { get; }

    /// <summary>
    /// Gets a value indicating whether the service is currently trying to connect to a device.
    /// </summary>
    bool IsConnecting { get; }

    /// <summary>
    /// Gets the current status message for the user.
    /// </summary>
    string Status { get; }

    /// <summary>
    /// Gets a value indicating whether Bluetooth is available and enabled on the device.
    /// </summary>
    bool IsBluetoothEnabled { get; }

    /// <summary>
    /// Raised when the connection state changes.
    /// </summary>
    event EventHandler<bool> ConnectedChanged;

    /// <summary>
    /// Raised when the connecting state changes.
    /// </summary>
    event EventHandler<bool> ConnectingChanged;

    /// <summary>
    /// Raised when the status text changes.
    /// </summary>
    event EventHandler<string> StatusChanged;

    /// <summary>
    /// Raised when a status notification is received from the device's Status characteristic.
    /// </summary>
    /// <remarks>
    /// The tuple contains the echoed opcode and the result code, as described in
    /// <c>doc/communication_protocol.md</c>.
    /// </remarks>
    event EventHandler<(byte Opcode, byte ResultCode)> CommandStatusReceived;

    /// <summary>
    /// Raised whenever a Wi-Fi status notification (opcode <c>0x33</c> payload) is received
    /// from the device, either unsolicited (state change) or as the direct reply to
    /// <see cref="GetWifiStatusAsync"/>. Always delivered over BLE, regardless of the
    /// transport currently used for other commands. See <c>doc/communication_protocol.md</c>.
    /// </summary>
    event EventHandler<WifiStatus> WifiStatusChanged;

    /// <summary>
    /// Raised whenever a thermal status notification (opcode <c>0x51</c> payload) is received
    /// from the device, either unsolicited or as the direct reply to
    /// <see cref="GetThermalStatusAsync"/>. Delivered over whichever transport (BLE or Wi-Fi)
    /// is currently active. See <c>doc/communication_protocol.md</c>.
    /// </summary>
    event EventHandler<ThermalStatus> ThermalStatusChanged;

    /// <summary>
    /// Raised whenever the actually active command transport switches between BLE and Wi-Fi
    /// (<see langword="true"/> when Wi-Fi is active). This can differ from the device-reported
    /// Wi-Fi connection state: the device may be connected to Wi-Fi while the app still uses
    /// BLE (e.g. the phone itself has no Wi-Fi access to reach the device's IP), in which case
    /// this stays/returns to <see langword="false"/>.
    /// </summary>
    event EventHandler<bool> WifiTransportActiveChanged;

    /// <summary>
    /// Gets a value indicating whether commands are currently routed over the Wi-Fi TCP
    /// transport instead of BLE. See <see cref="WifiTransportActiveChanged"/>.
    /// </summary>
    bool IsWifiTransportActive { get; }

    /// <summary>
    /// Checks whether Bluetooth is enabled and all required permissions are granted.
    /// </summary>
    /// <returns>True if Bluetooth can be used, false otherwise.</returns>
    Task<bool> CheckBluetoothStatusAsync();
    /// <summary>
    /// Starts scanning for and connects to a Morpheus HypnoLight device.
    /// </summary>
    Task ConnectAsync();

    /// <summary>
    /// Disconnects from the current Morpheus HypnoLight device and restarts auto-connect.
    /// </summary>
    Task DisconnectAsync();

    /// <summary>
    /// Disconnects from the current Morpheus HypnoLight device without restarting auto-connect.
    /// </summary>
    /// <remarks>Primarily used for testing.</remarks>
    Task ForceDisconnectAsync();

    /// <summary>
    /// Transfers a full sequence to the device.
    /// </summary>
    /// <param name="seq">The sequence to encode and transfer.</param>
    /// <remarks>
    /// Internally encodes <paramref name="seq"/> into the MHL compact wire format and drives the
    /// <c>LOAD_START</c> (<c>0x10</c>), <c>LOAD_CHUNK</c> (<c>0x11</c>), and <c>LOAD_COMMIT</c> (<c>0x12</c>)
    /// opcodes, fragmenting the payload according to the negotiated ATT MTU.
    /// See <c>doc/communication_protocol.md</c> for the wire protocol.
    /// </remarks>
    Task LoadSequenceAsync(Sequence seq);

    /// <summary>
    /// Transfers an updated single step to the device.
    /// </summary>
    /// <param name="stepIndex">The index of the step to update.</param>
    /// <param name="step">The step to encode and transfer.</param>
    /// <remarks>
    /// Internally encodes <paramref name="step"/> into the MHL compact wire format and drives the
    /// <c>UPDATE_STEP_START</c> (<c>0x20</c>), <c>UPDATE_STEP_CHUNK</c> (<c>0x21</c>), and
    /// <c>UPDATE_STEP_COMMIT</c> (<c>0x22</c>) opcodes, fragmenting the payload according to the
    /// negotiated ATT MTU. See <c>doc/communication_protocol.md</c> for the wire protocol.
    /// </remarks>
    Task UpdateStepAsync(int stepIndex, Step step);

    /// <summary>
    /// Sends the <c>PLAY</c> command (opcode <c>0x01</c>) to start or resume playback.
    /// </summary>
    /// <remarks>See <c>doc/communication_protocol.md</c> for the wire protocol.</remarks>
    Task PlayAsync();

    /// <summary>
    /// Sends the <c>SEEK</c> command (opcode <c>0x04</c>) to jump to an absolute position.
    /// </summary>
    /// <param name="positionMs">The target position, in milliseconds.</param>
    /// <remarks>See <c>doc/communication_protocol.md</c> for the wire protocol.</remarks>
    Task SeekAsync(int positionMs);

    /// <summary>
    /// Sends the stop command to the device.
    /// </summary>
    Task StopAsync();

    /// <summary>
    /// Sends a pause command to the device.
    /// </summary>
    Task PauseAsync();

    /// <summary>
    /// Sends a global brightness value (0-100) to the device.
    /// </summary>
    /// <param name="brightness">The brightness percentage.</param>
    Task SendBrightnessAsync(int brightness);

    /// <summary>
    /// Sets the device operating mode (Player or Editor).
    /// In Player mode, pausing playback turns the LEDs off.
    /// In Editor mode, pausing playback leaves the LEDs on.
    /// </summary>
    /// <param name="mode">The desired operating mode.</param>
    Task SetModeAsync(BleMode mode);

    /// <summary>
    /// Writes a raw byte buffer to the command characteristic.
    /// </summary>
    /// <param name="buffer">The bytes to send.</param>
    void WriteBuffer(byte[] buffer);

    /// <summary>
    /// Sends the <c>WIFI_SET_CREDENTIALS</c> command (opcode <c>0x30</c>) over BLE to store new
    /// Wi-Fi credentials on the device and trigger a connection attempt.
    /// </summary>
    /// <param name="ssid">The Wi-Fi network SSID.</param>
    /// <param name="password">The Wi-Fi network password.</param>
    /// <remarks>
    /// This only confirms the credentials were accepted; the actual connection outcome is
    /// reported asynchronously via <see cref="WifiStatusChanged"/>. Always sent over BLE,
    /// even if a Wi-Fi command transport is currently active. See
    /// <c>doc/communication_protocol.md</c>.
    /// </remarks>
    Task SetWifiCredentialsAsync(string ssid, string password);

    /// <summary>
    /// Sends the <c>WIFI_CONNECT</c> command (opcode <c>0x31</c>) over BLE to (re)attempt a
    /// connection using the credentials already stored on the device.
    /// </summary>
    Task ConnectWifiAsync();

    /// <summary>
    /// Sends the <c>WIFI_DISCONNECT</c> command (opcode <c>0x32</c>) over BLE to force the
    /// device back to BLE-only operation.
    /// </summary>
    Task DisconnectWifiAsync();

    /// <summary>
    /// Sends the <c>WIFI_GET_STATUS</c> command (opcode <c>0x33</c>) over BLE and awaits the
    /// resulting 8-byte Wi-Fi status reply.
    /// </summary>
    /// <returns>The current Wi-Fi status reported by the device.</returns>
    Task<WifiStatus> GetWifiStatusAsync();

    /// <summary>
    /// Sends the <c>GET_THERMAL_STATUS</c> command (opcode <c>0x51</c>) and awaits the
    /// resulting 6-byte thermal status reply. Routed over whichever transport (Wi-Fi or BLE)
    /// is currently active, falling back to BLE if the Wi-Fi send fails.
    /// </summary>
    /// <returns>The current temperature and fan speed reported by the device.</returns>
    Task<ThermalStatus> GetThermalStatusAsync();
}
