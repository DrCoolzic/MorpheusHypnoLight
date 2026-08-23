/**
 * @file wifi_manager.c
 * @brief Wi-Fi station provisioning and connection management.
 */

#include "wifi_manager.h"

#include <stdbool.h>
#include <string.h>

#include "esp_event.h"
#include "esp_log.h"
#include "esp_netif.h"
#include "esp_wifi.h"
#include "freertos/FreeRTOS.h"
#include "freertos/semphr.h"
#include "nvs_flash.h"

static const char *TAG = "wifi_manager";

#define WIFI_MGR_MAX_STATE_CALLBACKS 4U

static wifi_mgr_state_cb_t s_state_cbs[WIFI_MGR_MAX_STATE_CALLBACKS] = {NULL};
static wifi_mgr_status_t s_status = {
    .state = WIFI_MGR_STATE_DISCONNECTED,
    .ip = {0, 0, 0, 0},
    .port = 0U,
};
static SemaphoreHandle_t s_status_mutex = NULL;
static bool s_auto_connect_pending = false;

/**
 * @brief Update the shared status snapshot and invoke the registered
 * callback, if any, with the updated status.
 */
static void update_status(wifi_mgr_state_t state, const uint8_t *ip) {
  wifi_mgr_status_t snapshot;
  xSemaphoreTake(s_status_mutex, portMAX_DELAY);
  s_status.state = state;
  if (ip != NULL) {
    memcpy(s_status.ip, ip, sizeof(s_status.ip));
  } else {
    memset(s_status.ip, 0, sizeof(s_status.ip));
  }
  snapshot = s_status;
  xSemaphoreGive(s_status_mutex);

  for (size_t i = 0U; i < WIFI_MGR_MAX_STATE_CALLBACKS; i++) {
    if (s_state_cbs[i] != NULL) {
      s_state_cbs[i](&snapshot);
    }
  }
}

/**
 * @brief Combined Wi-Fi/IP event handler.
 */
static void wifi_event_handler(void *arg, esp_event_base_t event_base,
                               int32_t event_id, void *event_data) {
  (void)arg;

  if (event_base == WIFI_EVENT && event_id == WIFI_EVENT_STA_START) {
    if (s_auto_connect_pending) {
      s_auto_connect_pending = false;
      ESP_LOGI(TAG, "auto-connecting with stored credentials");
      update_status(WIFI_MGR_STATE_CONNECTING, NULL);
      esp_wifi_connect();
    }
  } else if (event_base == WIFI_EVENT &&
             event_id == WIFI_EVENT_STA_DISCONNECTED) {
    const wifi_mgr_state_t previous = s_status.state;
    ESP_LOGI(TAG, "disconnected (previous state=%d)", (int)previous);
    update_status(previous == WIFI_MGR_STATE_CONNECTING
                      ? WIFI_MGR_STATE_FAILED
                      : WIFI_MGR_STATE_DISCONNECTED,
                  NULL);
  } else if (event_base == IP_EVENT && event_id == IP_EVENT_STA_GOT_IP) {
    const ip_event_got_ip_t *got_ip = (const ip_event_got_ip_t *)event_data;
    const uint32_t ip_addr = got_ip->ip_info.ip.addr;
    const uint8_t ip[4] = {
        (uint8_t)(ip_addr & 0xFFU),
        (uint8_t)((ip_addr >> 8) & 0xFFU),
        (uint8_t)((ip_addr >> 16) & 0xFFU),
        (uint8_t)((ip_addr >> 24) & 0xFFU),
    };
    ESP_LOGI(TAG, "connected, ip=" IPSTR, IP2STR(&got_ip->ip_info.ip));
    update_status(WIFI_MGR_STATE_CONNECTED, ip);
  }
}

