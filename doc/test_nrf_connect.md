# Manual Test: Wi-Fi Provisioning via nRF Connect

This document describes how to manually reproduce the end-to-end Wi-Fi
provisioning test (BLE -> Wi-Fi connect -> TCP command server) using the
[nRF Connect](https://www.nordicsemi.com/Products/Development-tools/nrf-connect-for-mobile)
mobile app and a simple Python one-liner. See
[`ble_protocol.md`](ble_protocol.md) and [`wifi_protocol.md`](wifi_protocol.md)
for the full protocol reference.

## Prerequisites

- Firmware flashed and running (`idf.py flash monitor`).
- nRF Connect installed on a phone, on the same Wi-Fi network you intend to
  provision the device with.
- A PC with Python 3 installed, on the same Wi-Fi network as the device (for
  the TCP test in step 4).
- `idf.py monitor` open in a terminal to observe device-side logs.

## 1. Connect to the device over BLE

1. Open nRF Connect, scan, and connect to **HypnoLight**.
2. Expand the **Unknown Service** (UUID `d4c38bc0-4f25-af02-8f15-a1b5c2a60000`).
   It exposes two characteristics:
   - `...a60001` - **Command** (WRITE, WRITE NO RESPONSE)
   - `...a60002` - **Status** (NOTIFY, READ)
3. On the Status characteristic, tap the notify icon to subscribe. All
   command replies and Wi-Fi status updates will appear here.

## 2. Send WIFI_SET_CREDENTIALS (opcode 0x30)

Write the following payload (hex) to the Command characteristic:

```text
[0x30] [ssid_len] [ssid bytes...] [password_len] [password bytes...]
```

- `ssid_len` / `password_len` are single bytes giving the length of the
  following ASCII bytes (not NUL-terminated).
- Example for SSID `MontryResidents` (15 chars) and password
  `UnDeuxTroisQuatre` (17 chars):

```text
30 0F 4D 6F 6E 74 72 79 52 65 73 69 64 65 6E 74 73 11 55 6E 44 65 75 78 54 72 6F 69 73 51 75 61 74 72 65
```

Any ASCII-to-hex converter can be used to translate a real SSID/password into
the byte sequence.

**Expected notification on Status:** `30 00` (opcode echo, result `0x00`
success). A non-zero result byte means the length prefixes are wrong (see
`ble_protocol.md` for the result code table).

## 3. Observe the Wi-Fi connection

Watch `idf.py monitor` for:

```text
I (...) wifi:connected with <SSID>, ...
I (...) esp_netif_handlers: sta ip: <IP>, mask: ..., gw: ...
I (...) wifi_manager: connected, ip=<IP>
I (...) command_tcp: listening on port 3333
```

An unsolicited 8-byte notification should also appear on the Status
characteristic:

```text
33 02 <ip0> <ip1> <ip2> <ip3> <port_lo> <port_hi>
```

- Byte 1 = `0x02` (`WIFI_MGR_STATE_CONNECTED`).
- Bytes 2-5 = IPv4 address octets, e.g. `C0 A8 01 6E` = `192.168.1.110`.
- Bytes 6-7 = TCP port, little-endian, e.g. `05 0D` = `3333`.

## 4. Test the TCP command server

From a PC on the same network, send a framed `PLAY` command (opcode `0x01`)
directly over TCP. Framing is a 2-byte little-endian length prefix followed
by the payload, for both requests and replies (see `wifi_protocol.md`).

Replace `192.168.1.110` with the IP reported in step 3:

```powershell
python -c "import socket; s=socket.create_connection(('192.168.1.110',3333),5); s.sendall(bytes([1,0,1])); print('reply hex:', s.recv(64).hex()); s.close()"
```

**Expected output:** `reply hex: 02000100`

- `0200` = reply length (2 bytes).
- `0100` = opcode `0x01` (PLAY), result `0x00` (success).

The device's LED sequence should start playing.

## Troubleshooting

- **Result `0x02` on WIFI_SET_CREDENTIALS**: malformed payload, usually a
  missing or incorrect `ssid_len`/`password_len` byte. Recount the actual
  SSID/password lengths.
- **No Wi-Fi connection log / repeated disconnects**: wrong password, or the
  AP is out of range. Check `wifi:connected with ...` vs
  `wifi:reason` disconnect logs in the monitor output.
- **TCP connection refused**: the server only starts once Wi-Fi reaches the
  `CONNECTED` state (see the `command_tcp: listening on port 3333` log line).
