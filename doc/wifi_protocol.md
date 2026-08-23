# Morpheus HypnoLight Wi-Fi Transport & BLE/Wi-Fi Fallback — Design Document

## Overview

This document describes how Wi-Fi is added as a second transport for controlling the Morpheus
HypnoLight device, alongside the existing BLE transport described in
[`ble_protocol.md`](ble_protocol.md). The goal is to reduce command latency (in particular for
real-time parameter updates such as brightness and live step edits) by using a local Wi-Fi
connection when available, while keeping BLE as the primary discovery/provisioning channel and
as an automatic fallback when Wi-Fi is not usable.

**Non-goals for this iteration:**

- iOS support is not targeted, so Bonjour/mDNS entitlement concerns on iOS are out of scope.
- Over-the-air (OTA) firmware updates are a separate topic and not covered here.
- Cloud/remote control (outside the local network) is out of scope; only local-network control is
  addressed.

## Design Goals

- Keep the existing BLE command protocol (opcodes, framing) unchanged and fully functional as a
  fallback.
- Reuse the existing transport-agnostic command dispatch logic in the firmware
  (`mhl_process_command` in `Firmware/components/ble/ble.c`) for both transports, to avoid
  duplicating command parsing/validation logic.
- Provision Wi-Fi credentials over BLE, since the device has no user interface of its own.
- Let the app automatically choose the best available transport, favoring Wi-Fi for latency,
  without requiring manual user intervention on every connection.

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

- The firmware's command dispatch function currently takes a raw byte buffer and a BLE connection
  handle (used only to route the status notification back). This should be refactored so the
  connection/reply mechanism is passed as an abstract "reply sink" (function pointer or small
  struct), allowing the same dispatch code to reply either via a BLE notification or a TCP socket
  write.
