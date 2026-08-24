/**
 * @file ota_manager.c
 * @brief ESP-IDF OTA implementation for the Morpheus HypnoLight device.
 */

#include "ota_manager.h"

#include <string.h>

#include "esp_log.h"
#include "esp_ota_ops.h"
#include "esp_partition.h"
#include "esp_system.h"

static const char *TAG = "ota_manager";

static const esp_partition_t *s_ota_partition = NULL;
static esp_ota_handle_t s_ota_handle = 0;
static uint32_t s_ota_expected = 0;
static uint32_t s_ota_received = 0;
static bool s_ota_in_progress = false;

esp_err_t ota_manager_init(void) {
  s_ota_in_progress = false;
  s_ota_handle = 0;
  s_ota_partition = NULL;
  s_ota_expected = 0;
  s_ota_received = 0;
  return ESP_OK;
}

esp_err_t ota_manager_start(uint32_t total_size) {
  if (s_ota_in_progress) {
    ESP_LOGW(TAG, "OTA already in progress");
    return ESP_ERR_INVALID_STATE;
  }

  s_ota_partition = esp_ota_get_next_update_partition(NULL);
  if (s_ota_partition == NULL) {
    ESP_LOGE(TAG, "No OTA update partition available");
    return ESP_ERR_NOT_FOUND;
  }

  if (total_size > s_ota_partition->size) {
    ESP_LOGE(TAG, "OTA image size %lu exceeds partition size %lu",
             (unsigned long)total_size, (unsigned long)s_ota_partition->size);
    return ESP_ERR_INVALID_SIZE;
  }

  esp_err_t err = esp_ota_begin(s_ota_partition, total_size, &s_ota_handle);
  if (err != ESP_OK) {
    ESP_LOGE(TAG, "esp_ota_begin failed: %d", (int)err);
    return err;
  }

  s_ota_in_progress = true;
  s_ota_expected = total_size;
  s_ota_received = 0;
  ESP_LOGI(TAG, "OTA started: %lu bytes", (unsigned long)total_size);
  return ESP_OK;
}

esp_err_t ota_manager_write(uint32_t offset, const uint8_t *data, size_t len) {
  if (!s_ota_in_progress) {
    return ESP_ERR_INVALID_STATE;
  }

  if (offset != s_ota_received) {
    ESP_LOGE(TAG, "OTA chunk offset %lu does not match expected %lu",
             (unsigned long)offset, (unsigned long)s_ota_received);
    return ESP_ERR_INVALID_ARG;
  }

  if ((uint32_t)len > s_ota_expected - s_ota_received) {
    ESP_LOGE(TAG, "OTA chunk would exceed expected image size");
    return ESP_ERR_INVALID_SIZE;
  }

  esp_err_t err = esp_ota_write(s_ota_handle, data, len);
  if (err != ESP_OK) {
    ESP_LOGE(TAG, "esp_ota_write failed: %d", (int)err);
    return err;
  }

  s_ota_received += (uint32_t)len;
  return ESP_OK;
}

esp_err_t ota_manager_commit(void) {
  if (!s_ota_in_progress) {
    return ESP_ERR_INVALID_STATE;
  }

  if (s_ota_received != s_ota_expected) {
    ESP_LOGE(TAG, "OTA image incomplete: %lu / %lu bytes",
             (unsigned long)s_ota_received, (unsigned long)s_ota_expected);
    return ESP_ERR_INVALID_SIZE;
  }

  esp_err_t err = esp_ota_end(s_ota_handle);
  if (err != ESP_OK) {
    s_ota_in_progress = false;
    ESP_LOGE(TAG, "esp_ota_end failed: %d", (int)err);
    return err;
  }

  err = esp_ota_set_boot_partition(s_ota_partition);
  if (err != ESP_OK) {
    s_ota_in_progress = false;
    ESP_LOGE(TAG, "esp_ota_set_boot_partition failed: %d", (int)err);
    return err;
  }

  ESP_LOGI(TAG, "OTA committed, restarting into new firmware");
  esp_restart();
  /* esp_restart does not return. */
}
