# Morpheus HypnoLight Communication Protocol (BLE + Wi-Fi)

## Overview

This document is the single consolidated reference for how the MPHEditor app talks to the
Morpheus HypnoLight firmware, over both of its transports:

- **BLE** (always available): used for discovery, Wi-Fi provisioning, and as the control
  channel of last resort.
- **Wi-Fi/TCP** (opportunistic): used once the device is connected to the local network, to
  reduce command latency for real-time parameter updates and speed up large sequence
  transfers.

It replaces the previous `ble_protocol.md` and `wifi_protocol.md` documents, which described
the same system split across two files with some duplication. It covers, in order:

1. [Architecture](#architecture) - how the two transports share one command dispatch core.
2. [BLE Transport](#ble-transport) - GATT service, opcodes, status notifications.
3. [Wi-Fi Transport](#wi-fi-transport) - Wi-Fi manager state machine, TCP command protocol.
4. [Connection & Provisioning Flow](#connection--provisioning-flow) - step-by-step scenarios
   (fresh device, reboot, transport switching, connection loss, re-provisioning).
5. [App-Side Transport Selection](#app-side-transport-selection-not-yet-implemented) - design
   for the (not yet implemented) MPHEditor logic that picks BLE vs Wi-Fi.
6. [Security Considerations](#security-considerations) and [Open Points](#open-points).

**Non-goals:** iOS support (Bonjour/mDNS entitlements) and
cloud/remote control outside the local network are out of scope.

## Architecture

```text
                    +-------------------------+
                    |   Command dispatch core |
                    |  (opcode parsing/exec)  |
                    +------------+------------+
                           ^             ^
                           |             |
                +----------+--+     +----+---------+
                |  BLE transport|    | Wi-Fi transport|
                |  (NimBLE GATT)|    |  (TCP server)   |
                +---------------+    +-----------------+
```

- `Firmware/components/command_dispatch/command_dispatch.c` implements
  `command_dispatch_process(reply_ctx, reply_fn, data, len)`, containing all opcode parsing
  and execution (`PLAY`/`PAUSE`/.../`WIFI_*`). It is fully transport-agnostic: it takes an
  opaque `reply_ctx` and a `reply_fn` callback used to send the status/notification payload
  back, instead of assuming a BLE connection handle.
- `Firmware/components/ble/ble.c` calls `command_dispatch_process()` from its GATT write
  handler, passing the NimBLE connection handle as `reply_ctx` and a notify-based callback as
  `reply_fn`.
- `Firmware/components/command_tcp/command_tcp.c` calls the same
  `command_dispatch_process()` from its TCP read loop, passing the client socket file
  descriptor as `reply_ctx` and a framed-socket-write callback as `reply_fn`.
- `Firmware/components/wifi_manager/wifi_manager.c` owns the ESP-IDF Wi-Fi STA driver
  lifecycle and broadcasts state changes to any number of subscribers (both `ble.c`, for
  status notifications, and `command_tcp.c`, to start/stop the TCP server, subscribe
  independently via `wifi_manager_add_state_callback()`).
- BLE remains always-on for provisioning and fallback control, even once the app has
  switched to the Wi-Fi transport, since Wi-Fi and BLE share the same 2.4 GHz radio via a
  time-division scheduler on the ESP32 (heavy simultaneous traffic on both would degrade
  both links, which is why the app is expected to go BLE-idle once Wi-Fi is active).

## BLE Transport

### GATT Service

| Item | Value |
| --- | --- |
| Service UUID | `D4C38BC0-4F25-AF02-8F15-A1B5C2A60000` (128-bit) |
| Command characteristic UUID | `D4C38BC0-4F25-AF02-8F15-A1B5C2A60001` (write, no response) |
| Status characteristic UUID | `D4C38BC0-4F25-AF02-8F15-A1B5C2A60002` (notify, read) |

The device name advertised is `HypnoLight`. All multi-byte integer fields are little-endian.

### Command Messages

All command messages are written to the command characteristic. The first byte is the
opcode and is followed by the opcode-specific payload.

| Opcode | Name | Payload | Description |
| --- | --- | --- | --- |
| `0x01` | `PLAY` | none | Start or resume playback. |
| `0x02` | `PAUSE` | none | Pause playback. |
| `0x03` | `STOP` | none | Stop and return to the beginning. |
| `0x04` | `SEEK` | 4 bytes: position_ms | Jump to the absolute position in milliseconds. |
| `0x05` | `BRIGHTNESS` | 1 byte: 0-100 | Set the global brightness multiplier. |
| `0x06` | `SET_MODE` | 1 byte: `0x00` player, `0x01` editor | Set the device operating mode. In player mode `PAUSE` turns the LEDs off; in editor mode `PAUSE` freezes the current LED state. |
| `0x10` | `LOAD_START` | 4 bytes: total_size | Start a new full-sequence transfer. |
| `0x11` | `LOAD_CHUNK` | 2 bytes: offset + data | Place data bytes at the given offset in the transfer buffer. |
| `0x12` | `LOAD_COMMIT` | none | Validate and load the transferred full sequence. |
| `0x20` | `UPDATE_STEP_START` | 1 byte: step_index, 2 bytes: step_size | Start a single-step update transfer. |
| `0x21` | `UPDATE_STEP_CHUNK` | 2 bytes: offset + data | Place data bytes at the given offset in the step update buffer. |
| `0x22` | `UPDATE_STEP_COMMIT` | none | Validate and apply the updated step. |
| `0x30` | `WIFI_SET_CREDENTIALS` | 1 byte: ssid_len, ssid bytes, 1 byte: password_len, password bytes | Store the SSID/password (via `esp_wifi`'s flash storage) and trigger a connection attempt. |
| `0x31` | `WIFI_CONNECT` | none | (Re)attempt to connect using the stored Wi-Fi credentials, e.g. after a reboot or network change. Fails with result `0x02` if no credentials are stored. |
| `0x32` | `WIFI_DISCONNECT` | none | Disconnect from Wi-Fi and stop the TCP command server, forcing BLE-only operation. |
| `0x33` | `WIFI_GET_STATUS` | none | Request an immediate 8-byte Wi-Fi status reply instead of waiting for a state-change notification. |
| `0x40` | `OTA_START` | 4 bytes: total_size (uint32 LE) | Begin a firmware OTA transfer; the image must fit in the active OTA partition. |
| `0x41` | `OTA_CHUNK` | 4 bytes: offset (uint32 LE) + data | Write the next image bytes at the given offset. |
| `0x42` | `OTA_COMMIT` | none | Validate the received image, set it as the next boot partition, and restart. |
| `0x50` | `GET_VERSION` | none | Request the firmware version as 4 bytes (major.minor.patch.build). |
| `0x51` | `GET_THERMAL_STATUS` | none | Request the current TMP36 temperature and fan tachometer speed. Intended to be polled periodically by the app (e.g. once a minute) rather than pushed by the firmware. |

Every `*_START` command resets the corresponding transfer state. The central should send
chunks in increasing offset order. GATT writes are acknowledged at the ATT level, so no
additional per-fragment acknowledgement is used.

### Status Notifications

The status characteristic emits a 2-byte notification after each command completes (except
`WIFI_GET_STATUS`, `GET_VERSION`, and `GET_THERMAL_STATUS`, see below):

| Byte | Meaning |
| --- | --- |
| 0 | Echoed opcode that produced the status. |
| 1 | Result code: `0x00` success, `0x01` invalid command, `0x02` invalid argument, `0x03` transfer out of range, `0x04` sequence validation failed, `0x05` load failed, `0xFF` internal error. |

A notification is also emitted when the central subscribes, echoing `0x00` with result
`0x00`. **This subscribe-echo is unrelated to Wi-Fi state** - it does not report the current
Wi-Fi status; the app must send `WIFI_GET_STATUS` explicitly if it needs to learn the current
Wi-Fi state right after connecting/subscribing (see
[Connection & Provisioning Flow](#connection--provisioning-flow)).

### Wi-Fi Status Notification

Whenever the Wi-Fi connection state changes, or in direct reply to `WIFI_GET_STATUS`, an
8-byte notification is emitted on the status characteristic instead of the usual 2-byte
payload:

| Byte | Meaning |
| --- | --- |
| 0 | `0x33`: marker identifying this as a Wi-Fi status payload, whether sent as the reply to `WIFI_GET_STATUS` or emitted asynchronously on a state change. |
| 1 | State: `0x00` disconnected, `0x01` connecting, `0x02` connected, `0x03` connection failed (bad credentials / AP not found / timeout while connecting). |
| 2-5 | IPv4 address (4 bytes, little-endian octets), all zero if not connected. |
| 6-7 | TCP command port (little-endian uint16), always `3333` in the current firmware. |

### Version Reply

`GET_VERSION` (`0x50`) returns a 6-byte status payload:

| Byte | Meaning |
| --- | --- |
| 0 | `0x50`: echoed opcode. |
| 1 | Result code: `0x00` success. |
| 2 | Major version. |
| 3 | Minor version. |
| 4 | Patch version. |
| 5 | Build version. |

### Thermal Status Reply

`GET_THERMAL_STATUS` (`0x51`) returns a 6-byte status payload:

| Byte | Meaning |
| --- | --- |
| 0 | `0x51`: echoed opcode. |
| 1 | Result code: `0x00` success. |
| 2-3 | Temperature in degrees Celsius, times 10, as a signed little-endian int16 (e.g. `235` means 23.5 degC). |
| 4-5 | Fan speed in RPM, as an unsigned little-endian uint16. |

The value reflects the most recent sample taken by the firmware's internal thermal control
loop (`Firmware/components/thermal_control/thermal_control.c`), sampled every 2 seconds; it is
not computed on demand.

### Full-Sequence Transfer Flow

1. `LOAD_START` with the exact compact sequence size.
2. One or more `LOAD_CHUNK` messages. The payload begins with the 2-byte offset from the
   start of the compact buffer. The remaining bytes are the raw sequence data.
3. `LOAD_COMMIT` to request validation and loading.
4. The firmware validates the complete buffer, then calls `sequence_load_compact()`. A
   status notification is emitted with the `LOAD_COMMIT` opcode and the result.

The firmware rejects any transfer that would overflow the fixed 16 KiB transfer buffer.

### Single-Step Update Flow

1. `UPDATE_STEP_START` with the target step index and the exact step payload size.
2. One or more `UPDATE_STEP_CHUNK` messages with the 2-byte step-relative offset and raw
   step bytes.
3. `UPDATE_STEP_COMMIT` to validate and apply the step.

The firmware validates the step, decodes it into a temporary `sequence_step_t`, and then
copies it into the active sequence if the current loaded sequence has at least that many
steps. The updated step is applied immediately if it is the currently playing step.

### Fragmentation Example

With a default ATT MTU of 23 bytes, a 256-byte compact demo sequence fits in approximately
14 `LOAD_CHUNK` writes of 19 data bytes each plus a final shorter chunk. The central should
not exceed the negotiated MTU minus three bytes for the opcode and offset fields. When using
a 128-byte step payload, a single `UPDATE_STEP_CHUNK` can carry up to MTU-3 bytes per
fragment.

A larger ATT MTU can be negotiated between the central and the peripheral. In that case, the
chunk size can be increased beyond the default 17 bytes used by `ble_transfer.py`; the
practical limit for `LOAD_CHUNK` data is the negotiated ATT MTU minus the application header
(`opcode` + `offset`) and the BLE write command header. `ble_transfer.py` exposes this
through the `--chunk` option.

### Error Handling

- Unknown opcodes immediately emit `0x01` invalid command.
- Messages shorter than the required opcode payload emit `0x02` invalid argument.
- Chunk offsets that do not match the expected next write or that overflow the declared
  transfer size emit `0x03` transfer out of range and abort the current transfer.
- If validation fails on `*_COMMIT`, the active sequence is not modified and `0x04` is
  emitted.

## Wi-Fi Transport

### Wi-Fi Manager State Machine

`Firmware/components/wifi_manager/wifi_manager.c` owns the ESP-IDF Wi-Fi STA driver and
exposes 4 states (`wifi_mgr_state_t`):

| State | Meaning |
| --- | --- |
| `WIFI_MGR_STATE_DISCONNECTED` (`0x00`) | No active connection attempt; either never provisioned, or was explicitly disconnected, or a background reconnect has not been (re)triggered yet. |
| `WIFI_MGR_STATE_CONNECTING` (`0x01`) | `esp_wifi_connect()` has been called and the outcome (success/failure) is pending. |
| `WIFI_MGR_STATE_CONNECTED` (`0x02`) | `IP_EVENT_STA_GOT_IP` was received; a valid IPv4 address is available and the TCP command server is running. |
| `WIFI_MGR_STATE_FAILED` (`0x03`) | A connection attempt (state was `CONNECTING`) ended in `WIFI_EVENT_STA_DISCONNECTED` - bad credentials, AP not found, or timeout. |

Credentials are persisted via `esp_wifi`'s native flash storage
(`wifi_config_t` + `WIFI_STORAGE_FLASH`), not manually through NVS calls. This has been
validated on hardware: the device auto-reconnects after a full power cycle with no BLE
interaction needed.

**Important implementation detail:** auto-reconnect only happens **once**, right after boot,
triggered by `WIFI_EVENT_STA_START` (see `wifi_manager_init()`). If the Wi-Fi connection
later drops during normal operation (AP goes out of range, router reboots, etc.),
`WIFI_EVENT_STA_DISCONNECTED` only updates the reported state (to `DISCONNECTED`, or
`FAILED` if it was still `CONNECTING`) - **it does not automatically call
`esp_wifi_connect()` again**. Recovering from a mid-session drop currently requires an
explicit `WIFI_CONNECT` (`0x31`) command from the app. See [Open Points](#open-points).

State changes are broadcast to every subscriber registered via
`wifi_manager_add_state_callback()` (up to 4 slots): currently `ble.c` (for the BLE Wi-Fi
status notification) and `command_tcp.c` (to start/stop the TCP server).

### Wi-Fi Command Protocol (TCP)

Once the device's IP address is known, the app opens a single persistent TCP connection to
the device on a fixed port, **3333** (`WIFI_COMMAND_PORT` in `Firmware/main/main.c`, also
reported in the Wi-Fi status notification's port field), and reuses the **same opcode
table** as the BLE transport for the vast majority of the logic:

- **Framing**: each message (command or status), in both directions, is prefixed with a
  2-byte little-endian length field, since TCP has no built-in message boundaries (unlike
  BLE's per-write ATT framing).
- **Server behavior**: `Firmware/components/command_tcp/command_tcp.c` runs a FreeRTOS task
  that accepts **one client connection at a time** (backlog of 1); it is started
  automatically when Wi-Fi reaches `CONNECTED` and stopped otherwise.
- **Chunk size**: `LOAD_CHUNK`/`UPDATE_STEP_CHUNK` payloads are no longer constrained by the
  BLE ATT MTU. The current server enforces a `COMMAND_TCP_MAX_MSG_LEN` of 4096 bytes per
  framed message (still opcode-chunked, not a single-shot whole-sequence transfer).
- **Low latency**: `TCP_NODELAY` is enabled on the socket to disable Nagle's algorithm,
  ensuring small real-time commands (`BRIGHTNESS`, `UPDATE_STEP_*`) are sent immediately
  rather than batched.
- **Status replies**: identical semantics to the BLE status notification (echoed opcode +
  result code, or the 8-byte Wi-Fi status payload for `WIFI_GET_STATUS`), framed the same
  way as commands and sent back on the same TCP connection.
- **Connection loss**: if the TCP connection drops, the app is expected to fall back to BLE
  automatically (see [App-Side Transport Selection](#app-side-transport-selection-not-yet-implemented))
  and may attempt to reconnect Wi-Fi in the background.

Validated end-to-end on hardware (see `doc/test_nrf_connect.md`): a raw `PLAY` command sent
over a plain TCP socket to port 3333 was correctly dispatched and executed by the device.

### OTA Firmware Update Flow

OTA is only available over the Wi-Fi/TCP command transport because the firmware image is too large for BLE. The flow mirrors the full-sequence transfer:

1. The app places the new `firmware_<version>.bin` in the device-specific `Firmware` directory, using the target version in the file name, e.g. `firmware_0.1.1.0.bin`.
2. `GET_VERSION` (`0x50`) is sent to read the currently running firmware version.
3. If the available binary version is newer, the app sends `OTA_START` (`0x40`) with the exact size of the binary, then a series of `OTA_CHUNK` (`0x41`) messages carrying the binary data.
4. `OTA_COMMIT` (`0x42`) validates the image, updates the OTA data partition pointer, and triggers an `esp_restart()`. The TCP connection is closed by the reboot.
5. On next boot the bootloader loads the new image from the selected OTA partition (`ota_0` or `ota_1`).

The image is verified by SHA-256 on the app side before the transfer begins.

## Connection & Provisioning Flow

This section describes, scenario by scenario, how BLE and Wi-Fi interact from boot to
active control, based on the actual firmware behavior described above.

### Scenario A - Fresh device, no stored Wi-Fi credentials

1. Firmware boots. `wifi_manager_init()` calls `esp_wifi_get_config()`; the stored SSID is
   empty, so no auto-connect is scheduled. Wi-Fi state stays `DISCONNECTED`.
2. BLE starts advertising as `HypnoLight`, independently of Wi-Fi state (BLE init happens
   right after Wi-Fi manager init in `main.c`, but does not depend on it).
3. The app scans, connects over BLE, and subscribes to the status characteristic (receiving
   the generic `00 00` subscribe-echo, **not** a Wi-Fi status).
4. The app sends `WIFI_GET_STATUS` (`0x33`) to learn the current state -> receives
   `33 00 00 00 00 00 <port_lo> <port_hi>` (disconnected, no IP).
5. Since disconnected, the app prompts the user for SSID/password and sends
   `WIFI_SET_CREDENTIALS` (`0x30`). The device stores the credentials via `esp_wifi` and
   immediately calls `esp_wifi_connect()`.
   - Immediate reply: `30 00` (payload accepted) or `30 02` (malformed payload - wrong
     length prefixes).
   - Shortly after, an **unsolicited** notification `33 01 ...` (`CONNECTING`) is sent.
6. Outcome:
   - **Success**: `IP_EVENT_STA_GOT_IP` fires -> unsolicited `33 02 <ip> <port>`
     (`CONNECTED`) notification, and `command_tcp` starts listening on port 3333.
   - **Failure** (bad password, AP out of range, timeout): `WIFI_EVENT_STA_DISCONNECTED`
     fires while state was `CONNECTING` -> unsolicited `33 03 00 00 00 00 <port>`
     (`FAILED`) notification. The app keeps using BLE and should let the user retry
     (re-send `WIFI_SET_CREDENTIALS` with corrected credentials, or `WIFI_CONNECT` to retry
     the same ones).

### Scenario B - Reboot with stored credentials (auto-reconnect)

1. Firmware boots. `wifi_manager_init()` finds a non-empty stored SSID and sets
   `s_auto_connect_pending = true`.
2. BLE advertising starts in parallel, independently, as in Scenario A.
3. When the Wi-Fi driver signals `WIFI_EVENT_STA_START`, `wifi_manager` automatically calls
   `esp_wifi_connect()` - **no BLE interaction required**. This is the behavior the user
   validated manually: after a power cycle, the device reconnected on its own.
4. If the app connects over BLE while this reconnection is already in progress or has
   already completed, it will **not** see the state change retroactively (BLE notifications
   only fire on state *changes*, and the subscribe-echo is unrelated to Wi-Fi - see the
   [Status Notifications](#status-notifications) note). The app must send
   `WIFI_GET_STATUS` right after subscribing to learn the current state immediately,
   instead of assuming `DISCONNECTED` and waiting for a notification that may never come
   (because the state already changed before the app subscribed).

### Scenario C - App selects a transport after BLE connects

(Design for the not-yet-implemented app-side logic; see
[App-Side Transport Selection](#app-side-transport-selection-not-yet-implemented) for full
detail.)

1. App always connects over BLE first.
2. App checks its own network connectivity (phone on Wi-Fi or not).
3. If the phone is on Wi-Fi, the app sends `WIFI_GET_STATUS`:
   - Device reports `CONNECTED` with a valid IP -> app attempts a TCP connection to that IP
     on port 3333 with a short timeout (e.g. 2 s).
     - TCP connects -> app switches to the Wi-Fi transport for subsequent commands. BLE
       stays connected but idle (still used to detect out-of-range disconnects).
     - TCP fails/times out -> app stays on BLE.
   - Device reports anything other than `CONNECTED` (or the phone is on a different
     network) -> app stays on BLE.
4. If the phone is not on Wi-Fi at all, the app does not attempt Wi-Fi and stays on BLE.

### Scenario D - Wi-Fi drops mid-session

1. The app's active TCP connection read/write fails, or the connection resets.
2. The app immediately falls back to BLE for subsequent commands (no gap in
   controllability, since BLE was kept connected and idle per Scenario C).
3. The app periodically retries the Wi-Fi path in the background (re-check
   `WIFI_GET_STATUS` + attempt a new TCP connection), per the design in
   [App-Side Transport Selection](#app-side-transport-selection-not-yet-implemented).
4. **Firmware caveat** (see the Wi-Fi Manager State Machine note above): the firmware itself
   does **not** automatically retry `esp_wifi_connect()` after a mid-session drop. If the
   drop was due to the AP itself (not just a transient RF issue), the app's periodic retry
   loop will keep failing until it explicitly sends `WIFI_CONNECT` (`0x31`) over BLE to make
   the firmware try again. This is a known gap - see [Open Points](#open-points).

### Scenario E - Explicit disconnect / re-provisioning

- The app can send `WIFI_DISCONNECT` (`0x32`) to force BLE-only operation (e.g. a
  "Forget Wi-Fi network" user action), which calls `esp_wifi_disconnect()` and stops the
  TCP server (via the `DISCONNECTED` state callback to `command_tcp`).
- To switch to a different network, the app simply sends a new `WIFI_SET_CREDENTIALS` with
  the new SSID/password; this overwrites the stored config and triggers a fresh connection
  attempt, following the same success/failure path as Scenario A step 6.

### Scenario F - Stored credentials do not work in the current context

This covers the case where the phone (and therefore the device, since they are expected to
be on the same network) is now in a different physical location/network than the one whose
SSID/password were previously provisioned and stored in flash (e.g. the device was
provisioned at home, then brought to a different location without a matching AP, or the home
AP's password changed).

1. At boot, `wifi_manager_init()` finds the previously stored SSID and schedules the
   one-shot auto-connect, exactly as in [Scenario B](#scenario-b---reboot-with-stored-credentials-auto-reconnect).
2. `esp_wifi_connect()` is attempted, but the target AP is not reachable (out of range, SSID
   does not exist here) or authentication fails (password no longer valid for that AP).
   `WIFI_EVENT_STA_DISCONNECTED` fires while the state was `CONNECTING` ->
   `wifi_manager` reports **`WIFI_MGR_STATE_FAILED`** (`0x03`), distinct from
   `DISCONNECTED` (`0x00`).
3. No further automatic retry happens (same one-shot limitation as Scenario D): the device
   stays in `FAILED` state, BLE keeps advertising, and the TCP server stays stopped.
4. When the app connects over BLE and sends `WIFI_GET_STATUS`, it receives
   `33 03 00 00 00 00 <port_lo> <port_hi>` - state `FAILED`, no IP.
5. **`FAILED` (credentials exist but do not work here) is the app's signal to prompt for new
   credentials**, as opposed to `DISCONNECTED` (never provisioned, or explicitly
   disconnected), which is a more neutral "not currently on Wi-Fi" state. The app should:
   - Offer to re-provision, optionally pre-filling the SSID field with the network the phone
     itself is currently associated with (obtainable via platform connectivity APIs), while
     still requiring the user to type the password (the OS never exposes a saved Wi-Fi
     password to a third-party app).
   - Send a new `WIFI_SET_CREDENTIALS` with the corrected SSID/password, which overwrites the
     stored config and retries the connection, following the same success/failure path as
     Scenario A step 6.
6. Sending `WIFI_CONNECT` (`0x31`) instead, without changing the credentials, is **not**
   useful here: it would simply reattempt the same already-failing SSID/password. That
   opcode is only meaningful to recover from a transient failure on the *same, still-valid*
   network (see [Scenario D](#scenario-d---wi-fi-drops-mid-session)), not to fix wrong
   credentials.

## App-Side Transport Selection (not yet implemented)

The app selects a transport dynamically, using an internal abstraction that both a BLE and a
Wi-Fi implementation satisfy, mirroring the existing `IBleService` interface
(`MorpheusHypno/MPHEditor/Services/IBleService.cs`) so that view models remain
transport-agnostic.

1. **On connect:** see [Scenario C](#scenario-c---app-selects-a-transport-after-ble-connects)
   above.
2. **During a session:** see
   [Scenario D](#scenario-d---wi-fi-drops-mid-session) above. Additionally, if the phone's
   own network connectivity changes (e.g. Wi-Fi turned off), the app re-evaluates and falls
   back to BLE immediately via the `Connectivity.ConnectivityChanged` event (.NET MAUI
   `Connectivity` API).
3. **Transport-agnostic consumers:** `EditViewModel` / `SequencePlayerService` and other
   consumers keep depending on the existing service interface; a new implementation (or a
   thin router that picks between the BLE and Wi-Fi implementations) is injected instead of
   `BleService` directly.

## Security Considerations

- Wi-Fi opens the command port to any device on the same local network, unlike BLE which is
  limited by physical proximity. A lightweight shared-secret/token check (e.g. a token
  derived from the BLE-provisioned pairing, sent as part of the TCP handshake) should be
  considered before shipping this beyond prototype use.
- Wi-Fi credentials are stored via `esp_wifi`'s flash storage in plaintext by default; if
  this is a concern, NVS encryption (already supported by ESP-IDF) should be enabled.

## Open Points

- **No automatic reconnect after a mid-session Wi-Fi drop** (see Scenario D): only the
  one-shot boot-time auto-connect exists today. A retry/backoff policy inside
  `wifi_manager` (e.g. re-triggering `esp_wifi_connect()` a few times after
  `WIFI_EVENT_STA_DISCONNECTED`, with exponential backoff) would remove the need for the
  app to explicitly send `WIFI_CONNECT` to recover.
- No TCP authentication/token yet (see Security Considerations).
- No NVS encryption enabled yet for stored Wi-Fi credentials.
- Whether the device should stop BLE advertising once Wi-Fi is the active transport, to
  save power, or keep advertising for fallback responsiveness (current recommendation:
  keep BLE advertising/connected at all times, since it is also the provisioning and
  failure-recovery channel).
- App-side transport selection/fallback logic (this whole section) is a design only - not
  yet implemented in MPHEditor.
