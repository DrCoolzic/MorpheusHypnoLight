/**
 * @file command_tcp.h
 * @brief Wi-Fi TCP command server for Morpheus HypnoLight.
 *
 * Implements the Wi-Fi command transport described in
 * `doc/communication_protocol.md`: a single persistent TCP connection,
 * length-prefixed framing, reusing the same opcode dispatch core as BLE
 * (`command_dispatch_process()`). The server is started automatically when
 * Wi-Fi connects and stopped when it disconnects, by subscribing to Wi-Fi state
 * changes via `wifi_manager`.
 */

#pragma once

#include "esp_err.h"

/**
 * @brief Register with wifi_manager so the TCP command server is
 * automatically started/stopped as the Wi-Fi connection state changes.
 *
 * Must be called once at startup, after `wifi_manager_init()`.
 *
 * @return ESP_OK on success.
 */
esp_err_t command_tcp_init(void);
