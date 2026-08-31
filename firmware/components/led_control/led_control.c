/**
 * @file led_control.c
 * @brief LEDC-backed implementation of the fixed HypnoLight LED outputs.
 */
#include "led_control.h"

#include <math.h>

#include "driver/ledc.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"

/** @brief Serialized access to the global brightness multiplier. */
static portMUX_TYPE led_control_lock = portMUX_INITIALIZER_UNLOCKED;

/** @brief Global brightness multiplier applied to every channel. */
static float led_control_global_brightness =
    LED_CONTROL_DEFAULT_GLOBAL_BRIGHTNESS;

/** @brief LEDC timer shared by all five LED output channels. */
#define LED_CONTROL_TIMER LEDC_TIMER_0

/** @brief LEDC speed mode supported by the ESP32-S3. */
#define LED_CONTROL_MODE LEDC_LOW_SPEED_MODE

/** @brief Fixed PWM carrier frequency for all LED control outputs. */
#define LED_CONTROL_FREQUENCY_HZ 1000

/** @brief LEDC duty resolution used for brightness control. */
#define LED_CONTROL_RESOLUTION LEDC_TIMER_10_BIT

/** @brief Maximum duty value represented by LED_CONTROL_RESOLUTION. */
#define LED_CONTROL_MAX_DUTY ((1U << LED_CONTROL_RESOLUTION) - 1U)

/** @brief Gamma correction exponent to linearize perceived brightness. */
#define LED_CONTROL_GAMMA 2.2f

/**
 * @brief Brightness value below which a linear lift is applied.
 *
 * Below this threshold the gamma curve compresses values so much that LEDs
 * stay dark. The lift ramps linearly from 0 at brightness 0 up to
 * LED_CONTROL_LOW_END_LIFT at this threshold, then stays constant.
 */
#define LED_CONTROL_LOW_END_THRESHOLD 0.02f

/**
 * @brief Output lift applied at the low-end brightness threshold.
 *
 * This duty offset is added after gamma correction to make the LED turn-on
 * point occur at approximately LED_CONTROL_LOW_END_THRESHOLD for all global
 * dimmer settings. It is intentionally small so it does not dominate at higher
 * brightness values and the global dimmer remains effective.
 */
#define LED_CONTROL_LOW_END_LIFT 0.006f

// How to adjust settings to slightly increase low-level brightness

// - Increase LED_CONTROL_LOW_END_LIFT (e.g., 0.005f → 0.010f): 
//   This is the most direct approach. The maximum compensation is stronger, 
//   so the entire low-level range is brighter.
// - Decrease LED_CONTROL_LOW_END_THRESHOLD (e.g., 0.02f → 0.015f): 
//   The rise becomes steeper, so for a given brightness level below the old 
//   threshold, the lift is greater. The apparent “turn-on point” occurs slightly earlier.

/** @brief GPIO mapping indexed by fixed oscillator ID. */
static const int led_control_gpios[LED_CONTROL_OSCILLATOR_COUNT] = {
    // 4, 5, 6, 7, 15,
    6, 7, 4, 5, 15,
};

/**
 * @brief Clamp a finite value to the normalized brightness range.
 *
 * @param[in] value Value to clamp.
 *
 * @return value constrained to the inclusive range [0.0, 1.0].
 */
static float clamp_unit(float value) {
  if (value <= 0.0f) {
    return 0.0f;
  }
  if (value >= 1.0f) {
    return 1.0f;
  }
  return value;
}

