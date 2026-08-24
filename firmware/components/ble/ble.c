/**
 * @file ble.c
 * @brief NimBLE peripheral GATT server for HypnoLight sequence transfer.
 */

#include "ble.h"

#include <stdbool.h>
#include <stdint.h>
#include <string.h>

#include "command_dispatch.h"
#include "esp_err.h"
#include "esp_log.h"
#include "host/ble_gap.h"
#include "host/ble_gatt.h"
#include "host/ble_hs.h"
#include "host/ble_hs_mbuf.h"
#include "host/ble_uuid.h"
#include "nimble/nimble_port.h"
#include "nimble/nimble_port_freertos.h"
#include "nvs_flash.h"
#include "os/os_mbuf.h"
#include "services/gap/ble_svc_gap.h"
#include "services/gatt/ble_svc_gatt.h"
#include "wifi_manager.h"

/** @brief Log tag for the BLE component. */
#define MHL_TAG "mhl_ble"

/** @brief 128-bit service and characteristic UUID base. */
#define MHL_SVC_UUID128                                                        \
  0x00, 0x00, 0xa6, 0xc2, 0xb5, 0xa1, 0x15, 0x8f, 0x02, 0xaf, 0x25, 0x4f,      \
      0xc0, 0x8b, 0xc3, 0xd4
#define MHL_CMD_UUID128                                                        \
  0x01, 0x00, 0xa6, 0xc2, 0xb5, 0xa1, 0x15, 0x8f, 0x02, 0xaf, 0x25, 0x4f,      \
      0xc0, 0x8b, 0xc3, 0xd4
#define MHL_STATUS_UUID128                                                     \
  0x02, 0x00, 0xa6, 0xc2, 0xb5, 0xa1, 0x15, 0x8f, 0x02, 0xaf, 0x25, 0x4f,      \
      0xc0, 0x8b, 0xc3, 0xd4

/** @brief Maximum GATT write length (ATT maximum payload). */
#define MHL_BLE_MAX_WRITE_LEN 517U

/** @brief Maximum size of a status notification payload (command status is
 * 2 bytes; the future Wi-Fi status notification is 8 bytes). */
#define MHL_BLE_STATUS_MAX_LEN 8U

static const ble_uuid128_t mhl_service_uuid = BLE_UUID128_INIT(MHL_SVC_UUID128);
static const ble_uuid128_t mhl_command_uuid = BLE_UUID128_INIT(MHL_CMD_UUID128);
static const ble_uuid128_t mhl_status_uuid =
    BLE_UUID128_INIT(MHL_STATUS_UUID128);

static uint16_t status_attr_handle;
static uint16_t command_attr_handle;

/** @brief Optional callback to notify the application of connect/disconnect. */
static ble_connection_cb_t s_connection_cb = NULL;

/** @brief Currently connected central's handle, or BLE_HS_CONN_HANDLE_NONE. */
static uint16_t s_conn_handle = BLE_HS_CONN_HANDLE_NONE;

static uint8_t command_rx_buffer[MHL_BLE_MAX_WRITE_LEN];
static uint8_t last_status[MHL_BLE_STATUS_MAX_LEN] = {0};
static uint16_t last_status_len = 0U;

/**
 * @brief Reply callback passed to command_dispatch_process().
 *
 * Sends the status payload as a notification on the status characteristic to
 * the connection handle carried in @p reply_ctx.
 *
 * @param[in] reply_ctx Connection handle, stored as a pointer-sized value.
 * @param[in] data Status payload bytes (see command_dispatch.h).
 * @param[in] len Number of valid bytes in @p data; must not exceed
 *            MHL_BLE_STATUS_MAX_LEN.
 */
static void mhl_reply_cb(void *reply_ctx, const uint8_t *data, uint16_t len) {
  const uint16_t conn = (uint16_t)(uintptr_t)reply_ctx;
  if (conn == BLE_HS_CONN_HANDLE_NONE) {
    ESP_LOGI(MHL_TAG, "status dropped, no conn");
    return;
  }
  if (len > MHL_BLE_STATUS_MAX_LEN) {
    ESP_LOGE(MHL_TAG, "status payload too large: %u", len);
    return;
  }
  memcpy(last_status, data, len);
  last_status_len = len;
  struct os_mbuf *om = ble_hs_mbuf_from_flat(last_status, last_status_len);
  if (om == NULL) {
    ESP_LOGI(MHL_TAG, "status mbuf alloc failed");
    return;
  }
  const int rc = ble_gatts_notify_custom(conn, status_attr_handle, om);
  if (rc != 0) {
    os_mbuf_free_chain(om);
  }
  ESP_LOGI(MHL_TAG, "notify op=0x%02x len=%u rc=%d", data[0], len, rc);
}

