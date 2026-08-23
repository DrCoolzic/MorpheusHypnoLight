/**
 * @file command_tcp.c
 * @brief Wi-Fi TCP command server for Morpheus HypnoLight.
 */

#include "command_tcp.h"

#include <errno.h>
#include <stdbool.h>
#include <stdint.h>
#include <string.h>

#include "command_dispatch.h"
#include "esp_log.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "lwip/sockets.h"
#include "wifi_manager.h"

static const char *TAG = "command_tcp";

/** @brief Maximum framed message size (large enough for sizeable
 * LOAD_CHUNK/UPDATE_STEP_CHUNK payloads without the BLE ATT MTU limit). */
#define COMMAND_TCP_MAX_MSG_LEN 4096U

static TaskHandle_t s_server_task = NULL;
static int s_listen_fd = -1;
static int s_client_fd = -1;
static volatile bool s_running = false;
static uint8_t s_rx_buffer[COMMAND_TCP_MAX_MSG_LEN];

/**
 * @brief Read exactly @p len bytes from @p fd, handling short reads.
 *
 * @return true on success, false on error or orderly shutdown.
 */
static bool recv_all(int fd, uint8_t *buf, size_t len) {
  size_t received = 0U;
  while (received < len) {
    const ssize_t n = recv(fd, &buf[received], len - received, 0);
    if (n <= 0) {
      return false;
    }
    received += (size_t)n;
  }
  return true;
}

/**
 * @brief Write exactly @p len bytes to @p fd, handling short writes.
 *
 * @return true on success, false on error.
 */
static bool send_all(int fd, const uint8_t *buf, size_t len) {
  size_t sent = 0U;
  while (sent < len) {
    const ssize_t n = send(fd, &buf[sent], len - sent, 0);
    if (n <= 0) {
      return false;
    }
    sent += (size_t)n;
  }
  return true;
}

/**
 * @brief Reply callback passed to command_dispatch_process() for TCP
 * clients: sends a 2-byte little-endian length prefix followed by the
 * payload on the client socket carried in @p reply_ctx.
 */
static void tcp_reply_cb(void *reply_ctx, const uint8_t *data, uint16_t len) {
  const int fd = (int)(intptr_t)reply_ctx;
  const uint8_t header[2] = {
      (uint8_t)(len & 0xFFU),
      (uint8_t)((len >> 8) & 0xFFU),
  };
  if (!send_all(fd, header, sizeof(header))) {
    return;
  }
  (void)send_all(fd, data, len);
}

/**
 * @brief Serve one connected client until it disconnects or a framing
 * error occurs.
 */
static void handle_client(int fd) {
  while (s_running) {
    uint8_t len_header[2];
    if (!recv_all(fd, len_header, sizeof(len_header))) {
      return;
    }
    const uint16_t msg_len =
        (uint16_t)len_header[0] | ((uint16_t)len_header[1] << 8U);
    if (msg_len == 0U || msg_len > COMMAND_TCP_MAX_MSG_LEN) {
      ESP_LOGE(TAG, "invalid framed message length: %u", msg_len);
      return;
    }
    if (!recv_all(fd, s_rx_buffer, msg_len)) {
      return;
    }
    command_dispatch_process((void *)(intptr_t)fd, tcp_reply_cb, s_rx_buffer,
                             msg_len);
  }
}

/**
 * @brief Server task: accepts one client connection at a time and serves it
 * until the server is stopped.
 */
static void server_task(void *arg) {
  const uint16_t port = (uint16_t)(uintptr_t)arg;

  const int listen_fd = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
  if (listen_fd < 0) {
    ESP_LOGE(TAG, "socket() failed: errno=%d", errno);
    s_server_task = NULL;
    vTaskDelete(NULL);
    return;
  }

  const int reuse = 1;
  setsockopt(listen_fd, SOL_SOCKET, SO_REUSEADDR, &reuse, sizeof(reuse));

  struct sockaddr_in addr = {0};
  addr.sin_family = AF_INET;
  addr.sin_addr.s_addr = htonl(INADDR_ANY);
  addr.sin_port = htons(port);

  if (bind(listen_fd, (struct sockaddr *)&addr, sizeof(addr)) != 0 ||
      listen(listen_fd, 1) != 0) {
    ESP_LOGE(TAG, "bind/listen failed: errno=%d", errno);
    close(listen_fd);
    s_server_task = NULL;
    vTaskDelete(NULL);
    return;
  }

  s_listen_fd = listen_fd;
  s_running = true;
  ESP_LOGI(TAG, "listening on port %u", port);

  while (s_running) {
    struct sockaddr_in client_addr;
    socklen_t addr_len = sizeof(client_addr);
    const int client_fd =
        accept(listen_fd, (struct sockaddr *)&client_addr, &addr_len);
    if (client_fd < 0) {
      if (!s_running) {
        break;
      }
      ESP_LOGE(TAG, "accept() failed: errno=%d", errno);
      continue;
    }

    const int nodelay = 1;
    setsockopt(client_fd, IPPROTO_TCP, TCP_NODELAY, &nodelay, sizeof(nodelay));

    ESP_LOGI(TAG, "client connected");
    s_client_fd = client_fd;
    handle_client(client_fd);
    ESP_LOGI(TAG, "client disconnected");
    close(client_fd);
    s_client_fd = -1;
  }

  close(listen_fd);
  s_listen_fd = -1;
  s_server_task = NULL;
  vTaskDelete(NULL);
}

/**
 * @brief Start the TCP command server on the given port, if not already
 * running.
 */
static void start_server(uint16_t port) {
  if (s_server_task != NULL) {
    return;
  }
  const BaseType_t rc =
      xTaskCreate(server_task, "command_tcp", 4096, (void *)(uintptr_t)port,
                  tskIDLE_PRIORITY + 5, &s_server_task);
  if (rc != pdPASS) {
    ESP_LOGE(TAG, "failed to create server task");
    s_server_task = NULL;
  }
}

/**
 * @brief Stop the TCP command server, if running, unblocking any pending
 * accept()/recv() calls.
 */
static void stop_server(void) {
  if (s_server_task == NULL) {
    return;
  }
  s_running = false;
  if (s_client_fd >= 0) {
    shutdown(s_client_fd, SHUT_RDWR);
  }
  if (s_listen_fd >= 0) {
    shutdown(s_listen_fd, SHUT_RDWR);
    close(s_listen_fd);
  }
}

/**
 * @brief Wi-Fi state-change callback: starts the TCP server once connected,
 * stops it otherwise.
 */
static void on_wifi_state_changed(const wifi_mgr_status_t *status) {
  if (status->state == WIFI_MGR_STATE_CONNECTED) {
    start_server(status->port);
  } else {
    stop_server();
  }
}

esp_err_t command_tcp_init(void) {
  return wifi_manager_add_state_callback(on_wifi_state_changed);
}
