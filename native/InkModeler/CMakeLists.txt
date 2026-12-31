cmake_minimum_required(VERSION 3.24)
project(WangshuInkModeler LANGUAGES CXX)
set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
set(ABSL_PROPAGATE_CXX_STD ON)
set(ABSL_MSVC_STATIC_RUNTIME ON CACHE BOOL "" FORCE)
set(ABSL_BUILD_TESTING OFF CACHE BOOL "" FORCE)
set(BUILD_TESTING OFF CACHE BOOL "" FORCE)
add_subdirectory(vendor/abseil-cpp-bc257a88f7c1939f24e0379f14a3589e926c950c abseil EXCLUDE_FROM_ALL)
set(MODELER_ROOT "${CMAKE_CURRENT_SOURCE_DIR}/vendor/ink-stroke-modeler-2cd45e8683025c28fa2efcf672ad46607e8af869")
# Upstream runtime sources, unchanged. No test/fuzz dependencies in the shipped DLL.
set(MODELER_SOURCES
  stroke_modeler.cc params.cc types.cc
  internal/internal_types.cc internal/loop_contraction_mitigation_modeler.cc
  internal/position_modeler.cc internal/stylus_state_modeler.cc
  internal/utils.cc internal/wobble_smoother.cc
  internal/prediction/kalman_predictor.cc internal/prediction/stroke_end_predictor.cc
  internal/prediction/kalman_filter/axis_predictor.cc internal/prediction/kalman_filter/kalman_filter.cc)
list(TRANSFORM MODELER_SOURCES PREPEND "${MODELER_ROOT}/ink_stroke_modeler/")
add_library(WangshuInkModeler SHARED bridge.cpp ${MODELER_SOURCES})
target_include_directories(WangshuInkModeler PRIVATE "${MODELER_ROOT}")
target_compile_definitions(WangshuInkModeler PRIVATE NOMINMAX WIN32_LEAN_AND_MEAN _USE_MATH_DEFINES)
target_link_libraries(WangshuInkModeler PRIVATE absl::statusor absl::str_format)
target_compile_options(WangshuInkModeler PRIVATE /utf-8 /EHsc)
