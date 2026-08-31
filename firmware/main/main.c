/*
 * Sequence playback demo for the Morpheus HypnoLight prototype.
 *
 * This program initializes the LED hardware, optionally runs the boot-time
 * validation tests, loads a short sequence in test mode, starts playback,
 * and then opens an interactive console so start/stop/pause/seek commands can
 * be sent from the serial terminal.
 *
 * Build mode:
 *   Define FIRMWARE_TEST_MODE to run the compact sequence validation, load the
 *   demo sequence, and start playback at boot. Leave it undefined for a
 *   production build that only initializes hardware and waits for BLE or
 * console commands.
 */

/*
 * Uncomment to enable test mode: boot-time validation, demo sequence load,
 * and automatic playback. Comment out for production builds.
 */
/* #define FIRMWARE_TEST_MODE */

#include <math.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "ble.h"
#include "command_dispatch.h"
#include "command_tcp.h"
#include "esp_console.h"
#include "esp_err.h"
#include "esp_log.h"
#include "esp_timer.h"
#include "fan_control.h"
#include "led_control.h"
#include "led_engine.h"
#include "oscillator.h"
#include "ota_manager.h"
#include "sequence.h"
#include "temp_sensor.h"
#include "test.h"
#include "test_sequence_compact_data.h"
#include "thermal_control.h"
#include "wifi_manager.h"

static const char *TAG = "sequence_demo";

#define OSCILLATOR_TICK_PERIOD_US 1000

/** @brief TCP port used by the Wi-Fi command server
 * (doc/communication_protocol.md). */
#define WIFI_COMMAND_PORT 3333

/**
 * @brief Generate waveform samples and apply them to the LED outputs.
 *
 * This 1 kHz timer callback feeds the led_engine; the sequence component uses
 * its own timer to advance steps.
 *
 * @param[in] arg Unused esp_timer callback argument.
 */
static void oscillator_timer_callback(void *arg) {
  (void)arg;

  ESP_ERROR_CHECK(led_engine_tick());
}

/* --- Console commands ---------------------------------------------------- */

static int cmd_sequence_play(int argc, char **argv) {
  (void)argc;
  (void)argv;

  const esp_err_t error = sequence_play();
  if (error != ESP_OK) {
    printf("sequence_play failed: %d\n", error);
    return 1;
  }
  printf("sequence playing\n");
  return 0;
}

static int cmd_sequence_pause(int argc, char **argv) {
  (void)argc;
  (void)argv;

  const esp_err_t error = sequence_pause();
  if (error != ESP_OK) {
    printf("sequence_pause failed: %d\n", error);
    return 1;
  }
  printf("sequence paused\n");
  return 0;
}

static int cmd_sequence_stop(int argc, char **argv) {
  (void)argc;
  (void)argv;

  const esp_err_t error = sequence_stop();
  if (error != ESP_OK) {
    printf("sequence_stop failed: %d\n", error);
    return 1;
  }

  printf("sequence stopped\n");
  return 0;
}

static int cmd_sequence_seek(int argc, char **argv) {
  if (argc < 2) {
    printf("Usage: seek <position_ms>\n");
    return 1;
  }

  const uint32_t position_ms = (uint32_t)strtoul(argv[1], NULL, 10);
  const esp_err_t error = sequence_seek(position_ms);
  if (error != ESP_OK) {
    printf("sequence_seek failed: %d\n", error);
    return 1;
  }
  printf("sequence seeked to %lu ms (step %lu)\n", (unsigned long)position_ms,
         (unsigned long)sequence_get_current_step());
  return 0;
}

static int cmd_sequence_status(int argc, char **argv) {
  (void)argc;
  (void)argv;

  const uint32_t current_step = sequence_get_current_step();
  const uint32_t step_count = sequence_get_step_count();
  const uint32_t elapsed_in_step = sequence_get_elapsed_ms();
  const uint32_t total_elapsed = sequence_get_total_elapsed_ms();

  printf("playing: %s, step: %lu/%lu, elapsed in step: %lu ms, total: %lu ms\n",
         sequence_is_playing() ? "yes" : "no", (unsigned long)current_step + 1U,
         (unsigned long)step_count, (unsigned long)elapsed_in_step,
         (unsigned long)total_elapsed);
  return 0;
}

