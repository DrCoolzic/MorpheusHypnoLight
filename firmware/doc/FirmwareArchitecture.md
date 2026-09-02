# Firmware Architecture

## Overview

The Morpheus HypnoLight firmware is an [ESP-IDF](https://docs.espressif.com/projects/esp-idf/en/latest/esp32s3/index.html) project located in the `Firmware/` directory of the repository. It is structured as a set of ESP-IDF components, each responsible for a distinct part of the device behavior.

The firmware implements two main operating modes described in the product specification:

- **Player Mode**: the `sequence` component advances stored steps and sends parameters to the `led_engine`.
- **Editor Mode**: commands from the BLE/Wi-Fi command layer (`command_dispatch`) or local controls write parameters directly into the `led_engine`.

Both modes share the same `led_engine` signal generation pipeline, which contains per oscillator a frequency modulator, a brightness modulator, and an oscillator.

Alongside LED playback, the firmware also manages the prototype's active cooling: `fan_control`,
`temp_sensor`, and `thermal_control` read the LED plate temperature and drive the fan speed (and,
as a last-resort safety measure, the LED global brightness) automatically.

## Repository Layout

```text
Firmware/
├── CMakeLists.txt          # Project declaration
├── sdkconfig               # Generated menuconfig, committed to git
├── sdkconfig.defaults      # Optional baseline configuration
├── main/                   # Application entry point
│   ├── CMakeLists.txt
│   └── main.c              # app_main(): initialization, console commands
├── doc/                    # This document and related design notes
├── sequences/              # JSON sequence sources (see scripts/generate_sequence.py)
├── scripts/                # Sequence generation / BLE transfer helper scripts
└── components/             # Application components
    ├── oscillator/         # Software oscillator engine (LUT + DDS)
    ├── modulator/          # Generic static/linear/LFO value generator
    ├── led_control/        # Fixed LEDC channel output
    ├── led_engine/         # Per-oscillator control chain
    ├── sequence/           # Sequence engine (steps, playback)
    ├── fan_control/        # LEDC PWM fan speed + PCNT tachometer readout
    ├── temp_sensor/        # ADC1-backed TMP36 temperature readout
    ├── thermal_control/    # Automatic fan/brightness thermal protection loop
    ├── ble/                # NimBLE GATT peripheral (command transport)
    ├── wifi_manager/       # Wi-Fi STA provisioning and connection state machine
    ├── command_tcp/        # Wi-Fi TCP command server (same opcode dispatch as BLE)
    ├── command_dispatch/   # Transport-agnostic opcode parsing/execution core
    └── ota_manager/        # Firmware OTA update over the command transport
```

## Components

### `oscillator`

Responsible for generating the five low-frequency signals that drive the four peripheral banks (PB1..PB4) and the central group (CG).

- **Waveforms**: sine, square, triangle, custom.
  - **Sine** and **custom** are pre-computed into a 64-sample LUT when static parameters change.
  - **Square** and **triangle** are generated directly from the phase accumulator and duty cycle each tick.
- **Static parameters per oscillator**: waveform and phase. They are applied at a sequence-step boundary through `oscillator_set_static()`; sine and custom rebuild the LUT, while square and triangle only store the new waveform and phase.
- **Dynamic parameters per oscillator**: frequency and duty cycle. Both are updated on the fly through `oscillator_set_frequency()` and `oscillator_set_duty_cycle()` without rebuilding any LUT.
- **Output**: normalized instantaneous waveform values `osc_values[5]` in the range `[0.0, 1.0]`. At 0 Hz, an oscillator returns a constant `1.0` regardless of waveform, phase, or duty cycle.
- **Implementation**: Direct Digital Synthesis (DDS) phase accumulator updated by `oscillator_tick()` at 1 kHz. Sine and custom use a 64-sample LUT; square and triangle are computed from phase and duty. The component is independent of LEDC and brightness control.
- **Public API**:
  - `esp_err_t oscillator_init(void)`
  - `esp_err_t oscillator_set_static(uint8_t oscillator_id, const oscillator_static_config_t *config)`
  - `esp_err_t oscillator_set_frequency(uint8_t oscillator_id, float frequency_hz)`
  - `esp_err_t oscillator_set_duty_cycle(uint8_t oscillator_id, float duty_cycle)`
  - `esp_err_t oscillator_tick(float osc_values[OSCILLATOR_COUNT])`

### `led_control`

Converts the normalized oscillator waveform and current brightness into the duty cycle written to the five fixed LEDC hardware channels, applying a gamma correction so that brightness ramps appear perceptually linear. It does not evaluate step timing, interpolation, or LFOs.

- **PB1–PB4**: LEDC channels 0–3 at a common carrier frequency and 10-bit resolution. Each channel controls the two LED sub-groups in its peripheral bank.
- **CG**: LEDC channel 4, using the same configuration as the peripheral banks.
- **Fixed mapping**: API oscillator IDs 0–3 map to PB1–PB4 / LEDC channels 0–3; ID 4 maps to CG / LEDC channel 4.
- **Duty calculation**: `final_duty = osc_value × clamp(global_brightness × gamma(current_brightness) + low_end_lift(current_brightness))`, where `gamma` applies a perceptual correction and `low_end_lift` adds a small, saturating offset so the LED turn-on threshold stays around the same brightness value regardless of the global dimmer setting. All inputs are normalized to `[0.0, 1.0]`, and out-of-range values are clamped; invalid oscillator IDs and non-finite input values return an error.
- **LED off condition**: a `current_brightness` of `0.0` turns the oscillator off regardless of waveform, frequency, phase, or duty cycle.
- **Global brightness multiplier**: configurable at runtime through `led_control_set_global_brightness()` (default `LED_CONTROL_DEFAULT_GLOBAL_BRIGHTNESS` = 1.0, no attenuation). A single setting scales the overall lamp brightness. In practice, `app_main()` no longer calls this directly: the initial value (0.8, to limit eye strain) and every subsequent `bright` console/BLE command go through `thermal_control_set_user_brightness()` (see below), which applies this value as the *baseline* brightness and layers a thermal safety factor on top of it.
- **Public API**:
  - `esp_err_t led_control_init(void)`
  - `esp_err_t led_control_update(uint8_t oscillator_id, float osc_value, float current_brightness)`
  - `esp_err_t led_control_set_global_brightness(float brightness)`
  - `float led_control_get_global_brightness(void)`
  - `esp_err_t led_control_all_off(void)`

### `sequence`

Step sequencer / playback engine. The realtime parameter evaluation previously implemented here has moved to the `led_engine` component. `sequence` now focuses on storing and advancing steps, then dispatching per-oscillator modulator configurations to `led_engine`.

- **Player mode** (`SEQUENCE_MODE_PLAYER`): reads a stored sequence and advances from step to step. Each step carries a duration and, per oscillator, a static waveform configuration plus modulator settings for frequency, brightness, and duty cycle. Pausing turns the LEDs off.
- **Editor mode** (`SEQUENCE_MODE_EDITOR`): pausing freezes the current LED state instead of turning it off, so a remote step editor can preview changes without interrupting the visual output. The mode is set with `sequence_set_mode()` and is exposed over BLE/Wi-Fi via the `SET_MODE` opcode (see [`command_dispatch`](#command_dispatch)).
- **Playback control**: play, pause, stop, and absolute-position seek are implemented (`sequence_play/pause/stop/seek`). An internal `esp_timer` drives `sequence_tick()` every `SEQUENCE_STEP_TICK_PERIOD_MS` to advance the current step and dispatch modulator configuration changes at step boundaries.
- **Sequence loading**: `sequence_load()` accepts an in-memory array of `sequence_step_t`. `sequence_load_compact()` / `sequence_decode_compact()` decode the compact binary wire format used for full-sequence and single-step transfers over BLE/Wi-Fi (see `Firmware/scripts/generate_sequence.py` for the JSON-to-compact-binary authoring pipeline and `doc/communication_protocol.md` for the transfer opcodes). `sequence_replace_step()` atomically swaps one step, re-applying its modulators immediately if it is the step currently playing.
- **Public data types**:
  - `sequence_step_t` with `duration_ms` and per-oscillator `sequence_oscillator_step_t`
  - `sequence_oscillator_step_t` with `oscillator_static_config_t` and `modulator_config_t` for `frequency_modulator`, `brightness_modulator`, and `duty_modulator`
- **Public API**:
  - `esp_err_t sequence_init(void)`
  - `esp_err_t sequence_load(const sequence_step_t *steps, uint32_t step_count)`
  - `esp_err_t sequence_load_compact(const uint8_t *data, size_t data_length)`
  - `esp_err_t sequence_decode_compact(const uint8_t *data, size_t data_length, sequence_step_t *steps, uint32_t steps_capacity, uint32_t *step_count)`
  - `esp_err_t sequence_replace_step(uint32_t step_index, const sequence_step_t *step)`
  - `esp_err_t sequence_play(void)` / `sequence_pause(void)` / `sequence_stop(void)`
  - `void sequence_set_mode(sequence_mode_t mode)`
  - `esp_err_t sequence_seek(uint32_t position_ms)`
  - `bool sequence_is_playing(void)`
  - `uint32_t sequence_get_current_step(void)` / `sequence_get_step_count(void)` / `sequence_get_elapsed_ms(void)` / `sequence_get_total_elapsed_ms(void)`

### `modulator`

Generic time-varying value generator used by `led_engine` for frequency and brightness. It supports three modes: `static`, `linear`, and `lfo`. The LFO has no LUT and supports sine (or a triangle approximation) and square with a fixed 50% duty cycle.

```c
/** @brief Modulator operating modes. */
typedef enum {
  MODULATOR_MODE_STATIC,
  MODULATOR_MODE_LINEAR,
  MODULATOR_MODE_LFO,
} modulator_mode_t;

/** @brief LFO waveforms supported by the modulator. */
typedef enum {
  MODULATOR_LFO_WAVEFORM_SINE,
  MODULATOR_LFO_WAVEFORM_SQUARE,
} modulator_lfo_waveform_t;

/** @brief Static mode configuration: a constant value. */
typedef struct {
  float value;
} modulator_static_config_t;

/** @brief Linear mode configuration: ramp from start to end over a duration. */
typedef struct {
  float start_value;
  float end_value;
  uint32_t duration_ms;
} modulator_linear_config_t;

/** @brief LFO mode configuration. */
typedef struct {
  modulator_lfo_waveform_t waveform;
  float frequency_hz;
  float low;
  float high;
} modulator_lfo_config_t;

/** @brief Complete modulator configuration. */
typedef struct {
  modulator_mode_t mode;
  modulator_static_config_t static_config;
  modulator_linear_config_t linear_config;
  modulator_lfo_config_t lfo_config;
} modulator_config_t;

/** @brief Modulator runtime state. */
typedef struct {
  modulator_config_t config;
  float current_value;
  float start_value;
  uint32_t elapsed_ms;
  float lfo_phase;
} modulator_state_t;

/** @brief Initialize a modulator to static zero. */
esp_err_t modulator_init(modulator_state_t *state);

/** @brief Apply a new configuration and capture internal start state. */
esp_err_t modulator_set_config(modulator_state_t *state, const modulator_config_t *config);

/** @brief Compute the next value after delta_time_ms. */
esp_err_t modulator_evaluate(modulator_state_t *state, float delta_time_ms, float *value);
```

### `led_engine`

Encapsulates the per-oscillator signal chain: a frequency modulator, a brightness modulator, and an oscillator. It receives parameter updates from `sequence` in Player mode or directly from the BLE/Wi-Fi command layer / local controls in Editor mode, then drives `led_control`.

- **Per oscillator**:
  - `frequency_modulator`: instance of the `modulator` component. Output is in Hz and forwarded to `oscillator_set_frequency()`.
  - `brightness_modulator`: instance of the `modulator` component. Output is normalized `[0.0, 1.0]` and forwarded to `led_control_update()` as `current_brightness`; `led_control` treats it as a perceptual brightness value and applies a gamma correction.
  - `duty_modulator`: instance of the `modulator` component. Output is normalized `[0.0, 1.0]` and forwarded to `oscillator_set_duty_cycle()`.
  - `oscillator`: generates the waveform from `oscillator_static_config_t`, the current frequency, and the current duty cycle.
- **Evaluation**: at each 1 kHz tick the engine evaluates the frequency, brightness, and duty modulators, applies them through `oscillator_set_frequency()` and `oscillator_set_duty_cycle()`, then calls `oscillator_tick()`, and passes `osc_value` and `brightness` to `led_control_update()`.
- **Public API**:
  - `esp_err_t led_engine_init(void)`
  - `esp_err_t led_engine_set_static(uint8_t oscillator_id, const oscillator_static_config_t *config)`
  - `esp_err_t led_engine_set_frequency(uint8_t oscillator_id, float frequency_hz)`
  - `esp_err_t led_engine_set_brightness(uint8_t oscillator_id, float brightness)`
  - `esp_err_t led_engine_set_duty_cycle(uint8_t oscillator_id, float duty_cycle)`
  - `esp_err_t led_engine_linear_frequency(uint8_t oscillator_id, float start_value, float end_value, uint32_t duration_ms)`
  - `esp_err_t led_engine_linear_brightness(uint8_t oscillator_id, float start_value, float end_value, uint32_t duration_ms)`
  - `esp_err_t led_engine_linear_duty_cycle(uint8_t oscillator_id, float start_value, float end_value, uint32_t duration_ms)`
  - `esp_err_t led_engine_set_frequency_modulator(uint8_t oscillator_id, const modulator_config_t *config)`
  - `esp_err_t led_engine_set_brightness_modulator(uint8_t oscillator_id, const modulator_config_t *config)`
  - `esp_err_t led_engine_set_duty_cycle_modulator(uint8_t oscillator_id, const modulator_config_t *config)`
  - `esp_err_t led_engine_tick(void)`
  - `esp_err_t led_engine_all_off(void)`

### `fan_control`

PWM speed control and tachometer-based RPM measurement for the prototype's cooling fan (a
standard 4-wire PC-style fan).

- **PWM output**: dedicated LEDC timer/channel (`LEDC_TIMER_1` / `LEDC_CHANNEL_5`) on `GPIO18`, 25 kHz carrier, 10-bit resolution — the frequency expected by 4-wire PC fans.
- **Tachometer input**: a PCNT (pulse counter) unit on `GPIO17` counts tachometer edges in hardware, independently of the CPU. An internal pull-up is enabled on the GPIO, since the tachometer output is open-collector. A 1 s periodic `esp_timer` reads and clears the count once per second and converts it to RPM using `FAN_CONTROL_TACHO_PULSES_PER_REV` (2, typical for PC fans).
- **Public API**:
  - `esp_err_t fan_control_init(void)`
  - `esp_err_t fan_control_set_speed(float duty)` (normalized `[0.0, 1.0]`)
  - `uint32_t fan_control_get_rpm(void)`

### `temp_sensor`

ADC1-backed readout of a TMP36 analog temperature sensor glued (via thermal pads) to the
aluminum LED plate, on the side opposite the star-PCB power LEDs.

- **ADC channel**: `ADC_UNIT_1` / `ADC_CHANNEL_7` (`GPIO8`). ADC1 was chosen deliberately over ADC2 (which would have been `GPIO16`) because the ESP32-S3, like the original ESP32, shares ADC2 with the Wi-Fi driver — ADC2 readings become unreliable while Wi-Fi is active, which this firmware requires.
- **Conversion**: 16 raw samples are averaged, converted to a calibrated millivolt reading via `adc_cali_curve_fitting` (falling back to a linear estimate if calibration is unavailable), then converted to Celsius using the TMP36 transfer function: `temperature_c = (millivolts - 500) / 10`.
- **Public API**:
  - `esp_err_t temp_sensor_init(void)`
  - `esp_err_t temp_sensor_read_celsius(float *temperature_c)`

### `thermal_control`

Automatic protection loop tying the TMP36 reading to the fan speed and, as a last-resort safety
measure, the LED global brightness. This is the normal operating mode of the device — automatic
mode is enabled by default so the app does not need to manage cooling explicitly.

- **Sampling**: a 2 s periodic `esp_timer` reads `temp_sensor_read_celsius()` and, while automatic mode is enabled, recomputes the fan duty and brightness safety factor.
- **Fan curve**, derived from bench testing (all LEDs at maximum brightness for ~10 minutes reached ~50 degC on the plate; the Noctua fan is inaudible below 50% duty, barely audible at 70%):
  - Below 32 degC: fan off.
  - 32-55 degC: fan duty ramps linearly from 0% to 100%.
  - 55-65 degC: fan stays at 100% duty.
- **Brightness safety margin**: above 65 degC, the fan stays at 100% duty and the LED global brightness is progressively reduced (factor 1.0 down to 0.3 by 80 degC). This upper range has not been empirically validated yet; the thresholds are conservative placeholders (see the macros at the top of `thermal_control.c`) pending longer-duration thermal testing.
- **Manual override**: a manual fan speed command (`fan_control_set_speed` invoked via the `fanspeed <percent>` console command or equivalent) disables automatic mode. `thermal_control_set_auto(true)` (or the `fanspeed auto` console command) re-enables it. Manual brightness changes do *not* disable automatic mode: `thermal_control_set_user_brightness()` treats its argument as the desired baseline and keeps applying the current thermal safety factor on top of it.
- **Public API**:
  - `esp_err_t thermal_control_init(void)`
  - `esp_err_t thermal_control_set_auto(bool enabled)` / `bool thermal_control_is_auto(void)`
  - `esp_err_t thermal_control_set_user_brightness(float brightness)`
  - `float thermal_control_get_last_temperature_c(void)`

### `ble`

NimBLE GATT peripheral implementing the command transport described in
`doc/communication_protocol.md`.

- Advertises as `HypnoLight` with one custom service exposing a write-only command
  characteristic and a notify/read status characteristic.
- Forwards every command write to `command_dispatch_process()`, passing the NimBLE connection
  handle as the opaque reply context and a notify-based callback as the reply function.
- Reports a connection-state change (connect/disconnect) through an application-supplied
  callback (`ble_set_connection_callback()`), used by `main.c` to stop/restart the idle
  "advertising blink" pattern.
- **Public API**:
  - `esp_err_t ble_init(void)`
  - `void ble_set_connection_callback(ble_connection_cb_t cb)`

### `wifi_manager`

Owns the ESP-IDF Wi-Fi station driver lifecycle and broadcasts connection state changes to any
number of subscribers.

- **State machine**: `DISCONNECTED` / `CONNECTING` / `CONNECTED` / `FAILED` (`wifi_mgr_state_t`), matching the values used in the BLE Wi-Fi status notification payload.
- **Credential storage**: via `esp_wifi`'s native flash storage, not manual NVS calls. Auto-reconnect is attempted once at boot if credentials are already stored (`WIFI_EVENT_STA_START`); a mid-session drop does **not** automatically retry (see `doc/communication_protocol.md` Open Points).
- **Subscribers**: up to 4 registered callbacks; currently `ble.c` (Wi-Fi status notifications) and `command_tcp.c` (start/stop the TCP server on connect/disconnect).
- **Public API**:
  - `esp_err_t wifi_manager_init(uint16_t command_port)`
  - `esp_err_t wifi_manager_add_state_callback(wifi_mgr_state_cb_t cb)`
  - `esp_err_t wifi_manager_set_credentials(...)` / `wifi_manager_connect(void)` / `wifi_manager_disconnect(void)`
  - `void wifi_manager_get_status(wifi_mgr_status_t *out)`

### `command_tcp`

Wi-Fi TCP command server, reusing the exact same opcode dispatch core as BLE.

- Runs a FreeRTOS task accepting one client connection at a time on a fixed port (`WIFI_COMMAND_PORT` = 3333, defined in `main.c`), automatically started/stopped as Wi-Fi reaches/leaves the `CONNECTED` state (via `wifi_manager_add_state_callback()`).
- **Framing**: each message (command or status), in both directions, is prefixed with a 2-byte little-endian length field (TCP has no built-in message boundaries, unlike BLE's per-write ATT framing).
- `TCP_NODELAY` is enabled so small real-time commands are not delayed by Nagle's algorithm.
- **Public API**:
  - `esp_err_t command_tcp_init(void)`

### `command_dispatch`

Transport-agnostic opcode parsing and execution core shared by `ble` and `command_tcp`.

- `command_dispatch_process(reply_ctx, reply_fn, data, len)` decodes the first byte as an opcode and executes the corresponding action (`PLAY`/`PAUSE`/`SEEK`/`BRIGHTNESS`/`SET_MODE`, sequence load/update transfers, Wi-Fi provisioning, OTA transfer, `GET_VERSION`, `GET_THERMAL_STATUS`, ...), then calls `reply_fn` with a status payload. See `doc/communication_protocol.md` for the full opcode table and wire format.
- Fully transport-agnostic: `reply_ctx` is an opaque pointer supplied by the caller (a NimBLE connection handle for `ble.c`, a TCP socket file descriptor for `command_tcp.c`).
- **Public API**:
  - `void command_dispatch_process(void *reply_ctx, command_dispatch_reply_fn_t reply, const uint8_t *data, uint16_t len)`
  - `const char *mhl_get_version_str(void)`

### `ota_manager`

Firmware OTA update manager, receiving a complete firmware image over the command transport
(Wi-Fi/TCP only — too large for BLE) and writing it to the next OTA app partition via ESP-IDF's
`app_update` component.

- **Public API**:
  - `esp_err_t ota_manager_init(void)`
  - `esp_err_t ota_manager_start(uint32_t total_size)`
  - `esp_err_t ota_manager_write(uint32_t offset, const uint8_t *data, size_t len)`
  - `esp_err_t ota_manager_commit(void)` (does not return on success: validates the image, switches the boot partition, and calls `esp_restart()`)

## Data Flow

The `led_engine` pipeline is shared by both Player and Editor modes. `sequence` (Player mode) and direct commands (Editor mode) both feed the same engine; the engine evaluates the frequency and brightness modulators, drives the oscillator, and writes the final duty cycle through `led_control`.

```mermaid
flowchart LR
    subgraph Sources
        RT([Realtime / Editor])
        SEQ([Sequence / Player])
    end

    RT -->|set parameters| CTRL
    SEQ -->|step parameters| CTRL

    subgraph CTRL[led_engine per oscillator]
        direction TB
        FM[frequency_modulator<br/>static / linear / lfo]
        BM[brightness_modulator<br/>static / linear / lfo]
        DM[duty_modulator<br/>static / linear / lfo]
        OSC[oscillator<br/>waveform, phase]
    end

    FM -- frequency_hz --> OSC
    DM -- duty_cycle --> OSC
    OSC -- osc_value --> LED
    BM -- brightness --> LED

    subgraph LED[led_control]
        direction TB
        PWM[LEDC PWM 1 kHz]
        DRV[AL8860 driver]
    end

    LED -->|PWM| LEDS[LED banks PB1..PB4 / CG]

    subgraph THERM[thermal_control, every 2 s]
        direction TB
        TS[temp_sensor<br/>TMP36 on ADC1]
        FC[fan_control<br/>PWM + tachometer]
    end

    TS -- temperature_c --> THERM
    THERM -- fan_duty --> FC
    THERM -- brightness_safety_factor --> LED
```

## Runtime Architecture (FreeRTOS)

ESP-IDF includes FreeRTOS as the default real-time kernel. The firmware does not require a different RTOS such as Zephyr; FreeRTOS is sufficient for all timing, peripheral, and communication needs.

Actual FreeRTOS tasks and timers, as implemented:

|Task / Timer|Period|Responsibility|
|------------|------|--------------|
|`led_engine_tick` (`esp_timer`)|1 ms (1 kHz)|Call `led_engine_tick()` to evaluate frequency, brightness, and duty modulators, apply `oscillator_set_frequency()` / `oscillator_set_duty_cycle()`, advance the oscillator, and pass each waveform value and effective brightness to `led_control`.|
|`sequence` internal timer (`esp_timer`)|100 ms (`SEQUENCE_STEP_TICK_PERIOD_MS`)|Advance the current step's elapsed time and dispatch the next step's static/modulator configuration to `led_engine` at step boundaries.|
|`fan_rpm_sample` (`esp_timer`, in `fan_control`)|1 s|Read and clear the PCNT tachometer count, convert it to RPM.|
|`thermal_control` sampling timer (`esp_timer`)|2 s|Read `temp_sensor_read_celsius()` and, while automatic mode is enabled, drive `fan_control_set_speed()` and the LED brightness safety factor.|
|NimBLE host task (`ble`)|event-driven|Handle GATT connection/write events; forwards command writes to `command_dispatch_process()`.|
|`command_tcp` server task|event-driven (blocking `accept`/`recv`)|Accept one Wi-Fi TCP client at a time and forward framed messages to `command_dispatch_process()`.|
|Console REPL task (`esp_console`)|event-driven (blocking UART read)|Parse and execute interactive serial commands (see [Console Commands](#console-commands)).|

**Inter-task communication:**

- `led_engine` protects its per-oscillator modulator configuration with a critical section. Modulator evaluation, frequency publication to `oscillator`, oscillator ticking, and LED output updates happen sequentially in the 1 kHz timer callback.
- `led_control` protects the global brightness multiplier with a critical section; the final output is scaled in `led_control_update()`.
- `fan_control` and `thermal_control` protect their shared state (last RPM/temperature reading, automatic mode flag, baseline brightness) with critical sections (`portMUX_TYPE`), since they are written from a timer callback and read from console/BLE/Wi-Fi command handlers running in different task contexts.
- `command_dispatch_process()` is called synchronously from whichever transport received the message (NimBLE host task or the `command_tcp` server task) and directly calls into `sequence`, `led_control`, `fan_control`, `thermal_control`, `wifi_manager`, and `ota_manager` — there is no intermediate command queue. The underlying sequence/step transfer state is not re-entrant, so only one transport should actively drive a transfer at a time.

## Build, Flash and Monitor

All commands are run from the `Firmware/` directory.

```bash
idf.py set-target esp32s3
idf.py build
idf.py -p PORT flash
idf.py -p PORT monitor
```

For Visual Studio Code, use the ESP-IDF extension commands:

- **ESP-IDF: Build your Project**
- **ESP-IDF: Flash your Project**
- **ESP-IDF: Monitor your Device**

> **Important:** Always use the **`UART`** USB port of the DevKitC-1 for flashing and monitoring. See [SoftwareSetup.md](SoftwareSetup.md) for the full environment setup.

## Important `sdkconfig` Settings

The following ESP-IDF configuration options are important for the project. They are typically set via `idf.py menuconfig` and committed in `sdkconfig`:

- **LEDC**: 5 channels (`LEDC_LOW_SPEED_MODE`, PB1..PB4 + CG) plus a 6th channel for the fan PWM (`fan_control`), 10-bit resolution.
- **PCNT**: one unit/channel for the fan tachometer (`fan_control`), using the `esp_driver_pcnt` component (new PCNT driver, not the legacy `driver/pcnt.h`).
- **ADC**: `esp_adc` (oneshot driver) on `ADC_UNIT_1` for the TMP36 sensor (`temp_sensor`). ADC2 is intentionally unused because it conflicts with the Wi-Fi driver on the ESP32-S3.
- **ESP Timer**: periodic task-dispatched callbacks at 1 kHz (`led_engine` tick), 100 ms (`sequence` step tick), 1 s (`fan_control` RPM sampling), and 2 s (`thermal_control` sampling). The application does not rely on the FreeRTOS tick rate for any of this timing.
- **BLE**: NimBLE host enabled for the `ble` component.
- **Wi-Fi**: station mode enabled for `wifi_manager` / `command_tcp`.
- **NVS**: used by `esp_wifi` to persist Wi-Fi credentials (plaintext by default; see `doc/communication_protocol.md` Security Considerations).
- **OTA**: at least two `ota_0`/`ota_1` app partitions configured in the partition table for `ota_manager`.

## Build Modes

`main.c` selects between two compile-time build modes with a single define at the top of the file:

```c
/* #define FIRMWARE_TEST_MODE */
```

### Test Mode

When `FIRMWARE_TEST_MODE` is defined, the firmware boots into a self-contained demonstration:

1. `test_validate_compact_sequence()` runs to verify the compact sequence decoder.
2. `test_load_compact_demo_sequence()` loads the embedded demo sequence.
3. `sequence_play()` starts playback automatically.

This mode is intended for hardware bring-up and validation without an external controller.

### Production Mode

When `FIRMWARE_TEST_MODE` is not defined (the default), the firmware skips boot-time validation and the demo sequence. `app_main()`:

1. Initializes `led_control`, `led_engine`, `fan_control`, `temp_sensor`, and `thermal_control` (in that order, since `thermal_control` depends on the other two), then sets the baseline brightness to 0.8 via `thermal_control_set_user_brightness()`.
2. Initializes `sequence` and starts the 1 kHz `led_engine` tick.
3. Initializes `ota_manager`, `wifi_manager` (auto-reconnecting if credentials are already stored), and `command_tcp`.
4. Sets a low-brightness "breathing" idle pattern on PB1..PB4 (a 0.6 Hz triangle waveform per bank, each phase-shifted by 90 degrees, at 5% brightness) via `led_engine_set_static/_frequency/_brightness/_duty_cycle()`, then starts BLE advertising as `HypnoLight`.

When a BLE central connects, the idle pattern is stopped and all LEDs turn off (`on_ble_connection_changed()` in `main.c`), returning the device to its idle (stop) state ready for playback/editor commands. If the central disconnects, advertising and the idle breathing pattern resume.

The `tests` console command is available in both modes to run the visual hardware tests on demand.

## Console Commands

In addition to the BLE/Wi-Fi opcode protocol (`doc/communication_protocol.md`), `main.c` registers an interactive `esp_console` REPL over the UART serial port:

|Command|Arguments|Description|
|---|---|---|
|`play` / `pause` / `stop`|none|Sequence playback control.|
|`seek`|`<position_ms>`|Jump to an absolute position in the loaded sequence.|
|`status`|none|Show playback state, current step, and elapsed time.|
|`bright`|`<0.0-1.0>`|Set the baseline global brightness (via `thermal_control_set_user_brightness()`); with no argument, prints the current effective brightness.|
|`fanspeed`|`<0-100>` or `auto`|Set a manual fan duty cycle (disabling automatic thermal control) or re-enable automatic mode; with no argument, prints whether automatic mode is on.|
|`fanrpm`|none|Print the last measured fan speed in RPM.|
|`temp`|none|Print the current TMP36 temperature.|
|`tests`|none|Run the visual hardware test suite (`test_run_all()`).|
|`size`|none|Print `sequence_step_t` / modulator struct sizes and current sequence RAM usage.|
|`version`|none|Print the firmware version string.|

## Testing

### Visual Hardware Test

The visual oscillator test is exposed through the `tests` console command (which calls `test_run_all()`). It uses a single task-dispatched `esp_timer` callback at 1 kHz. The callback calls `led_engine_tick()`, which evaluates the frequency and brightness modulators, advances the oscillator, and updates `led_control`. Linear ramps are therefore evaluated each millisecond inside the modulators.

The test stages use full per-channel brightness values; the baseline global brightness is set to 0.8 in `app_main()` (via `thermal_control_set_user_brightness(0.8f)`), scaling the effective output to 80% to reduce eye strain (further reduced automatically if the thermal safety factor kicks in):

- PB1: 2 Hz square waveform with 50% duty cycle (set dynamically via `led_engine_set_duty_cycle()`).
- PB2: 2 Hz square waveform with 25% duty cycle (set dynamically via `led_engine_set_duty_cycle()`).
- PB3: 0.25 Hz triangle waveform.
- PB4: 0.25 Hz sine waveform.
- CG: 0 Hz fixed output, independent of waveform and phase.
- PB1 and PB2: 2 Hz square waveforms with a 180-degree phase offset.
- PB1: linear brightness ramp from 0% to 100% over 4 seconds at 0 Hz.
- PB2: linear frequency ramp from 0 Hz to 2 Hz over 4 seconds at full per-channel brightness.

This validates the oscillator-to-LEDC pipeline on hardware, including waveforms, duty cycle, frequency, zero-frequency behavior, relative phase, and visible realtime linear ramps. It does not replace deterministic unit tests of individual LUT samples, DDS phase increments, or sequence tick interpolation.

### Deferred Unit Tests

A future ESP-IDF Unity test application will be separate from the production firmware. It will build and flash independently, then run Unity `TEST_CASE` functions over the serial monitor. The first oscillator unit tests should cover initialization, zero-frequency output, waveform phase, DDS phase advancement, custom LUT copying, and argument validation.

## TBD / Future Sections

- **Thermal safety curve above 65 degC has not been empirically validated.** The current brightness-reduction thresholds in `thermal_control.c` (65-80 degC, down to a 0.3 factor) are conservative placeholders; longer-duration bench testing is needed to tune them (see the comments at the top of that file).
- **Watchdog**: no task/interrupt watchdog configuration or safety-critical stack monitoring yet.
- **Calibration and factory settings**: no persisted per-unit calibration (e.g. TMP36 offset trim, fan curve tuning) yet; all thresholds are compile-time constants.
- **App-side transport selection and TCP authentication**: see the Open Points in `doc/communication_protocol.md` (no automatic Wi-Fi reconnect after a mid-session drop, no TCP auth token yet, app-side BLE/Wi-Fi switching logic not yet implemented in MPHEditor).
- **Deferred Unity unit tests** (see below) have not been implemented yet.
