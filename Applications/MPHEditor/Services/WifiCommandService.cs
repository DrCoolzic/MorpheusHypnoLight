// Ignore Spelling: Wifi

using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace MPHEditor.Services;

/// <summary>
/// TCP implementation of <see cref="IWifiCommandService"/>. Maintains a single persistent
/// socket to the device's command port and serializes every command/status round-trip, since
/// the firmware TCP server accepts a single client connection at a time. See
/// <c>doc/communication_protocol.md</c> for the wire protocol.
/// </summary>
public class WifiCommandService : IWifiCommandService, IDisposable
{
    private const int COMMAND_TIMEOUT_MS = 5000;
    // Larger than the BLE ATT MTU-constrained chunk size, per the design goal of bigger
    // LOAD_CHUNK/UPDATE_STEP_CHUNK payloads over Wi-Fi. Stays comfortably under the
    // firmware's COMMAND_TCP_MAX_MSG_LEN (4096 bytes), leaving room for the opcode/offset header.
    public const int WifiTransferChunkSize = 2048;

    private readonly ILogger<WifiCommandService> _logger;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private TcpClient? _tcpClient;
    private NetworkStream? _stream;

    public WifiCommandService(ILogger<WifiCommandService> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public bool IsConnected => _tcpClient?.Connected == true && _stream != null;

    /// <inheritdoc />
    public async Task<bool> TryConnectAsync(IPAddress ip, int port, int timeoutMs = 2000)
    {
        await DisconnectAsync();

        try
        {
            var client = new TcpClient();
            using var cts = new CancellationTokenSource(timeoutMs);
            await client.ConnectAsync(ip, port, cts.Token);
            client.NoDelay = true;

            _tcpClient = client;
            _stream = client.GetStream();
            _logger.LogInformation("Wi-Fi command connection established to {ip}:{port}", ip, port);
            return true;
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Wi-Fi command connection to {ip}:{port} timed out", ip, port);
        }
        catch (Exception ex)
        {
            _logger.LogInformation(ex, "Wi-Fi command connection to {ip}:{port} failed", ip, port);
        }

        await DisconnectAsync();
        return false;
    }

    /// <inheritdoc />
    public Task DisconnectAsync()
    {
        _stream?.Dispose();
        _stream = null;
        _tcpClient?.Dispose();
        _tcpClient = null;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task<(byte Opcode, byte ResultCode)> SendCommandAsync(byte opcode, byte[] payload)
    {
        var response = await SendRawCommandAsync(opcode, payload);
        return (response[0], response[1]);
    }

    /// <inheritdoc />
    public async Task<byte[]> SendRawCommandAsync(byte opcode, byte[] payload)
    {
        if (!IsConnected || _stream is null)
            throw new InvalidOperationException("Wi-Fi command connection is not established.");

        await _sendLock.WaitAsync();
        try
        {
            var message = new byte[1 + payload.Length];
            message[0] = opcode;
            Array.Copy(payload, 0, message, 1, payload.Length);

            await WriteFrameAsync(_stream, message);

            using var cts = new CancellationTokenSource(COMMAND_TIMEOUT_MS);
            byte[] response;
            try
            {
                response = await ReadFrameAsync(_stream, cts.Token);
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException($"No Wi-Fi status reply received for opcode 0x{opcode:X2}.");
            }

            if (response.Length < 2)
                throw new InvalidOperationException($"Malformed Wi-Fi status reply ({response.Length} bytes).");

            return response;
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            _logger.LogWarning(ex, "Wi-Fi command connection lost while sending opcode 0x{opcode:X2}", opcode);
            await DisconnectAsync();
            throw;
        }
        finally
        {
            _sendLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task SendCommandNoReplyAsync(byte opcode, byte[] payload)
    {
        if (!IsConnected || _stream is null)
            throw new InvalidOperationException("Wi-Fi command connection is not established.");

        await _sendLock.WaitAsync();
        try
        {
            var message = new byte[1 + payload.Length];
            message[0] = opcode;
            Array.Copy(payload, 0, message, 1, payload.Length);
            await WriteFrameAsync(_stream, message);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            _logger.LogWarning(ex, "Wi-Fi command connection lost while sending opcode 0x{opcode:X2}", opcode);
            await DisconnectAsync();
            throw;
        }
        finally
        {
            _sendLock.Release();
        }
    }

    /// <summary>
    /// Writes a length-prefixed frame to the given stream: a 2-byte little-endian length
    /// followed by the payload bytes.
    /// </summary>
    private static async Task WriteFrameAsync(NetworkStream stream, byte[] payload)
    {
        var frame = new byte[2 + payload.Length];
        frame[0] = (byte)(payload.Length & 0xFF);
        frame[1] = (byte)((payload.Length >> 8) & 0xFF);
        Array.Copy(payload, 0, frame, 2, payload.Length);
        await stream.WriteAsync(frame);
    }

    /// <summary>
    /// Reads a single length-prefixed frame from the given stream.
    /// </summary>
    private static async Task<byte[]> ReadFrameAsync(NetworkStream stream, CancellationToken ct)
    {
        var lengthBytes = await ReadExactAsync(stream, 2, ct);
        int length = lengthBytes[0] | (lengthBytes[1] << 8);
        return await ReadExactAsync(stream, length, ct);
    }

    /// <summary>
    /// Reads exactly <paramref name="count"/> bytes from the stream, looping until the buffer
    /// is filled since TCP does not guarantee message boundaries per read.
    /// </summary>
    private static async Task<byte[]> ReadExactAsync(NetworkStream stream, int count, CancellationToken ct)
    {
        var buffer = new byte[count];
        int offset = 0;
        while (offset < count)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, count - offset), ct);
            if (read == 0)
                throw new IOException("Wi-Fi command connection closed by the device.");
            offset += read;
        }
        return buffer;
    }

    public void Dispose()
    {
        _stream?.Dispose();
        _tcpClient?.Dispose();
        _sendLock.Dispose();
        GC.SuppressFinalize(this);
    }
}