/**
 * @brief Wi-Fi state-change callback registered with wifi_manager.
 *
 * Pushes an unsolicited Wi-Fi status notification to the currently connected
 * central, if any, using the same 8-byte payload format as the WIFI_GET_STATUS
 * reply (see doc/communication_protocol.md).
 */
static void mhl_on_wifi_state_changed(const wifi_mgr_status_t *status) {
  const uint8_t payload[8] = {
      0x33U,
      (uint8_t)status->state,
      status->ip[0],
      status->ip[1],
      status->ip[2],
      status->ip[3],
      (uint8_t)(status->port & 0xFFU),
      (uint8_t)((status->port >> 8) & 0xFFU),
  };
  mhl_reply_cb((void *)(uintptr_t)s_conn_handle, payload, sizeof(payload));
}

/**
 * @brief GATT access callback for the command and status characteristics.
 */
static int mhl_access_cb(uint16_t conn, uint16_t attr_handle,
                         struct ble_gatt_access_ctxt *ctxt, void *arg) {
  (void)arg;

  if (attr_handle == command_attr_handle) {
    if (ctxt->op != BLE_GATT_ACCESS_OP_WRITE_CHR) {
      return BLE_ATT_ERR_WRITE_NOT_PERMITTED;
    }

    const uint16_t len = OS_MBUF_PKTLEN(ctxt->om);
    ESP_LOGI(MHL_TAG, "command write conn=%u attr=%u len=%u", conn, attr_handle,
             len);
    if (len == 0U || len > MHL_BLE_MAX_WRITE_LEN) {
      const uint8_t invalid_status[2] = {0x00U, 0x02U};
      mhl_reply_cb((void *)(uintptr_t)conn, invalid_status,
                   sizeof(invalid_status));
      return BLE_ATT_ERR_INVALID_ATTR_VALUE_LEN;
    }

    const int copy_rc = os_mbuf_copydata(ctxt->om, 0, len, command_rx_buffer);
    if (copy_rc != 0) {
      ESP_LOGE(MHL_TAG, "copydata failed: %d", copy_rc);
      return BLE_ATT_ERR_UNLIKELY;
    }

    command_dispatch_process((void *)(uintptr_t)conn, mhl_reply_cb,
                             command_rx_buffer, len);
    return 0;
  }

  if (attr_handle == status_attr_handle) {
    if (ctxt->op != BLE_GATT_ACCESS_OP_READ_CHR) {
      return BLE_ATT_ERR_READ_NOT_PERMITTED;
    }
    if (os_mbuf_append(ctxt->om, last_status, last_status_len) != 0) {
      return BLE_ATT_ERR_INSUFFICIENT_RES;
    }
    return 0;
  }

  return BLE_ATT_ERR_UNLIKELY;
}

static const struct ble_gatt_svc_def mhl_services[] = {
    {
        .type = BLE_GATT_SVC_TYPE_PRIMARY,
        .uuid = &mhl_service_uuid.u,
        .characteristics =
            (struct ble_gatt_chr_def[]){
                {
                    .uuid = &mhl_command_uuid.u,
                    .access_cb = mhl_access_cb,
                    .flags = BLE_GATT_CHR_F_WRITE | BLE_GATT_CHR_F_WRITE_NO_RSP,
                    .val_handle = &command_attr_handle,
                },
                {
                    .uuid = &mhl_status_uuid.u,
                    .access_cb = mhl_access_cb,
                    .flags = BLE_GATT_CHR_F_READ | BLE_GATT_CHR_F_NOTIFY,
                    .val_handle = &status_attr_handle,
                },
                {0},
            },
    },
    {0},
};

/**
 * @brief Register the Morpheus GATT services with the NimBLE host.
 */
static int mhl_gatt_svr_init(void) {
  int rc = ble_gatts_count_cfg(mhl_services);
  if (rc != 0) {
    ESP_LOGE(MHL_TAG, "ble_gatts_count_cfg failed %d", rc);
    return rc;
  }
  rc = ble_gatts_add_svcs(mhl_services);
  if (rc != 0) {
    ESP_LOGE(MHL_TAG, "ble_gatts_add_svcs failed %d", rc);
    return rc;
  }
  ESP_LOGI(MHL_TAG, "Morpheus GATT services registered");
  return 0;
}

