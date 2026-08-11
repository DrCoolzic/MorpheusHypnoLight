/**
 * @file ble.h
 * @brief BLE GATT interface for Morpheus HypnoLight.
 */

#pragma once

#include "esp_err.h"

/**
 * @brief Connection state callback signature.
 *
 * @param[in] connected true when a BLE central has connected, false on
 *            disconnect.
 */
typedef void (*ble_connection_cb_t)(bool connected);

/**
 * @brief Register a callback to be called on BLE connect / disconnect.
 *
 * This should be called before ble_init(). Only one callback is supported; a
 * second call will replace the previously registered one.
 *
 * @param[in] cb Callback function, or NULL to disable notifications.
 */
void ble_set_connection_callback(ble_connection_cb_t cb);

/**
 * @brief Initialize the NimBLE peripheral and start advertising.
 *
 * This function starts the NimBLE host task, registers the Morpheus GATT
 * service, and begins connectable advertising under the name "HypnoLight".
 * It must be called after the sequence engine is initialized.
 *
 * @return ESP_OK on success.
 */
esp_err_t ble_init(void);
