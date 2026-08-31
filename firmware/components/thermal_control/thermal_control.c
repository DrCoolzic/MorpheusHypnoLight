/**
 * @file thermal_control.c
 * @brief Periodic sampling loop that drives the fan speed and LED brightness
 *        safety factor from the TMP36 temperature reading.
 */
#include "thermal_control.h"

#include <math.h>

#include "esp_log.h"
#include "esp_timer.h"
#include "fan_control.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "led_control.h"
#include "temp_sensor.h"

static const char *TAG = "thermal_control";

/** @brief Temperature below which the fan is fully stopped. */
#define THERMAL_FAN_OFF_C 32.0f

/** @brief Temperature at which the fan reaches 100% duty cycle. */
#define THERMAL_FAN_FULL_SPEED_C 55.0f

/** @brief Temperature at which the LED brightness safety reduction begins.
 *
 * Below this temperature the fan alone is assumed sufficient to keep the LED
 * plate in a safe range; the fan stays at 100% duty between
 * THERMAL_FAN_FULL_SPEED_C and this threshold. */
#define THERMAL_BRIGHTNESS_SAFETY_START_C 65.0f

/** @brief Temperature at which the brightness safety factor reaches its
 *         floor value.
 *
 * This margin has not been empirically validated yet; it only provides a
 * conservative fallback in case the fan alone cannot keep the plate under
 * control. Adjust once real thermal behavior above 65 degC is measured. */
#define THERMAL_BRIGHTNESS_SAFETY_FLOOR_C 80.0f

/** @brief Minimum brightness safety factor applied at or above
 *         THERMAL_BRIGHTNESS_SAFETY_FLOOR_C. */
#define THERMAL_BRIGHTNESS_SAFETY_MIN_FACTOR 0.3f

/** @brief Sampling period for the thermal control loop, in milliseconds. */
#define THERMAL_SAMPLE_PERIOD_MS 2000

/** @brief Serialized access to the shared thermal control state below. */
static portMUX_TYPE thermal_control_lock = portMUX_INITIALIZER_UNLOCKED;

/** @brief True while the automatic fan/brightness curve is active.
 *
 * Enabled by default: automatic thermal management is the normal operating
 * mode, so the app and other callers do not need to explicitly turn it on. */
static bool thermal_control_auto_enabled = true;

/** @brief User-requested baseline brightness, before any safety scaling. */
static float thermal_control_user_brightness =
    LED_CONTROL_DEFAULT_GLOBAL_BRIGHTNESS;

/** @brief Most recently measured TMP36 temperature, in degrees Celsius. */
static float thermal_control_last_temperature_c = 0.0f;

/** @brief Periodic timer driving the sampling loop. */
static esp_timer_handle_t thermal_control_timer = NULL;

/**
 * @brief Compute the fan duty cycle for a given temperature.
 *
 * @param[in] temperature_c Measured temperature, in degrees Celsius.
 *
 * @return Fan duty cycle in the normalized range [0.0, 1.0].
 */
static float thermal_control_fan_duty_for_temperature(float temperature_c) {
  if (temperature_c <= THERMAL_FAN_OFF_C) {
    return 0.0f;
  }
  if (temperature_c >= THERMAL_FAN_FULL_SPEED_C) {
    return 1.0f;
  }

  return (temperature_c - THERMAL_FAN_OFF_C) /
         (THERMAL_FAN_FULL_SPEED_C - THERMAL_FAN_OFF_C);
}

/**
 * @brief Compute the LED brightness safety factor for a given temperature.
 *
 * @param[in] temperature_c Measured temperature, in degrees Celsius.
 *
 * @return Multiplicative safety factor in the normalized range
 *         [THERMAL_BRIGHTNESS_SAFETY_MIN_FACTOR, 1.0].
 */
