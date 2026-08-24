/**
 * @file ota_manager.h
 * @brief OTA firmware update manager for Morpheus HypnoLight.
 *
 * Receives a complete firmware image over the command transport and writes it
 * to the next OTA app partition using ESP-IDF's app_update component.
 */

#pragma once

#include <stddef.h>
#include <stdint.h>

#include "esp_err.h"

#ifdef __cplusplus
extern "C" {
#endif

/**
 * @brief Initialize the OTA manager.
 *
 * Called once during app_main before any OTA command is handled.
 *
 * @return ESP_OK.
 */
esp_err_t ota_manager_init(void);

/**
 * @brief Start a new OTA update session.
 *
 * Selects the next OTA app partition and prepares it to receive a new image.
 *
 * @param[in] total_size Total size of the new firmware image, in bytes.
 * @return ESP_OK on success, ESP_ERR_INVALID_STATE if an update is already in
 *         progress, ESP_ERR_NOT_FOUND if no OTA partition is available,
 *         ESP_ERR_INVALID_SIZE if the image is too large, or an underlying
 *         error from @c esp_ota_begin.
 */
esp_err_t ota_manager_start(uint32_t total_size);

/**
 * @brief Write a chunk of the OTA image at a sequential offset.
 *
 * @param[in] offset Byte offset within the image for this chunk. Must be the
 *            next expected offset (i.e. the cumulative number of bytes already
 *            written).
 * @param[in] data Chunk data.
 * @param[in] len Number of bytes in @p data.
 * @return ESP_OK on success, ESP_ERR_INVALID_STATE if no OTA session is in
 *         progress, ESP_ERR_INVALID_ARG if the offset is not sequential,
 *         ESP_ERR_INVALID_SIZE if the chunk would overflow the declared image,
 *         or an underlying error from @c esp_ota_write.
 */
esp_err_t ota_manager_write(uint32_t offset, const uint8_t *data, size_t len);

/**
 * @brief Finalize and commit the OTA update.
 *
 * Validates the received image, sets it as the next boot partition and
 * restarts the device. This function does not return on success.
 *
 * @return ESP_OK only if the function does not restart (should not happen),
 *         otherwise an error code indicating why the update could not be
 *         committed.
 */
esp_err_t ota_manager_commit(void);

#ifdef __cplusplus
}
#endif
