/**
 * @file fan_control.c
 * @brief LEDC-backed PWM speed control and PCNT-backed tachometer readout
 *        for the cooling fan.
 */
#include "fan_control.h"

#include <math.h>

#include "driver/gpio.h"
#include "driver/ledc.h"
#include "driver/pulse_cnt.h"
#include "esp_log.h"
#include "esp_timer.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"

static const char *TAG = "fan_control";

/** @brief GPIO driving the fan PWM input. */
#define FAN_CONTROL_PWM_GPIO 18

/** @brief GPIO receiving the fan tachometer output. */
#define FAN_CONTROL_TACHO_GPIO 17

/** @brief LEDC timer dedicated to the fan PWM output. */
#define FAN_CONTROL_LEDC_TIMER LEDC_TIMER_1

/** @brief LEDC channel dedicated to the fan PWM output. */
#define FAN_CONTROL_LEDC_CHANNEL LEDC_CHANNEL_5

/** @brief LEDC speed mode supported by the ESP32-S3. */
#define FAN_CONTROL_LEDC_MODE LEDC_LOW_SPEED_MODE

/** @brief PWM carrier frequency expected by standard 4-wire PC fans. */
#define FAN_CONTROL_PWM_FREQUENCY_HZ 25000

/** @brief LEDC duty resolution used for fan speed control. */
#define FAN_CONTROL_LEDC_RESOLUTION LEDC_TIMER_10_BIT

/** @brief Maximum duty value represented by FAN_CONTROL_LEDC_RESOLUTION. */
#define FAN_CONTROL_MAX_DUTY ((1U << FAN_CONTROL_LEDC_RESOLUTION) - 1U)

/** @brief PCNT high/low count limits; large enough to never saturate within
 *         one sampling period at realistic fan speeds. */
#define FAN_CONTROL_PCNT_HIGH_LIMIT 30000
#define FAN_CONTROL_PCNT_LOW_LIMIT (-1)

/** @brief RPM sampling period, in milliseconds. */
#define FAN_CONTROL_SAMPLE_PERIOD_MS 1000

/** @brief PCNT unit used to count tachometer pulses. */
static pcnt_unit_handle_t fan_pcnt_unit = NULL;

/** @brief Periodic timer that samples the pulse count and derives RPM. */
static esp_timer_handle_t fan_rpm_timer = NULL;

/** @brief Serialized access to the last computed RPM value. */
static portMUX_TYPE fan_control_lock = portMUX_INITIALIZER_UNLOCKED;

/** @brief Most recently computed fan speed, in RPM. */
static uint32_t fan_control_current_rpm = 0;

/**
 * @brief Timer callback that samples the tachometer pulse count.
 *
 * Reads and clears the PCNT unit's accumulated count, then converts the
 * pulse count observed over one sampling period into RPM.
 *
 * @param[in] arg Unused esp_timer callback argument.
 */
static void fan_rpm_timer_callback(void *arg) {
  (void)arg;

  int pulse_count = 0;
  esp_err_t error = pcnt_unit_get_count(fan_pcnt_unit, &pulse_count);
  if (error != ESP_OK) {
    ESP_LOGE(TAG, "pcnt_unit_get_count failed: %d", error);
    return;
  }

  error = pcnt_unit_clear_count(fan_pcnt_unit);
  if (error != ESP_OK) {
    ESP_LOGE(TAG, "pcnt_unit_clear_count failed: %d", error);
  }

  if (pulse_count < 0) {
    pulse_count = 0;
  }

  const uint32_t pulses_per_minute =
      (uint32_t)pulse_count * (60000U / FAN_CONTROL_SAMPLE_PERIOD_MS);
  const uint32_t rpm = pulses_per_minute / FAN_CONTROL_TACHO_PULSES_PER_REV;

  taskENTER_CRITICAL(&fan_control_lock);
  fan_control_current_rpm = rpm;
  taskEXIT_CRITICAL(&fan_control_lock);
}

/**
 * @brief Configure the LEDC timer/channel driving the fan PWM output.
 *
 * @return ESP_OK on success; otherwise, an error from the LEDC driver.
 */
static esp_err_t fan_control_init_pwm(void) {
  const ledc_timer_config_t timer_config = {
      .speed_mode = FAN_CONTROL_LEDC_MODE,
      .duty_resolution = FAN_CONTROL_LEDC_RESOLUTION,
      .timer_num = FAN_CONTROL_LEDC_TIMER,
      .freq_hz = FAN_CONTROL_PWM_FREQUENCY_HZ,
      .clk_cfg = LEDC_AUTO_CLK,
  };

  esp_err_t error = ledc_timer_config(&timer_config);
  if (error != ESP_OK) {
    return error;
  }

  const ledc_channel_config_t channel_config = {
      .gpio_num = FAN_CONTROL_PWM_GPIO,
      .speed_mode = FAN_CONTROL_LEDC_MODE,
      .channel = FAN_CONTROL_LEDC_CHANNEL,
      .timer_sel = FAN_CONTROL_LEDC_TIMER,
      .duty = 0,
      .hpoint = 0,
  };

  error = ledc_channel_config(&channel_config);
  if (error != ESP_OK) {
    return error;
  }

  error = ledc_set_duty(FAN_CONTROL_LEDC_MODE, FAN_CONTROL_LEDC_CHANNEL, 0);
  if (error != ESP_OK) {
    return error;
  }

  return ledc_update_duty(FAN_CONTROL_LEDC_MODE, FAN_CONTROL_LEDC_CHANNEL);
}

