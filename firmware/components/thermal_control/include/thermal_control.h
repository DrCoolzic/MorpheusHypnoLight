/**
 * @file thermal_control.h
 * @brief Automatic thermal protection loop tying the TMP36 temperature
 *        reading to the cooling fan speed and, as a last-resort safety
 *        measure, the LED global brightness.
 *
 * The fan/brightness curve below was derived from bench testing on the
 * Morpheus HypnoLight prototype: all LEDs at maximum brightness for about
 * 10 minutes reached roughly 50 degC on the aluminum LED plate, and the
 * attached Noctua fan is inaudible below 50% duty, barely audible at 70%,
 * and only slightly audible above 70-80%.
 *
 *   - Below 32 degC:        fan off.
 *   - 32 to 55 degC:        fan duty ramps linearly from 0% to 100%.
 *   - 55 to 65 degC:        fan stays at 100% duty.
 *   - Above 65 degC:        fan stays at 100% duty and the LED global
 *                           brightness is progressively reduced as an
 *                           additional safety margin.
 */
#pragma once

#include <stdbool.h>

#include "esp_err.h"

/**
 * @brief Initialize the thermal control loop.
 *
 * Starts a periodic timer that samples the TMP36 sensor and, while
 * automatic mode is enabled, drives the fan speed and LED brightness safety
 * factor from the measured temperature. Automatic mode is enabled by
 * default, since it is the normal operating mode; a manual fan speed
 * command implicitly disables it (see thermal_control_set_auto()).
 *
 * @return ESP_OK on success; otherwise, an error from the underlying driver
 *         or timer creation call.
 */
esp_err_t thermal_control_init(void);

/**
 * @brief Enable or disable the automatic temperature-driven fan/brightness
 *        curve.
 *
 * @param[in] enabled true to let the thermal loop drive the fan speed and
 *                     brightness safety factor; false to leave both under
 *                     manual control.
 *
 * @return ESP_OK on success.
 */
esp_err_t thermal_control_set_auto(bool enabled);

/**
 * @brief Return whether the automatic thermal control loop is currently
 *        enabled.
 *
 * @return true if automatic mode is enabled.
 */
bool thermal_control_is_auto(void);

/**
 * @brief Set the user-requested (baseline) LED global brightness.
 *
 * When automatic mode is disabled, this value is applied directly to
 * led_control. When automatic mode is enabled, this value is treated as the
 * upper bound and is scaled down by the thermal safety factor derived from
 * the last temperature reading.
 *
 * @param[in] brightness Desired global brightness in the range [0.0, 1.0].
 *
 * @return ESP_OK on success, ESP_ERR_INVALID_ARG for an out-of-range value,
 *         or an error returned by led_control.
 */
esp_err_t thermal_control_set_user_brightness(float brightness);

/**
 * @brief Return the most recently measured temperature.
 *
 * The value is updated once per sampling period by the internal thermal
 * control timer, once thermal_control_init() has been called.
 *
 * @return Last measured temperature in degrees Celsius.
 */
float thermal_control_get_last_temperature_c(void);
