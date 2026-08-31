/**
 * @file command_dispatch.c
 * @brief Transport-agnostic Morpheus HypnoLight command dispatch.
 */

#include "command_dispatch.h"

#include <stdbool.h>
#include <stdio.h>
#include <string.h>

#include "esp_err.h"
#include "fan_control.h"
#include "led_control.h"
#include "ota_manager.h"
#include "sequence.h"
#include "thermal_control.h"
#include "wifi_manager.h"

/** @brief Hard-coded firmware version reported by the 0x50 GET_VERSION command.
 */
#define MHL_FIRMWARE_VERSION_MAJOR 1U
#define MHL_FIRMWARE_VERSION_MINOR 0U
#define MHL_FIRMWARE_VERSION_PATCH 0U
#define MHL_FIRMWARE_VERSION_BUILD 1U

const char *mhl_get_version_str(void) {
  static char version[32];
  (void)snprintf(version, sizeof(version), "%u.%u.%u.%u",
                 (unsigned int)MHL_FIRMWARE_VERSION_MAJOR,
                 (unsigned int)MHL_FIRMWARE_VERSION_MINOR,
                 (unsigned int)MHL_FIRMWARE_VERSION_PATCH,
                 (unsigned int)MHL_FIRMWARE_VERSION_BUILD);
  return version;
}

/** @brief Buffer size for a complete compact sequence transfer. */
#define MHL_TRANSFER_BUFFER_SIZE (14U + 112U * SEQUENCE_MAX_STEPS)

/** @brief Buffer size for a single-step compact update (header + one step). */
#define MHL_UPDATE_BUFFER_SIZE (14U + 112U)

static uint8_t transfer_buffer[MHL_TRANSFER_BUFFER_SIZE];
static uint8_t update_buffer[MHL_UPDATE_BUFFER_SIZE];

static uint32_t transfer_expected = 0U;
static uint8_t update_step_index = 0U;
static uint16_t update_expected = 0U;
static bool update_in_progress = false;

/**
 * @brief Decode a little-endian uint16_t from the given buffer.
 */
static uint16_t read_u16_le(const uint8_t *data) {
  return (uint16_t)data[0] | ((uint16_t)data[1] << 8U);
}

/**
 * @brief Decode a little-endian uint32_t from the given buffer.
 */
static uint32_t read_u32_le(const uint8_t *data) {
  return (uint32_t)data[0] | ((uint32_t)data[1] << 8U) |
         ((uint32_t)data[2] << 16U) | ((uint32_t)data[3] << 24U);
}

/**
 * @brief Map an ESP-IDF error to a BLE status result byte.
 *
 * @param[in] err Error returned by a sequence or control call.
 * @param[in] validation_code Code used for validation/argument failures.
 * @param[in] apply_code Code used for load/apply failures.
 * @return Result byte to send in the status notification.
 */
static uint8_t map_esp_err(esp_err_t err, uint8_t validation_code,
                           uint8_t apply_code) {
  if (err == ESP_OK) {
    return 0x00U;
  }
  if (err == ESP_ERR_INVALID_ARG) {
    return validation_code;
  }
  return apply_code;
}

/**
 * @brief Stop playback, seek to zero, and turn all LEDs off.
 */
static void stop_playback(void) { (void)sequence_stop(); }

