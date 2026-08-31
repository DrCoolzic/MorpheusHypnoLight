/**
 * @file fan_control.h
 * @brief PWM speed control and tachometer-based RPM measurement for the
 *        cooling fan attached to the Morpheus HypnoLight prototype.
 *
 * The fan is a standard 4-wire PC-style fan: a PWM input drives its speed
 * and an open-collector tachometer output emits a fixed number of pulses per
 * revolution. This module only exposes raw measurement/control primitives;
 * any temperature-based regulation loop is implemented by a separate module.
 */
#pragma once

#include <stdint.h>

#include "esp_err.h"

/** @brief Number of tachometer pulses per fan revolution (typical PC fan). */
#define FAN_CONTROL_TACHO_PULSES_PER_REV 2

/**
 * @brief Initialize the fan PWM output and the tachometer pulse counter.
 *
 * Configures a dedicated LEDC timer/channel for the PWM output and a PCNT
 * unit for the tachometer input, then starts a periodic timer that samples
 * the pulse count once per second to compute the current RPM. The fan is
 * initialized at 0% duty cycle (stopped).
 *
 * @return ESP_OK on success; otherwise, an error from the underlying driver.
 */
esp_err_t fan_control_init(void);

/**
 * @brief Set the fan PWM duty cycle.
 *
 * @param[in] duty Normalized duty cycle in the inclusive range [0.0, 1.0].
 *
 * @return ESP_OK on success, ESP_ERR_INVALID_ARG for a non-finite or
 *         out-of-range value, or an error returned by the LEDC driver.
 */
esp_err_t fan_control_set_speed(float duty);

/**
 * @brief Return the most recently measured fan speed.
 *
 * The value is updated once per second by the internal sampling timer.
 *
 * @return Current fan speed in revolutions per minute (RPM).
 */
uint32_t fan_control_get_rpm(void);
