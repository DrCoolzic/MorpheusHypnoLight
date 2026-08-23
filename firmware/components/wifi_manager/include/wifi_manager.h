/**
 * @file wifi_manager.h
 * @brief Wi-Fi station provisioning and connection management.
 *
 * This module stores Wi-Fi credentials in NVS, drives the ESP-IDF Wi-Fi
 * station state machine, and reports connection state changes (disconnected,
 * connecting, connected with IP, failed) to an optional callback. It is used
 * by the BLE provisioning opcodes (`0x30`-`0x33`, see `doc/ble_protocol.md`)
 * and, in a later step, by the Wi-Fi TCP command transport
 * (`doc/wifi_protocol.md`).
 */

#pragma once

#include <stdint.h>

#include "esp_err.h"

/**
 * @brief Wi-Fi connection state, matching the values used in the BLE Wi-Fi
 * status notification payload.
 */
typedef enum {
  WIFI_MGR_STATE_DISCONNECTED = 0x00,
  WIFI_MGR_STATE_CONNECTING = 0x01,
  WIFI_MGR_STATE_CONNECTED = 0x02,
  WIFI_MGR_STATE_FAILED = 0x03,
} wifi_mgr_state_t;

/**
 * @brief Current Wi-Fi connection status.
 */
typedef struct {
  wifi_mgr_state_t state;
  uint8_t ip[4]; /**< IPv4 address octets, all zero if not connected. */
  uint16_t port; /**< TCP command port, valid regardless of state. */
} wifi_mgr_status_t;

/**
 * @brief Callback invoked whenever the Wi-Fi connection state changes.
 *
 * @param[in] status Current status snapshot, valid only for the duration of
 *            the call.
 */
typedef void (*wifi_mgr_state_cb_t)(const wifi_mgr_status_t *status);

/**
 * @brief Initialize the Wi-Fi station driver and attempt to reconnect using
 * any credentials already stored in NVS.
 *
 * Must be called once at startup, after `nvs_flash_init()` has succeeded
 * (this function performs its own defensive NVS initialization if needed).
 *
 * @param[in] command_port TCP port that will be used by the Wi-Fi command
 *            server (reported in the status payload; the server itself is
 *            implemented separately).
 * @return ESP_OK on success.
 */
esp_err_t wifi_manager_init(uint16_t command_port);

/**
 * @brief Register a callback to be invoked on every Wi-Fi state change.
 *
 * Up to WIFI_MGR_MAX_STATE_CALLBACKS callbacks may be registered (e.g. one
 * for BLE status notifications, one to start/stop the TCP command server).
 * Callbacks cannot be unregistered; this is sufficient since all current
 * subscribers are registered once at startup and live for the process
 * lifetime.
 *
 * @param[in] cb Callback function. Must not be NULL.
 * @return ESP_OK on success, ESP_ERR_NO_MEM if the callback table is full.
 */
esp_err_t wifi_manager_add_state_callback(wifi_mgr_state_cb_t cb);

/**
 * @brief Store new Wi-Fi credentials in NVS and attempt to connect.
 *
 * @param[in] ssid SSID bytes (not necessarily NUL-terminated).
 * @param[in] ssid_len Number of valid bytes in @p ssid (max 32).
 * @param[in] password Password bytes (not necessarily NUL-terminated).
 * @param[in] password_len Number of valid bytes in @p password (max 64).
 * @return ESP_OK if the credentials were accepted and a connection attempt
 *         was started, ESP_ERR_INVALID_ARG if a length is out of range.
 */
esp_err_t wifi_manager_set_credentials(const uint8_t *ssid, uint8_t ssid_len,
                                       const uint8_t *password,
                                       uint8_t password_len);

/**
 * @brief (Re)attempt to connect using the credentials currently stored in
 * NVS.
 *
 * @return ESP_OK if a connection attempt was started, ESP_ERR_NOT_FOUND if
 *         no credentials are stored.
 */
esp_err_t wifi_manager_connect(void);

/**
 * @brief Disconnect from Wi-Fi. Stored credentials are kept.
 *
 * @return ESP_OK on success.
 */
esp_err_t wifi_manager_disconnect(void);

/**
 * @brief Get a snapshot of the current Wi-Fi connection status.
 *
 * @param[out] out Destination for the status snapshot. Must not be NULL.
 */
void wifi_manager_get_status(wifi_mgr_status_t *out);