esp_err_t led_control_init(void) {
  const ledc_timer_config_t timer_config = {
      .speed_mode = LED_CONTROL_MODE,
      .duty_resolution = LED_CONTROL_RESOLUTION,
      .timer_num = LED_CONTROL_TIMER,
      .freq_hz = LED_CONTROL_FREQUENCY_HZ,
      .clk_cfg = LEDC_AUTO_CLK,
  };

  taskENTER_CRITICAL(&led_control_lock);
  led_control_global_brightness = LED_CONTROL_DEFAULT_GLOBAL_BRIGHTNESS;
  taskEXIT_CRITICAL(&led_control_lock);

  esp_err_t error = ledc_timer_config(&timer_config);
  if (error != ESP_OK) {
    return error;
  }

  for (uint8_t oscillator_id = 0; oscillator_id < LED_CONTROL_OSCILLATOR_COUNT;
       oscillator_id++) {
    const ledc_channel_config_t channel_config = {
        .gpio_num = led_control_gpios[oscillator_id],
        .speed_mode = LED_CONTROL_MODE,
        .channel = (ledc_channel_t)oscillator_id,
        .timer_sel = LED_CONTROL_TIMER,
        .duty = 0,
        .hpoint = 0,
    };

    error = ledc_channel_config(&channel_config);
    if (error != ESP_OK) {
      return error;
    }

    /* Explicitly latch a zero duty cycle so the channel is off before the
     * oscillator tick begins. */
    error = ledc_set_duty(LED_CONTROL_MODE, (ledc_channel_t)oscillator_id, 0);
    if (error != ESP_OK) {
      return error;
    }
    error = ledc_update_duty(LED_CONTROL_MODE, (ledc_channel_t)oscillator_id);
    if (error != ESP_OK) {
      return error;
    }
  }

  return ESP_OK;
}

esp_err_t led_control_update(uint8_t oscillator_id, float osc_value,
                             float current_brightness) {
  if (oscillator_id >= LED_CONTROL_OSCILLATOR_COUNT || !isfinite(osc_value) ||
      !isfinite(current_brightness)) {
    return ESP_ERR_INVALID_ARG;
  }

  taskENTER_CRITICAL(&led_control_lock);
  const float global_brightness = led_control_global_brightness;
  taskEXIT_CRITICAL(&led_control_lock);

  /* Apply gamma correction to the dimmed brightness and then add a small,
   * saturating low-end lift. The lift makes the LED turn-on threshold occur at
   * roughly the same brightness parameter value regardless of the global
   * dimmer, while keeping the gamma response dominant at higher brightness so
   * the global dimmer remains effective. */
  const float local_brightness = clamp_unit(current_brightness);
  const float dimmed_brightness = local_brightness * global_brightness;
  const float gamma_corrected = powf(dimmed_brightness, LED_CONTROL_GAMMA);
  const float low_end_lift =
      LED_CONTROL_LOW_END_LIFT *
      fminf(local_brightness / LED_CONTROL_LOW_END_THRESHOLD, 1.0f);
  const float blended_brightness = gamma_corrected + low_end_lift;
  const float final_brightness =
      clamp_unit(osc_value) *
      (global_brightness > 0.0f ? clamp_unit(blended_brightness) : 0.0f);
  const uint32_t duty =
      (uint32_t)(final_brightness * LED_CONTROL_MAX_DUTY + 0.5f);

  esp_err_t error =
      ledc_set_duty(LED_CONTROL_MODE, (ledc_channel_t)oscillator_id, duty);
  if (error != ESP_OK) {
    return error;
  }

  return ledc_update_duty(LED_CONTROL_MODE, (ledc_channel_t)oscillator_id);
}

esp_err_t led_control_set_global_brightness(float brightness) {
  if (!isfinite(brightness) || brightness < 0.0f || brightness > 1.0f) {
    return ESP_ERR_INVALID_ARG;
  }

  taskENTER_CRITICAL(&led_control_lock);
  led_control_global_brightness = brightness;
  taskEXIT_CRITICAL(&led_control_lock);

  return ESP_OK;
}

float led_control_get_global_brightness(void) {
  taskENTER_CRITICAL(&led_control_lock);
  const float value = led_control_global_brightness;
  taskEXIT_CRITICAL(&led_control_lock);

  return value;
}

esp_err_t led_control_all_off(void) {
  for (uint8_t oscillator_id = 0; oscillator_id < LED_CONTROL_OSCILLATOR_COUNT;
       oscillator_id++) {
    const esp_err_t error = led_control_update(oscillator_id, 0.0f, 0.0f);
    if (error != ESP_OK) {
      return error;
    }
  }

  return ESP_OK;
}
