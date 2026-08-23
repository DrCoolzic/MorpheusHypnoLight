idf_component_register(SRCS "command_tcp.c"
                       INCLUDE_DIRS "include"
                       REQUIRES command_dispatch wifi_manager lwip)