void command_dispatch_process(void *reply_ctx,
                              command_dispatch_reply_fn_t reply,
                              const uint8_t *data, uint16_t len) {
  if (reply == NULL || data == NULL || len == 0U) {
    return;
  }

  const uint8_t op = data[0];
  uint8_t result = 0x00U;
  uint8_t wifi_status_payload[8];
  bool send_wifi_status = false;
  uint8_t version_payload[6];
  bool send_version_status = false;
  uint8_t thermal_status_payload[6];
  bool send_thermal_status = false;

  switch (op) {
  case 0x01U: /* PLAY */
    result = map_esp_err(sequence_play(), 0xFFU, 0xFFU);
    break;

  case 0x02U: /* PAUSE */
    result = map_esp_err(sequence_pause(), 0xFFU, 0xFFU);
    break;

  case 0x03U: /* STOP */
    stop_playback();
    result = 0x00U;
    break;

  case 0x04U: /* SEEK */
    if (len < 5U) {
      result = 0x02U;
    } else {
      const uint32_t position_ms = read_u32_le(&data[1]);
      result = map_esp_err(sequence_seek(position_ms), 0x02U, 0xFFU);
    }
    break;

  case 0x05U: /* BRIGHTNESS */
    if (len < 2U || data[1] > 100U) {
      result = 0x02U;
    } else {
      const float brightness = (float)data[1] / 100.0f;
      result = map_esp_err(led_control_set_global_brightness(brightness), 0x02U,
                           0xFFU);
    }
    break;

  case 0x06U: /* SET_MODE */
    if (len < 2U || data[1] > 1U) {
      result = 0x02U;
    } else {
      sequence_set_mode(data[1] == 0U ? SEQUENCE_MODE_PLAYER
                                      : SEQUENCE_MODE_EDITOR);
      result = 0x00U;
    }
    break;

  case 0x10U: /* LOAD_START */
    if (len < 5U) {
      result = 0x02U;
    } else {
      const uint32_t size = read_u32_le(&data[1]);
      if (size > MHL_TRANSFER_BUFFER_SIZE) {
        result = 0x03U;
      } else {
        transfer_expected = size;
        update_in_progress = false;
        result = 0x00U;
      }
    }
    break;

  case 0x11U: { /* LOAD_CHUNK */
    if (len < 3U) {
      result = 0x02U;
      break;
    }
    const uint16_t offset = read_u16_le(&data[1]);
    const uint16_t payload_len = len - 3U;
    if ((uint32_t)offset + payload_len > transfer_expected) {
      result = 0x03U;
    } else {
      memcpy(&transfer_buffer[offset], &data[3], payload_len);
      result = 0x00U;
    }
    break;
  }

  case 0x12U: /* LOAD_COMMIT */
    if (transfer_expected == 0U) {
      result = 0x04U;
    } else {
      const esp_err_t err =
          sequence_load_compact(transfer_buffer, transfer_expected);
      result = map_esp_err(err, 0x04U, 0x05U);
    }
    break;

  case 0x20U: /* UPDATE_STEP_START */
    if (len < 4U) {
      result = 0x02U;
    } else {
      const uint16_t size = read_u16_le(&data[2]);
      if (size > MHL_UPDATE_BUFFER_SIZE) {
        result = 0x03U;
      } else {
        update_step_index = data[1];
        update_expected = size;
        update_in_progress = true;
        result = 0x00U;
      }
    }
    break;

  case 0x21U: { /* UPDATE_STEP_CHUNK */
    if (len < 3U) {
      result = 0x02U;
      break;
    }
    const uint16_t offset = read_u16_le(&data[1]);
    const uint16_t payload_len = len - 3U;
    if (!update_in_progress ||
        (uint32_t)offset + payload_len > update_expected) {
      result = 0x03U;
    } else {
      memcpy(&update_buffer[offset], &data[3], payload_len);
      result = 0x00U;
    }
    break;
  }

  case 0x22U: { /* UPDATE_STEP_COMMIT */
    if (!update_in_progress) {
      result = 0x02U;
      break;
    }
    sequence_step_t temp;
    uint32_t count = 0U;
    esp_err_t err = sequence_decode_compact(update_buffer, update_expected,
                                            &temp, 1U, &count);
    if (err != ESP_OK || count != 1U) {
      result = 0x04U;
    } else {
      err = sequence_replace_step(update_step_index, &temp);
      result = map_esp_err(err, 0x04U, 0x05U);
    }
    update_in_progress = false;
    break;
  }

  case 0x30U: { /* WIFI_SET_CREDENTIALS */
    if (len < 2U) {
      result = 0x02U;
      break;
    }
    const uint8_t ssid_len = data[1];
    if (len < (uint16_t)(2U + ssid_len + 1U)) {
      result = 0x02U;
      break;
    }
    const uint8_t *ssid = &data[2];
    const uint8_t password_len = data[2U + ssid_len];
    if (len < (uint16_t)(2U + ssid_len + 1U + password_len)) {
      result = 0x02U;
      break;
    }
    const uint8_t *password = &data[2U + ssid_len + 1U];
    const esp_err_t err =
        wifi_manager_set_credentials(ssid, ssid_len, password, password_len);
    result = map_esp_err(err, 0x02U, 0xFFU);
    break;
  }

  case 0x31U: /* WIFI_CONNECT */
    result = map_esp_err(wifi_manager_connect(), 0x02U, 0xFFU);
    break;

  case 0x32U: /* WIFI_DISCONNECT */
    result = map_esp_err(wifi_manager_disconnect(), 0xFFU, 0xFFU);
    break;

  case 0x33U: { /* WIFI_GET_STATUS */
    wifi_mgr_status_t status;
    wifi_manager_get_status(&status);
    wifi_status_payload[0] = 0x33U;
    wifi_status_payload[1] = (uint8_t)status.state;
    memcpy(&wifi_status_payload[2], status.ip, sizeof(status.ip));
    wifi_status_payload[6] = (uint8_t)(status.port & 0xFFU);
    wifi_status_payload[7] = (uint8_t)((status.port >> 8) & 0xFFU);
    send_wifi_status = true;
    break;
  }

  case 0x40U: { /* OTA_START */
    if (len < 5U) {
      result = 0x02U;
    } else {
      const uint32_t total_size = read_u32_le(&data[1]);
      const esp_err_t err = ota_manager_start(total_size);
      if (err == ESP_OK) {
        result = 0x00U;
      } else if (err == ESP_ERR_INVALID_SIZE) {
        result = 0x03U;
      } else {
        result = 0xFFU;
      }
    }
    break;
  }

  case 0x41U: { /* OTA_CHUNK */
    if (len < 5U) {
      result = 0x02U;
      break;
    }
    const uint32_t offset = read_u32_le(&data[1]);
    const uint16_t payload_len = len - 5U;
    const esp_err_t err = ota_manager_write(offset, &data[5], payload_len);
    if (err == ESP_OK) {
      result = 0x00U;
    } else if (err == ESP_ERR_INVALID_ARG || err == ESP_ERR_INVALID_SIZE) {
      result = 0x03U;
    } else {
      result = 0xFFU;
    }
    break;
  }

  case 0x42U: { /* OTA_COMMIT */
    const esp_err_t err = ota_manager_commit();
    if (err == ESP_OK) {
      result = 0x00U;
    } else if (err == ESP_ERR_INVALID_SIZE || err == ESP_ERR_INVALID_STATE) {
      result = 0x04U;
    } else {
      result = 0xFFU;
    }
    break;
  }

  case 0x50U: { /* GET_VERSION */
    version_payload[0] = 0x50U;
    version_payload[1] = 0x00U;
    version_payload[2] = MHL_FIRMWARE_VERSION_MAJOR;
    version_payload[3] = MHL_FIRMWARE_VERSION_MINOR;
    version_payload[4] = MHL_FIRMWARE_VERSION_PATCH;
    version_payload[5] = MHL_FIRMWARE_VERSION_BUILD;
    send_version_status = true;
    break;
  }

  case 0x51U: { /* GET_THERMAL_STATUS */
    const int16_t temperature_c_x10 =
        (int16_t)(thermal_control_get_last_temperature_c() * 10.0f);
    const uint16_t fan_rpm = (uint16_t)fan_control_get_rpm();
    thermal_status_payload[0] = 0x51U;
    thermal_status_payload[1] = 0x00U;
    thermal_status_payload[2] = (uint8_t)(temperature_c_x10 & 0xFFU);
    thermal_status_payload[3] = (uint8_t)((temperature_c_x10 >> 8) & 0xFFU);
    thermal_status_payload[4] = (uint8_t)(fan_rpm & 0xFFU);
    thermal_status_payload[5] = (uint8_t)((fan_rpm >> 8) & 0xFFU);
    send_thermal_status = true;
    break;
  }

  default:
    result = 0x01U;
    break;
  }

  if (send_wifi_status) {
    reply(reply_ctx, wifi_status_payload, sizeof(wifi_status_payload));
  } else if (send_version_status) {
    reply(reply_ctx, version_payload, sizeof(version_payload));
  } else if (send_thermal_status) {
    reply(reply_ctx, thermal_status_payload, sizeof(thermal_status_payload));
  } else {
    const uint8_t status[2] = {op, result};
    reply(reply_ctx, status, sizeof(status));
  }
}