static int cmd_brightness(int argc, char **argv) {
  if (argc < 2) {
    printf("Usage: bright <value>\n");
    printf("Current global brightness: %.2f\n",
           (double)led_control_get_global_brightness());
    return 1;
  }

  const float brightness = strtof(argv[1], NULL);
  if (!isfinite(brightness) || brightness < 0.0f || brightness > 1.0f) {
    printf("Brightness must be between 0.0 and 1.0\n");
    return 1;
  }

  const esp_err_t error = thermal_control_set_user_brightness(brightness);
  if (error != ESP_OK) {
    printf("thermal_control_set_user_brightness failed: %d\n", error);
    return 1;
  }

  printf("Global brightness set to %.2f\n", (double)brightness);
  return 0;
}

static int cmd_fan_speed(int argc, char **argv) {
  if (argc < 2) {
    printf("Usage: fanspeed <0-100>|auto\n");
    printf("Automatic thermal control: %s\n",
           thermal_control_is_auto() ? "on" : "off");
    return 1;
  }

  if (strcmp(argv[1], "auto") == 0) {
    ESP_ERROR_CHECK(thermal_control_set_auto(true));
    printf("Automatic thermal control enabled\n");
    return 0;
  }

  const float percent = strtof(argv[1], NULL);
  if (!isfinite(percent) || percent < 0.0f || percent > 100.0f) {
    printf("Fan speed must be between 0 and 100, or 'auto'\n");
    return 1;
  }

  ESP_ERROR_CHECK(thermal_control_set_auto(false));

  const esp_err_t error = fan_control_set_speed(percent / 100.0f);
  if (error != ESP_OK) {
    printf("fan_control_set_speed failed: %d\n", error);
    return 1;
  }

  printf("Fan speed set to %.0f%%\n", (double)percent);
  return 0;
}

static int cmd_fan_rpm(int argc, char **argv) {
  (void)argc;
  (void)argv;

  printf("Fan speed: %lu RPM\n", (unsigned long)fan_control_get_rpm());
  return 0;
}

static int cmd_temperature(int argc, char **argv) {
  (void)argc;
  (void)argv;

  float temperature_c = 0.0f;
  const esp_err_t error = temp_sensor_read_celsius(&temperature_c);
  if (error != ESP_OK) {
    printf("temp_sensor_read_celsius failed: %d\n", error);
    return 1;
  }

  printf("Temperature: %.1f degC\n", (double)temperature_c);
  return 0;
}

static int cmd_run_tests(int argc, char **argv) {
  (void)argc;
  (void)argv;

  /* test_run_all receives the oscillator timer so it can start/stop the
   * 1 kHz led_engine tick during the visual tests. */
  extern esp_timer_handle_t g_oscillator_timer;
  printf("Running hardware tests...\n");
  test_run_all(g_oscillator_timer);
  printf("Hardware tests complete\n");

  /* Restart the led_engine tick for sequence playback. */
  ESP_ERROR_CHECK(
      esp_timer_start_periodic(g_oscillator_timer, OSCILLATOR_TICK_PERIOD_US));
  return 0;
}

static int cmd_sequence_size(int argc, char **argv) {
  (void)argc;
  (void)argv;

  const uint32_t step_count = sequence_get_step_count();
  const size_t one_step = sizeof(sequence_step_t);
  const size_t one_oscillator = sizeof(sequence_oscillator_step_t);
  const size_t one_modulator = sizeof(modulator_config_t);
  const size_t all_steps = one_step * step_count;
  const size_t max_sequence = one_step * SEQUENCE_MAX_STEPS;

  printf("sequence_step_t:         %zu bytes\n", one_step);
  printf("sequence_oscillator_step_t: %zu bytes\n", one_oscillator);
  printf("modulator_config_t:      %zu bytes\n", one_modulator);
  printf("loaded steps:            %lu\n", (unsigned long)step_count);
  printf("loaded sequence RAM:     %zu bytes\n", all_steps);
  printf("max sequence RAM:      %zu bytes\n", max_sequence);
  printf("compact demo bytes:      %zu bytes\n", sizeof(demo_sequence_compact));
  return 0;
}

