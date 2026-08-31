/**
 * @file temp_sensor.h
 * @brief Temperature readout from a TMP36 analog sensor on the Morpheus
 *        HypnoLight prototype.
 *
 * The TMP36 output (Vout) is wired to an ADC1 input so that readings remain
 * reliable while the Wi-Fi driver is active (ADC2 is shared with Wi-Fi on the
 * ESP32-S3 and is therefore avoided for this sensor).
 */
#pragma once

#include "esp_err.h"

/**
 * @brief Initialize the ADC unit, channel, and calibration scheme used to
 *        read the TMP36 sensor.
 *
 * @return ESP_OK on success; otherwise, an error from the underlying ADC
 *         driver.
 */
esp_err_t temp_sensor_init(void);

/**
 * @brief Read the current temperature from the TMP36 sensor.
 *
 * Averages several ADC samples, converts the result to a calibrated voltage,
 * and applies the TMP36 linear transfer function (500 mV offset at 0 degC,
 * 10 mV/degC scale factor) to derive the temperature.
 *
 * @param[out] temperature_c Receives the measured temperature in degrees
 *                            Celsius.
 *
 * @return ESP_OK on success, ESP_ERR_INVALID_ARG if temperature_c is NULL, or
 *         an error from the underlying ADC driver.
 */
esp_err_t temp_sensor_read_celsius(float *temperature_c);