static float
thermal_control_brightness_factor_for_temperature(float temperature_c) {
  if (temperature_c <= THERMAL_BRIGHTNESS_SAFETY_START_C) {
    return 1.0f;
  }
  if (temperature_c >= THERMAL_BRIGHTNESS_SAFETY_FLOOR_C) {
    return THERMAL_BRIGHTNESS_SAFETY_MIN_FACTOR;
  }

  const float span =
      THERMAL_BRIGHTNESS_SAFETY_FLOOR_C - THERMAL_BRIGHTNESS_SAFETY_START_C;
  const float progress =
      (temperature_c - THERMAL_BRIGHTNESS_SAFETY_START_C) / span;

  return 1.0f - progress * (1.0f - THERMAL_BRIGHTNESS_SAFETY_MIN_FACTOR);
}

/**
 * @brief Timer callback that samples the temperature and, when automatic
 *        mode is enabled, applies the fan/brightness curve.
 *
 * @param[in] arg Unused esp_timer callback argument.
 */
static void thermal_control_timer_callback(void *arg) {
  (void)arg;

  float temperature_c = 0.0f;
  const esp_err_t error = temp_sensor_read_celsius(&temperature_c);
  if (error != ESP_OK) {
    ESP_LOGW(TAG, "temp_sensor_read_celsius failed: %d", error);
    return;
  }

  taskENTER_CRITICAL(&thermal_control_lock);
  thermal_control_last_temperature_c = temperature_c;
  const bool auto_enabled = thermal_control_auto_enabled;
  const float user_brightness = thermal_control_user_brightness;
  taskEXIT_CRITICAL(&thermal_control_lock);

  if (!auto_enabled) {
    return;
  }

  const float fan_duty =
      thermal_control_fan_duty_for_temperature(temperature_c);
  ESP_ERROR_CHECK(fan_control_set_speed(fan_duty));

  const float brightness_factor =
      thermal_control_brightness_factor_for_temperature(temperature_c);
  ESP_ERROR_CHECK(
      led_control_set_global_brightness(user_brightness * brightness_factor));
}

esp_err_t thermal_control_init(void) {
  const esp_timer_create_args_t timer_args = {
      .callback = thermal_control_timer_callback,
      .arg = NULL,
      .name = "thermal_control",
  };
  esp_err_t error = esp_timer_create(&timer_args, &thermal_control_timer);
  if (error != ESP_OK) {
    return error;
  }

  return esp_timer_start_periodic(thermal_control_timer,
                                  (uint64_t)THERMAL_SAMPLE_PERIOD_MS * 1000ULL);
}

esp_err_t thermal_control_set_auto(bool enabled) {
  taskENTER_CRITICAL(&thermal_control_lock);
  thermal_control_auto_enabled = enabled;
  taskEXIT_CRITICAL(&thermal_control_lock);

  ESP_LOGI(TAG, "Automatic thermal control %s",
           enabled ? "enabled" : "disabled");
  return ESP_OK;
}

bool thermal_control_is_auto(void) {
  taskENTER_CRITICAL(&thermal_control_lock);
  const bool enabled = thermal_control_auto_enabled;
  taskEXIT_CRITICAL(&thermal_control_lock);

  return enabled;
}

esp_err_t thermal_control_set_user_brightness(float brightness) {
  if (!isfinite(brightness) || brightness < 0.0f || brightness > 1.0f) {
    return ESP_ERR_INVALID_ARG;
  }

  taskENTER_CRITICAL(&thermal_control_lock);
  thermal_control_user_brightness = brightness;
  const bool auto_enabled = thermal_control_auto_enabled;
  const float temperature_c = thermal_control_last_temperature_c;
  taskEXIT_CRITICAL(&thermal_control_lock);

  const float brightness_factor =
      auto_enabled
          ? thermal_control_brightness_factor_for_temperature(temperature_c)
          : 1.0f;

  return led_control_set_global_brightness(brightness * brightness_factor);
}

float thermal_control_get_last_temperature_c(void) {
  taskENTER_CRITICAL(&thermal_control_lock);
  const float temperature_c = thermal_control_last_temperature_c;
  taskEXIT_CRITICAL(&thermal_control_lock);

  return temperature_c;
}