esp_err_t wifi_manager_init(uint16_t command_port) {
  s_status_mutex = xSemaphoreCreateMutex();
  if (s_status_mutex == NULL) {
    return ESP_ERR_NO_MEM;
  }
  s_status.port = command_port;

  esp_err_t ret = nvs_flash_init();
  if (ret == ESP_ERR_NVS_NO_FREE_PAGES ||
      ret == ESP_ERR_NVS_NEW_VERSION_FOUND) {
    ESP_ERROR_CHECK(nvs_flash_erase());
    ret = nvs_flash_init();
  }
  if (ret != ESP_OK && ret != ESP_ERR_INVALID_STATE) {
    return ret;
  }

  ESP_ERROR_CHECK(esp_netif_init());
  const esp_err_t loop_err = esp_event_loop_create_default();
  if (loop_err != ESP_OK && loop_err != ESP_ERR_INVALID_STATE) {
    ESP_ERROR_CHECK(loop_err);
  }
  esp_netif_create_default_wifi_sta();

  const wifi_init_config_t init_cfg = WIFI_INIT_CONFIG_DEFAULT();
  ESP_ERROR_CHECK(esp_wifi_init(&init_cfg));

  ESP_ERROR_CHECK(esp_event_handler_instance_register(
      WIFI_EVENT, ESP_EVENT_ANY_ID, &wifi_event_handler, NULL, NULL));
  ESP_ERROR_CHECK(esp_event_handler_instance_register(
      IP_EVENT, IP_EVENT_STA_GOT_IP, &wifi_event_handler, NULL, NULL));

  ESP_ERROR_CHECK(esp_wifi_set_mode(WIFI_MODE_STA));

  wifi_config_t existing_cfg = {0};
  if (esp_wifi_get_config(WIFI_IF_STA, &existing_cfg) == ESP_OK &&
      existing_cfg.sta.ssid[0] != 0) {
    ESP_LOGI(TAG, "stored credentials found for SSID '%s'",
             (const char *)existing_cfg.sta.ssid);
    s_auto_connect_pending = true;
  }

  ESP_ERROR_CHECK(esp_wifi_start());
  return ESP_OK;
}

esp_err_t wifi_manager_add_state_callback(wifi_mgr_state_cb_t cb) {
  if (cb == NULL) {
    return ESP_ERR_INVALID_ARG;
  }
  for (size_t i = 0U; i < WIFI_MGR_MAX_STATE_CALLBACKS; i++) {
    if (s_state_cbs[i] == NULL) {
      s_state_cbs[i] = cb;
      return ESP_OK;
    }
  }
  return ESP_ERR_NO_MEM;
}

esp_err_t wifi_manager_set_credentials(const uint8_t *ssid, uint8_t ssid_len,
                                       const uint8_t *password,
                                       uint8_t password_len) {
  if (ssid == NULL || password == NULL || ssid_len == 0U ||
      ssid_len > sizeof(((wifi_sta_config_t *)0)->ssid) ||
      password_len > sizeof(((wifi_sta_config_t *)0)->password)) {
    return ESP_ERR_INVALID_ARG;
  }

  wifi_config_t wifi_cfg = {0};
  memcpy(wifi_cfg.sta.ssid, ssid, ssid_len);
  memcpy(wifi_cfg.sta.password, password, password_len);
  wifi_cfg.sta.threshold.authmode = WIFI_AUTH_OPEN;

  esp_wifi_disconnect();
  const esp_err_t set_err = esp_wifi_set_config(WIFI_IF_STA, &wifi_cfg);
  if (set_err != ESP_OK) {
    return set_err;
  }

  update_status(WIFI_MGR_STATE_CONNECTING, NULL);
  return esp_wifi_connect();
}

esp_err_t wifi_manager_connect(void) {
  wifi_config_t existing_cfg = {0};
  if (esp_wifi_get_config(WIFI_IF_STA, &existing_cfg) != ESP_OK ||
      existing_cfg.sta.ssid[0] == 0) {
    return ESP_ERR_NOT_FOUND;
  }
  update_status(WIFI_MGR_STATE_CONNECTING, NULL);
  return esp_wifi_connect();
}

esp_err_t wifi_manager_disconnect(void) {
  const esp_err_t err = esp_wifi_disconnect();
  update_status(WIFI_MGR_STATE_DISCONNECTED, NULL);
  return err;
}

void wifi_manager_get_status(wifi_mgr_status_t *out) {
  if (out == NULL) {
    return;
  }
  xSemaphoreTake(s_status_mutex, portMAX_DELAY);
  *out = s_status;
  xSemaphoreGive(s_status_mutex);
}
