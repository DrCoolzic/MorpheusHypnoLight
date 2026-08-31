/**
 * @file temp_sensor.c
 * @brief ADC1-backed readout of a TMP36 analog temperature sensor.
 */
#include "temp_sensor.h"

#include "esp_adc/adc_cali.h"
#include "esp_adc/adc_cali_scheme.h"
#include "esp_adc/adc_oneshot.h"
#include "esp_log.h"

static const char *TAG = "temp_sensor";

/** @brief ADC unit used for the TMP36 sensor input. */
#define TEMP_SENSOR_ADC_UNIT ADC_UNIT_1

/** @brief ADC1 channel wired to GPIO8 on the ESP32-S3. */
#define TEMP_SENSOR_ADC_CHANNEL ADC_CHANNEL_7

/** @brief ADC input attenuation; 12 dB covers the TMP36's 0-1.75 V range. */
#define TEMP_SENSOR_ADC_ATTEN ADC_ATTEN_DB_12

/** @brief ADC sample bit width. */
#define TEMP_SENSOR_ADC_BITWIDTH ADC_BITWIDTH_DEFAULT

/** @brief Number of raw samples averaged per reading to reduce noise. */
#define TEMP_SENSOR_SAMPLE_COUNT 16

/** @brief TMP36 output at 0 degC, in millivolts. */
#define TEMP_SENSOR_TMP36_OFFSET_MV 500.0f

/** @brief TMP36 transfer function scale factor, in millivolts per degC. */
#define TEMP_SENSOR_TMP36_SCALE_MV_PER_C 10.0f

/** @brief ADC oneshot unit handle for the TMP36 input. */
static adc_oneshot_unit_handle_t temp_sensor_adc_handle = NULL;

/** @brief ADC calibration handle used to convert raw counts to millivolts. */
static adc_cali_handle_t temp_sensor_cali_handle = NULL;

/** @brief True once a calibration scheme was successfully created. */
static bool temp_sensor_cali_enabled = false;

esp_err_t temp_sensor_init(void) {
  const adc_oneshot_unit_init_cfg_t unit_config = {
      .unit_id = TEMP_SENSOR_ADC_UNIT,
  };
  esp_err_t error = adc_oneshot_new_unit(&unit_config, &temp_sensor_adc_handle);
  if (error != ESP_OK) {
    return error;
  }

  const adc_oneshot_chan_cfg_t channel_config = {
      .atten = TEMP_SENSOR_ADC_ATTEN,
      .bitwidth = TEMP_SENSOR_ADC_BITWIDTH,
  };
  error = adc_oneshot_config_channel(temp_sensor_adc_handle,
                                     TEMP_SENSOR_ADC_CHANNEL, &channel_config);
  if (error != ESP_OK) {
    return error;
  }

  const adc_cali_curve_fitting_config_t cali_config = {
      .unit_id = TEMP_SENSOR_ADC_UNIT,
      .chan = TEMP_SENSOR_ADC_CHANNEL,
      .atten = TEMP_SENSOR_ADC_ATTEN,
      .bitwidth = TEMP_SENSOR_ADC_BITWIDTH,
  };
  error = adc_cali_create_scheme_curve_fitting(&cali_config,
                                               &temp_sensor_cali_handle);
  if (error != ESP_OK) {
    ESP_LOGW(TAG,
             "ADC calibration unavailable (%d); readings will use the raw "
             "voltage estimate",
             error);
    temp_sensor_cali_enabled = false;
  } else {
    temp_sensor_cali_enabled = true;
  }

  return ESP_OK;
}

esp_err_t temp_sensor_read_celsius(float *temperature_c) {
  if (temperature_c == NULL) {
    return ESP_ERR_INVALID_ARG;
  }

  int64_t millivolt_sum = 0;
  for (int sample = 0; sample < TEMP_SENSOR_SAMPLE_COUNT; sample++) {
    int raw_value = 0;
    esp_err_t error = adc_oneshot_read(temp_sensor_adc_handle,
                                       TEMP_SENSOR_ADC_CHANNEL, &raw_value);
    if (error != ESP_OK) {
      return error;
    }

    int millivolts = 0;
    if (temp_sensor_cali_enabled) {
      error = adc_cali_raw_to_voltage(temp_sensor_cali_handle, raw_value,
                                      &millivolts);
      if (error != ESP_OK) {
        return error;
      }
    } else {
      /* Fall back to a linear estimate spanning the configured attenuation
       * range when no calibration scheme could be created. */
      millivolts = (int)((raw_value * 2500) / 4095);
    }

    millivolt_sum += millivolts;
  }

  const float average_mv = (float)millivolt_sum / TEMP_SENSOR_SAMPLE_COUNT;
  *temperature_c = (average_mv - TEMP_SENSOR_TMP36_OFFSET_MV) /
                    TEMP_SENSOR_TMP36_SCALE_MV_PER_C;

  return ESP_OK;
}
