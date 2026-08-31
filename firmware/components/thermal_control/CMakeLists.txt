idf_component_register(SRCS "thermal_control.c"
                       INCLUDE_DIRS "include"
                       REQUIRES fan_control temp_sensor led_control freertos esp_common esp_timer)