static int cmd_get_version(int argc, char **argv) {
  (void)argc;
  (void)argv;

  printf("Morpheus HypnoLight firmware version: %s\n", mhl_get_version_str());
  return 0;
}

static void register_sequence_commands(void) {
  const esp_console_cmd_t commands[] = {
      {
          .command = "play",
          .help = "Start or resume sequence playback",
          .hint = NULL,
          .func = &cmd_sequence_play,
      },
      {
          .command = "pause",
          .help = "Pause sequence playback",
          .hint = NULL,
          .func = &cmd_sequence_pause,
      },
      {
          .command = "stop",
          .help = "Stop playback and return to the beginning",
          .hint = NULL,
          .func = &cmd_sequence_stop,
      },
      {
          .command = "seek",
          .help = "Seek to an absolute position in milliseconds",
          .hint = "<position_ms>",
          .func = &cmd_sequence_seek,
      },
      {
          .command = "status",
          .help = "Show playback status and current step",
          .hint = NULL,
          .func = &cmd_sequence_status,
      },
      {
          .command = "bright",
          .help = "Set global brightness multiplier (0.0 to 1.0)",
          .hint = "<brightness>",
          .func = &cmd_brightness,
      },
      {
          .command = "fanspeed",
          .help = "Set fan PWM duty cycle (0 to 100 percent)",
          .hint = "<percent>",
          .func = &cmd_fan_speed,
      },
      {
          .command = "fanrpm",
          .help = "Show the last measured fan speed in RPM",
          .hint = NULL,
          .func = &cmd_fan_rpm,
      },
      {
          .command = "temp",
          .help = "Show the current temperature from the TMP36 sensor",
          .hint = NULL,
          .func = &cmd_temperature,
      },
      {
          .command = "tests",
          .help = "Run the hardware tests stored in test.c",
          .hint = NULL,
          .func = &cmd_run_tests,
      },
      {
          .command = "size",
          .help = "Show structure sizes and memory footprint",
          .hint = NULL,
          .func = &cmd_sequence_size,
      },
      {
          .command = "version",
          .help = "Print the firmware version",
          .hint = NULL,
          .func = &cmd_get_version,
      },
  };

  for (size_t i = 0; i < sizeof(commands) / sizeof(commands[0]); i++) {
    ESP_ERROR_CHECK(esp_console_cmd_register(&commands[i]));
  }
}

/* Global handle used by console commands and the demo setup. */
esp_timer_handle_t g_oscillator_timer = NULL;

#ifndef FIRMWARE_TEST_MODE

/** @brief Forward declaration of the advertising blink setup. */
static void start_advertising_blink(void);

/**
 * @brief BLE connection state callback.
 *
 * Stops the advertising blink on all oscillators when a central connects and
 * turns all LEDs off so the device returns to the idle (stop) state.
 *
 * @param[in] connected true when a BLE central has connected.
 */
static void on_ble_connection_changed(bool connected) {
  if (connected) {
    ESP_LOGI(TAG, "BLE connected - stopping advertising blink");
    for (int osc_id = 0; osc_id < LED_CONTROL_OSCILLATOR_COUNT; osc_id++) {
      ESP_ERROR_CHECK(led_engine_set_brightness(osc_id, 0.0f));
    }
    ESP_ERROR_CHECK(led_engine_all_off());
  } else {
    ESP_LOGI(TAG, "BLE disconnected - restarting advertising blink");
    start_advertising_blink();
  }
}

/**
 * @brief Configure the central group to blink slowly while advertising.
 *
 * A 0.5 Hz square LFO on the brightness modulator creates a slow on/off
 * pattern on CG. The oscillator itself is set to 0 Hz so the waveform output
 * stays at full scale and only the brightness modulator drives the blink.
 */
