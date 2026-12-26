cmake_minimum_required(VERSION 3.20)

project(clap_test_plugin C)

set(CMAKE_C_STANDARD 11)
set(CMAKE_C_STANDARD_REQUIRED ON)

# Synthetic CLAP test plugin: builds clap_test_plugin.clap into the build directory.
add_library(clap_test_plugin MODULE clap_test_plugin.c)

target_include_directories(clap_test_plugin PRIVATE
  ${CMAKE_CURRENT_SOURCE_DIR}/../../../third_party/clap/include)

set_target_properties(clap_test_plugin PROPERTIES
  PREFIX ""
  OUTPUT_NAME "clap_test_plugin"
  SUFFIX ".clap"
  C_VISIBILITY_PRESET default
  RUNTIME_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/$<0:>"
  LIBRARY_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/$<0:>")
