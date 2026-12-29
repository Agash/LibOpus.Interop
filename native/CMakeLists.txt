# Builds libopus as one shared library with the non-variadic control entry points (src/opus_interop.c)
# compiled in. eng/build-native.cmake runs it against the pinned source in generate/inputs.json.
cmake_minimum_required(VERSION 3.21)
project(opus_interop C)

if(NOT OPUS_SOURCE_DIR)
  message(FATAL_ERROR "Set OPUS_SOURCE_DIR to the extracted libopus source.")
endif()

set(OPUS_BUILD_SHARED_LIBRARY ON CACHE BOOL "" FORCE)
set(OPUS_BUILD_TESTING OFF CACHE BOOL "" FORCE)
set(OPUS_BUILD_PROGRAMS OFF CACHE BOOL "" FORCE)
set(OPUS_INSTALL_PKG_CONFIG_MODULE OFF CACHE BOOL "" FORCE)
set(OPUS_INSTALL_CMAKE_CONFIG_MODULE OFF CACHE BOOL "" FORCE)
set(OPUS_DRED ON CACHE BOOL "" FORCE)
set(OPUS_OSCE ON CACHE BOOL "" FORCE)

# Every 64-bit ARM has NEON. libopus takes that for granted under the processor name aarch64 only, and reads it from a
# macro of the Arm C language extensions that Microsoft's compiler does not define.
if(MSVC AND CMAKE_SYSTEM_PROCESSOR STREQUAL "ARM64")
  set(OPUS_PRESUME_NEON ON CACHE BOOL "" FORCE)
  set(OPUS_MAY_HAVE_NEON OFF CACHE BOOL "" FORCE)
  add_compile_definitions(__ARM_NEON=1)
endif()
add_subdirectory(${OPUS_SOURCE_DIR} opus)

target_sources(opus PRIVATE ${CMAKE_CURRENT_SOURCE_DIR}/src/opus_interop.c)

# On 32-bit ARM, NEON is found at run time, so only the files that use it are compiled for it. libopus's autotools
# build passes them the option; its CMake build of 1.6.1 does not.
if(CMAKE_SYSTEM_PROCESSOR MATCHES "^armv7")
  get_target_property(neon_sources opus SOURCES)
  list(FILTER neon_sources INCLUDE REGEX "/arm/.*neon.*[.]c$")
  list(TRANSFORM neon_sources REPLACE "^([^/].*)$" "${OPUS_SOURCE_DIR}/\\1")
  set_source_files_properties(${neon_sources}
    TARGET_DIRECTORY opus PROPERTIES COMPILE_OPTIONS "-mfpu=neon")
  target_sources(opus PRIVATE ${CMAKE_CURRENT_SOURCE_DIR}/src/opus_arm_dnn.c)
endif()

# A missing function fails the build here, and not the program that loads the library.
if(CMAKE_SYSTEM_NAME STREQUAL "Linux")
  target_link_options(opus PRIVATE "-Wl,--no-undefined")
endif()

# The neural features (deep redundancy, speech enhancement, bandwidth extension) are code here and
# take their weights at run time through OPUS_SET_DNN_BLOB: compiled in, the weights would add 4 MB to
# the library of every platform. Without them loaded, the codec does what it does without the features.
# The bandwidth extension and the quality extension (which also brings 96 kHz) have no CMake option in
# libopus 1.6.1.
target_compile_definitions(opus PRIVATE USE_WEIGHTS_FILE ENABLE_OSCE_BWE ENABLE_QEXT)

# Writes those weights to a file, the same one for every platform; built and run for the build machine.
add_executable(opus-weights EXCLUDE_FROM_ALL ${CMAKE_CURRENT_SOURCE_DIR}/src/opus_weights.c)
target_include_directories(opus-weights PRIVATE
  ${OPUS_SOURCE_DIR}/include ${OPUS_SOURCE_DIR}/celt ${OPUS_SOURCE_DIR}/dnn ${OPUS_SOURCE_DIR}/silk)
target_compile_definitions(opus-weights PRIVATE DUMP_BINARY_WEIGHTS ENABLE_OSCE ENABLE_OSCE_BWE)

# A name of its own, without a version in the file name or the SONAME: a process that has loaded the
# system's libopus.so.0 (through a distribution's FFmpeg or GStreamer) would otherwise be handed that
# copy by the dynamic loader, which matches libraries by SONAME, in place of this one.
set_target_properties(opus PROPERTIES OUTPUT_NAME opus-interop)
set_property(TARGET opus PROPERTY VERSION)
set_property(TARGET opus PROPERTY SOVERSION)

# The same objects as a static library, for a Native AOT program that links them into its executable. In a
# directory of its own: the import library of the shared one has the same name on Windows.
add_library(opus-static STATIC $<TARGET_OBJECTS:opus>)
set_target_properties(opus-static PROPERTIES
  OUTPUT_NAME opus-interop ARCHIVE_OUTPUT_DIRECTORY ${CMAKE_BINARY_DIR}/static)

if(APPLE)
  set_target_properties(opus PROPERTIES INSTALL_NAME_DIR "@rpath")
endif()