- The Wi-Fi transport adds a TCP server task on the ESP32 that accepts a single client connection,
  reads framed command messages, and writes framed status replies, reusing the same opcode
  semantics as BLE (see [Wi-Fi Command Protocol](#wi-fi-command-protocol)).
- BLE remains always-on for provisioning and fallback control. Once Wi-Fi is connected and
  the app has switched to the Wi-Fi transport, BLE command traffic is idle, minimizing radio
  coexistence contention on the ESP32 (Wi-Fi and BLE share the same 2.4 GHz radio via a
  time-division scheduler; heavy simultaneous traffic on both would degrade both links).

## Wi-Fi Provisioning over BLE

Since the device cannot display a configuration UI, Wi-Fi credentials are sent by the app over the
existing BLE command characteristic. The provisioning opcodes (`0x30`-`0x33`) and the Wi-Fi status
notification format are defined in [`ble_protocol.md`](ble_protocol.md#wi-fi-status-notification)
alongside the rest of the BLE wire protocol, since they are BLE messages like any other command.

The app uses the `WIFI_GET_STATUS` / Wi-Fi status notification to learn the device's IP address
directly over BLE, **without needing mDNS/network discovery**, since iOS support (where Bonjour
entitlements would matter) is not targeted and this approach is simpler and more robust than
network-level discovery on a network the phone may not fully trust yet.

### Provisioning Flow

1. App connects to the device over BLE (as today).
2. If Wi-Fi credentials are not yet known to the device (first-time setup), the app prompts the
   user for SSID/password and sends `WIFI_SET_CREDENTIALS`.
3. The device stores the credentials in NVS and attempts to connect, emitting
   `WIFI_STATE=connecting`.
4. On success, the device starts the TCP command server and notifies `WIFI_STATE=connected` with
   its IPv4 address and port.
5. On failure, the device notifies `WIFI_STATE=failed`; the app keeps using BLE and may retry or
   let the user re-enter credentials.
6. On subsequent app launches, the device auto-reconnects to Wi-Fi at boot using stored
   credentials (no BLE round-trip needed), and the app can send `WIFI_GET_STATUS` right after BLE
   connects to learn the current IP quickly instead of waiting for a possible reconnect cycle.

## Wi-Fi Command Protocol

Once the device's IP address is known, the app opens a single persistent TCP connection to the
device on a fixed port, **3333** (`WIFI_COMMAND_PORT` in `Firmware/main/main.c`, also reported in
the Wi-Fi status notification's port field), and reuses the **same opcode table** as
`ble_protocol.md` (`PLAY`, `PAUSE`,
`SEEK`, `BRIGHTNESS`, `SET_MODE`, `LOAD_START/CHUNK/COMMIT`, `UPDATE_STEP_START/CHUNK/COMMIT`) for
the vast majority of the logic:

- **Framing**: each message (command or status) is prefixed with a 2-byte little-endian length
  field, since TCP has no built-in message boundaries (unlike BLE's per-write ATT framing).
- **Chunk size**: `LOAD_CHUNK`/`UPDATE_STEP_CHUNK` payloads are no longer constrained by the BLE
  ATT MTU; the app may use much larger chunks (up to the TCP segment size, e.g. ~1400 bytes),
  drastically reducing the number of round-trips for full-sequence transfers.
- **Low latency**: `TCP_NODELAY` is enabled on the socket (both device and app sides) to disable
  Nagle's algorithm, ensuring small real-time commands (`BRIGHTNESS`, `UPDATE_STEP_*`) are sent
  immediately rather than batched, which is the main latency source we are trying to eliminate.
- **Status replies**: identical semantics to the BLE status notification (echoed opcode + result
  code), just framed the same way as commands and sent back on the same TCP connection instead of
  a GATT notification.
- **Connection loss**: if the TCP connection drops, the app falls back to BLE automatically (see
  [Transport Selection and Fallback](#transport-selection-and-fallback)) and may attempt to
  silently reconnect Wi-Fi in the background.

## Transport Selection and Fallback

The app selects a transport dynamically, using an internal abstraction that both a BLE and a
Wi-Fi implementation satisfy, mirroring the existing `IBleService` interface
(`MorpheusHypno/MPHEditor/Services/IBleService.cs`) so that view models remain transport-agnostic.

1. **On connect:**
   - Always connect BLE first (needed for discovery/provisioning and as the control channel of
     last resort).
   - Check the phone's network connectivity (`Connectivity.NetworkAccess == ConnectionProfiles
     Wi-Fi`, via .NET MAUI `Connectivity` API).
   - If the phone is on Wi-Fi, request `WIFI_GET_STATUS` over BLE.
     - If the device reports `connected` with a valid IP, attempt to open the TCP connection with
       a short timeout (e.g. 2 s).
     - If the TCP connection succeeds, switch the active transport to Wi-Fi. BLE remains connected
       but idle for commands (still used to detect physical disconnection/out-of-range and for
       future provisioning changes).
     - If the device is not yet connected to Wi-Fi, is on a different network than the phone, or
       the TCP connection attempt fails/times out, remain on BLE.
   - If the phone is not on Wi-Fi (mobile data only, or no network), remain on BLE without
     attempting Wi-Fi at all.
2. **During a session:**
   - If the active Wi-Fi transport's TCP connection drops or a write fails, the app immediately
     falls back to BLE for subsequent commands and periodically (e.g. every 10–30 s) retries the
     Wi-Fi path in the background using the same check as above.
   - If the phone's network connectivity changes (e.g. Wi-Fi turned off), the app re-evaluates and
     falls back to BLE immediately via the `Connectivity.ConnectivityChanged` event.
3. **Transport-agnostic consumers:** `EditViewModel` / `SequencePlayerService` and other consumers
   keep depending on the existing service interface; a new implementation (or a thin router that
   picks between the BLE and Wi-Fi implementations) is injected instead of `BleService` directly.

## Security Considerations

- Wi-Fi opens the command port to any device on the same local network, unlike BLE which is
  limited by physical proximity. A lightweight shared-secret/token check (e.g. a token derived
  from the BLE-provisioned pairing, sent as part of the TCP handshake) should be considered before
  shipping this beyond prototype use.
- Wi-Fi credentials are stored in NVS in plaintext by default; if this is a concern, NVS
  encryption (already supported by ESP-IDF) should be enabled.

## Open Points

- Whether Wi-Fi status notifications reuse the existing BLE status characteristic or need a
  dedicated characteristic to avoid ambiguity with command status replies.
- Retry/backoff policy for background Wi-Fi reconnection attempts.
- Whether the device should stop advertising BLE once Wi-Fi is the active transport, to save
  power, or keep advertising for fallback responsiveness (current recommendation: keep BLE
  advertising/connected at all times, since it is also the provisioning and failure-recovery
  channel).
- NVS encryption for stored Wi-Fi credentials (see Security Considerations).