/**
 * @brief Configure the PCNT unit that counts tachometer pulses.
 *
 * @return ESP_OK on success; otherwise, an error from the PCNT driver.
 */
static esp_err_t fan_control_init_tacho(void) {
  const pcnt_unit_config_t unit_config = {
      .high_limit = FAN_CONTROL_PCNT_HIGH_LIMIT,
      .low_limit = FAN_CONTROL_PCNT_LOW_LIMIT,
  };

  esp_err_t error = pcnt_new_unit(&unit_config, &fan_pcnt_unit);
  if (error != ESP_OK) {
    return error;
  }

  const pcnt_glitch_filter_config_t filter_config = {
      .max_glitch_ns = 1000,
  };
  error = pcnt_unit_set_glitch_filter(fan_pcnt_unit, &filter_config);
  if (error != ESP_OK) {
    return error;
  }

  const pcnt_chan_config_t channel_config = {
      .edge_gpio_num = FAN_CONTROL_TACHO_GPIO,
      .level_gpio_num = -1,
  };
  pcnt_channel_handle_t channel = NULL;
  error = pcnt_new_channel(fan_pcnt_unit, &channel_config, &channel);
  if (error != ESP_OK) {
    return error;
  }

  /* The fan's tachometer output is open-collector; pcnt_new_channel leaves
   * the GPIO as a floating input, so a pull-up is required for the signal to
   * reach a valid logic high between pulses. */
  error = gpio_set_pull_mode(FAN_CONTROL_TACHO_GPIO, GPIO_PULLUP_ONLY);
  if (error != ESP_OK) {
    return error;
  }

  error =
      pcnt_channel_set_edge_action(channel, PCNT_CHANNEL_EDGE_ACTION_INCREASE,
                                   PCNT_CHANNEL_EDGE_ACTION_HOLD);
  if (error != ESP_OK) {
    return error;
  }

  error = pcnt_unit_enable(fan_pcnt_unit);
  if (error != ESP_OK) {
    return error;
  }

  error = pcnt_unit_clear_count(fan_pcnt_unit);
  if (error != ESP_OK) {
    return error;
  }

  return pcnt_unit_start(fan_pcnt_unit);
}

esp_err_t fan_control_init(void) {
  taskENTER_CRITICAL(&fan_control_lock);
  fan_control_current_rpm = 0;
  taskEXIT_CRITICAL(&fan_control_lock);

  esp_err_t error = fan_control_init_pwm();
  if (error != ESP_OK) {
    ESP_LOGE(TAG, "fan_control_init_pwm failed: %d", error);
    return error;
  }

  error = fan_control_init_tacho();
  if (error != ESP_OK) {
    ESP_LOGE(TAG, "fan_control_init_tacho failed: %d", error);
    return error;
  }

  const esp_timer_create_args_t timer_args = {
      .callback = fan_rpm_timer_callback,
      .arg = NULL,
      .name = "fan_rpm_sample",
  };
  error = esp_timer_create(&timer_args, &fan_rpm_timer);
  if (error != ESP_OK) {
    return error;
  }

  return esp_timer_start_periodic(
      fan_rpm_timer, (uint64_t)FAN_CONTROL_SAMPLE_PERIOD_MS * 1000ULL);
}

esp_err_t fan_control_set_speed(float duty) {
  if (!isfinite(duty) || duty < 0.0f || duty > 1.0f) {
    return ESP_ERR_INVALID_ARG;
  }

  const uint32_t duty_value = (uint32_t)(duty * FAN_CONTROL_MAX_DUTY + 0.5f);

  esp_err_t error = ledc_set_duty(FAN_CONTROL_LEDC_MODE,
                                  FAN_CONTROL_LEDC_CHANNEL, duty_value);
  if (error != ESP_OK) {
    return error;
  }

  return ledc_update_duty(FAN_CONTROL_LEDC_MODE, FAN_CONTROL_LEDC_CHANNEL);
}

uint32_t fan_control_get_rpm(void) {
  taskENTER_CRITICAL(&fan_control_lock);
  const uint32_t rpm = fan_control_current_rpm;
  taskEXIT_CRITICAL(&fan_control_lock);

  return rpm;
}
