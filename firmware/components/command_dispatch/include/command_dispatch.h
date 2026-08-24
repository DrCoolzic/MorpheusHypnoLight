/**
 * @file command_dispatch.h
 * @brief Transport-agnostic Morpheus HypnoLight command dispatch.
 *
 * This module decodes and executes the opcode-based command protocol shared
 * by all transports (BLE, Wi-Fi TCP, ...). See `doc/communication_protocol.md`
 * for the wire format. Each transport is responsible
 * for framing/de-framing messages and for delivering the raw payload to
 * `command_dispatch_process()`, along with a reply callback used to send the
 * 2-byte (or, for Wi-Fi status, 8-byte) status response back to the caller.
 */

#pragma once

#include <stdint.h>

/**
 * @brief Callback used by the dispatch core to send a status reply.
 *
 * @param[in] reply_ctx Opaque context supplied by the transport (e.g. a BLE
 *            connection handle or a TCP socket descriptor), passed through
 *            unmodified from command_dispatch_process().
 * @param[in] data Status payload bytes to send (2 bytes for a normal command
 *            status, 8 bytes for a Wi-Fi status notification).
 * @param[in] len Number of valid bytes in @p data.
 */
typedef void (*command_dispatch_reply_fn_t)(void *reply_ctx,
                                            const uint8_t *data, uint16_t len);

/**
 * @brief Process one decoded command message and reply via the given
 * callback.
 *
 * This function contains the transport-agnostic opcode handling previously
 * embedded in the BLE GATT access callback. It is safe to call from any
 * transport's own task/context; the underlying transfer/update state is not
 * re-entrant, so only one transport should be actively driving sequence or
 * step transfers at a time.
 *
 * @param[in] reply_ctx Opaque context forwarded to @p reply.
 * @param[in] reply Callback used to send the resulting status reply. Must not
 *            be NULL.
 * @param[in] data Raw command payload; `data[0]` is the opcode.
 * @param[in] len Number of valid bytes in @p data. Must be at least 1.
 */
void command_dispatch_process(void *reply_ctx,
                              command_dispatch_reply_fn_t reply,
                              const uint8_t *data, uint16_t len);

/**
 * @brief Return the firmware version as a dotted-decimal string.
 *
 * @return Pointer to a static buffer holding "major.minor.patch.build".
 */
const char *mhl_get_version_str(void);
