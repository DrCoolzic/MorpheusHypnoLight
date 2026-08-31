idf_component_register(SRCS "command_dispatch.c"
                       INCLUDE_DIRS "include"
                       REQUIRES sequence led_control led_engine ota_manager wifi_manager fan_control thermal_control)