static void start_advertising_blink(void) {
  for (int osc_id = 0; osc_id < LED_CONTROL_PERIPHERAL_BANK_COUNT; osc_id++) {
    const oscillator_static_config_t cg_static = {
        .waveform = OSCILLATOR_WAVEFORM_TRIANGLE,
        .phase_degrees = 360.0f - (osc_id * 90.0f),
        .custom_lut = NULL,
    };
    ESP_ERROR_CHECK(led_engine_set_static(osc_id, &cg_static));
    ESP_ERROR_CHECK(led_engine_set_frequency(osc_id, 0.6f));
    ESP_ERROR_CHECK(led_engine_set_brightness(osc_id, 0.05f));
    ESP_ERROR_CHECK(led_engine_set_duty_cycle(osc_id, 0.5f));

    // const modulator_config_t cg_blink = {
    //     .mode = MODULATOR_MODE_LFO,
    //     .lfo_config =
    //         {
    //             .waveform = MODULATOR_LFO_WAVEFORM_SINE,
    //             .frequency_hz = 0.5f,
    //             .low = 0.0f,
    //             .high = 0.1f,
    //         },
    // };
    // ESP_ERROR_CHECK(led_engine_set_brightness_modulator(
    //     osc_id, &cg_blink));
  }
}
#endif

void app_main(void) {
  ESP_LOGI(TAG, "Initializing LED hardware");
  ESP_ERROR_CHECK(led_control_init());
  ESP_ERROR_CHECK(led_engine_init());
  ESP_ERROR_CHECK(led_control_all_off());

  ESP_LOGI(TAG, "Initializing fan control");
  ESP_ERROR_CHECK(fan_control_init());

  ESP_LOGI(TAG, "Initializing temperature sensor");
  ESP_ERROR_CHECK(temp_sensor_init());

  ESP_LOGI(TAG, "Initializing thermal control loop");
  ESP_ERROR_CHECK(thermal_control_init());
  ESP_ERROR_CHECK(
      thermal_control_set_user_brightness(0.8f)); /* limit eye strain */

  const esp_timer_create_args_t oscillator_timer_args = {
      .callback = oscillator_timer_callback,
      .arg = NULL,
      .name = "led_engine_tick",
  };
  ESP_ERROR_CHECK(
      esp_timer_create(&oscillator_timer_args, &g_oscillator_timer));

#ifdef FIRMWARE_TEST_MODE
  ESP_LOGI(TAG, "Test mode: running compact sequence validation");
  ESP_ERROR_CHECK(test_validate_compact_sequence());

  ESP_LOGI(TAG, "Loading compact demo sequence");
  ESP_ERROR_CHECK(sequence_init());
  ESP_ERROR_CHECK(test_load_compact_demo_sequence());
#else
  ESP_LOGI(TAG, "Production mode: skipping boot tests and demo sequence");
  ESP_ERROR_CHECK(sequence_init());
#endif

  ESP_LOGI(TAG, "Starting 1 kHz led_engine tick");
  ESP_ERROR_CHECK(
      esp_timer_start_periodic(g_oscillator_timer, OSCILLATOR_TICK_PERIOD_US));

#ifdef FIRMWARE_TEST_MODE
  ESP_ERROR_CHECK(sequence_play());
#else
  ESP_LOGI(TAG, "Firmware ready - waiting for start command");
#endif

  ESP_LOGI(TAG, "Initializing Wi-Fi manager");
  ESP_LOGI(TAG, "Initializing OTA manager");
  ESP_ERROR_CHECK(ota_manager_init());
  ESP_ERROR_CHECK(wifi_manager_init(WIFI_COMMAND_PORT));
  ESP_ERROR_CHECK(command_tcp_init());

  ESP_LOGI(TAG, "Starting BLE peripheral");
#ifndef FIRMWARE_TEST_MODE
  ble_set_connection_callback(on_ble_connection_changed);
  start_advertising_blink();
#endif
  ESP_ERROR_CHECK(ble_init());

  ESP_LOGI(TAG, "Sequence started. Open the serial console and type help for "
                "commands (play, pause, stop, seek, status, tests).");

  /* Interactive console. */
  esp_console_repl_t *repl = NULL;
  esp_console_repl_config_t repl_config = ESP_CONSOLE_REPL_CONFIG_DEFAULT();
  esp_console_dev_uart_config_t uart_config =
      ESP_CONSOLE_DEV_UART_CONFIG_DEFAULT();
  ESP_ERROR_CHECK(esp_console_new_repl_uart(&uart_config, &repl_config, &repl));
  ESP_ERROR_CHECK(esp_console_register_help_command());
  register_sequence_commands();
  ESP_ERROR_CHECK(esp_console_start_repl(repl));
}