/**
 * @brief GAP event handler for advertising and connection events.
 */
void ble_set_connection_callback(ble_connection_cb_t cb) {
  s_connection_cb = cb;
}

static int mhl_gap_event(struct ble_gap_event *event, void *arg);

/**
 * @brief Start connectable advertising after host sync.
 */
static void mhl_start_advertise(void) {
  struct ble_hs_adv_fields fields = {0};
  const char *name = "HypnoLight";
  fields.name = (uint8_t *)name;
  fields.name_len = (uint8_t)strlen(name);
  fields.name_is_complete = 1;

  int rc = ble_gap_adv_set_fields(&fields);
  if (rc != 0) {
    ESP_LOGE(MHL_TAG, "adv set fields failed %d", rc);
    return;
  }

  struct ble_gap_adv_params adv_params = {0};
  adv_params.conn_mode = BLE_GAP_CONN_MODE_UND;
  adv_params.disc_mode = BLE_GAP_DISC_MODE_GEN;
  adv_params.itvl_min = 0x20; /* 20 ms */
  adv_params.itvl_max = 0x80; /* 80 ms */

  rc = ble_gap_adv_start(BLE_OWN_ADDR_PUBLIC, NULL, BLE_HS_FOREVER, &adv_params,
                         mhl_gap_event, NULL);
  if (rc != 0) {
    ESP_LOGE(MHL_TAG, "adv start failed %d", rc);
  }
}

/**
 * @brief Restart advertising after disconnect or failed connect.
 */
static int mhl_gap_event(struct ble_gap_event *event, void *arg) {
  (void)arg;

  switch (event->type) {
  case BLE_GAP_EVENT_CONNECT:
    if (event->connect.status == 0) {
      ESP_LOGI(MHL_TAG, "connected");
      s_conn_handle = event->connect.conn_handle;
      if (s_connection_cb != NULL) {
        s_connection_cb(true);
      }
    } else {
      ESP_LOGE(MHL_TAG, "connection failed; restarting advertising");
      mhl_start_advertise();
    }
    break;

  case BLE_GAP_EVENT_DISCONNECT:
    ESP_LOGI(MHL_TAG, "disconnect; restarting advertising");
    s_conn_handle = BLE_HS_CONN_HANDLE_NONE;
    mhl_start_advertise();
    if (s_connection_cb != NULL) {
      s_connection_cb(false);
    }
    break;

  default:
    break;
  }
  return 0;
}

/**
 * @brief NimBLE host reset callback.
 */
static void mhl_on_reset(int reason) {
  ESP_LOGI(MHL_TAG, "reset reason %d", reason);
}

/**
 * @brief NimBLE host sync callback: start advertising.
 */
static void mhl_on_sync(void) { mhl_start_advertise(); }

/**
 * @brief NimBLE host task entry point.
 */
static void mhl_host_task(void *param) {
  (void)param;
  nimble_port_run();
  nimble_port_freertos_deinit();
}

esp_err_t ble_init(void) {
  esp_err_t ret = nvs_flash_init();
  if (ret == ESP_ERR_NVS_NO_FREE_PAGES ||
      ret == ESP_ERR_NVS_NEW_VERSION_FOUND) {
    ESP_ERROR_CHECK(nvs_flash_erase());
    ret = nvs_flash_init();
  }
  ESP_ERROR_CHECK(ret);

  ret = nimble_port_init();
  if (ret != ESP_OK) {
    ESP_LOGE(MHL_TAG, "nimble_port_init failed %d", ret);
    return ret;
  }

  ble_hs_cfg.reset_cb = mhl_on_reset;
  ble_hs_cfg.sync_cb = mhl_on_sync;

  ble_svc_gap_init();
  ble_svc_gatt_init();
  int gatt_rc = mhl_gatt_svr_init();
  if (gatt_rc != 0) {
    ESP_LOGE(MHL_TAG, "GATT server registration failed");
    return ESP_FAIL;
  }

  const int rc = ble_svc_gap_device_name_set("HypnoLight");
  if (rc != 0) {
    ESP_LOGE(MHL_TAG, "device name set failed %d", rc);
    return ESP_FAIL;
  }

  nimble_port_freertos_init(mhl_host_task);

  ESP_ERROR_CHECK(wifi_manager_add_state_callback(mhl_on_wifi_state_changed));

  return ESP_OK;
}
