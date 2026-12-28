// Reconstructed C ABI adapter for WangshuInkModeler.dll.
// Source of truth: x64 disassembly (native/exports.asm.txt) + GoogleInkModel.cs
// P/Invoke signatures + upstream google/ink-stroke-modeler @ 2cd45e86.
//
// The core algorithm is NOT reimplemented here: it is the unmodified upstream
// Apache-2.0 library located in ../upstream/ink-stroke-modeler-2cd45e86/.
// This file reconstructs the ~2 KB local C ABI wrapper (ws_ink_* exports).

#include "ws_ink.h"

#include <atomic>
#include <cstdint>
#include <vector>

#include "ink_stroke_modeler/params.h"
#include "ink_stroke_modeler/stroke_modeler.h"
#include "ink_stroke_modeler/types.h"

using ink::stroke_model::Input;
using ink::stroke_model::Result;
using ink::stroke_model::StrokeModeler;
using ink::stroke_model::StrokeModelParams;

namespace {

constexpr int kMaxOutputCapacity = 0x800;   // 2048, ws_ink_preview @ 0x180002773
constexpr int kHandleSize = 0x3b0;          // 944 bytes, ws_ink_create @ 0x18000243f
constexpr double kIdleStepCap = 0.1;        // 0.1 s, ws_ink_preview @ 0x180002692

std::atomic<int> g_live_models{0};          // lock inc @ 0x180002560 / lock dec @ 0x1800025ca

}  // namespace

struct WsInkHandle {
  // Layout reconstructed from ws_ink_create / ws_ink_update / ws_ink_preview:
  //   +0x000 .. +0x357 : StrokeModeler (upstream object, sizeof = 0x358)
  //   +0x358 .. +0x37f : last cached Input (32 bytes)
  //   +0x380 .. +0x397 : std::vector<Result> update_results
  //   +0x398 .. +0x3af : std::vector<Result> prediction_results
  alignas(8) unsigned char storage[kHandleSize];
};

static_assert(sizeof(WsInkHandle) == kHandleSize);

namespace {

StrokeModeler& Model(WsInkHandle* h) {
  return *reinterpret_cast<StrokeModeler*>(h->storage);
}
std::vector<Result>& UpdateResults(WsInkHandle* h) {
  return *reinterpret_cast<std::vector<Result>*>(h->storage + 0x380);
}
std::vector<Result>& PredictionResults(WsInkHandle* h) {
  return *reinterpret_cast<std::vector<Result>*>(h->storage + 0x398);
}
Input& LastInput(WsInkHandle* h) {
  return *reinterpret_cast<Input*>(h->storage + 0x358);
}

// Parameter constants extracted literally from ws_ink_create @ 0x180002250..0x18000243f.
StrokeModelParams MakeParams(float dpi) {
  StrokeModelParams p{};

  // 0x180002284: mulss xmm6, 500.0f -> scaled = dpi * 500.0f.
  // All speed thresholds below are derived from `scaled`, not raw dpi.
  const float scaled = dpi * 500.0f;

  // WobbleSmootherParams (stack [rsp+0x90..0xa8])
  p.wobble_smoother_params.is_enabled = true;                     // [rsp+0x70] -> [rsp+0x90] = 1
  p.wobble_smoother_params.timeout = ink::stroke_model::Duration(1.0 / 48.0);  // f64(0.0208333333333)
  p.wobble_smoother_params.speed_floor = 0.015f * scaled;         // 0x1800022ea f32(0.015) -> 7.5f * dpi
  p.wobble_smoother_params.speed_ceiling = 0.08f * scaled;        // 0x1800022f5 f32(0.08)  -> 40.0f * dpi

  // PositionModelerParams
  p.position_modeler_params.spring_mass_constant = 11.f / 32400.f; // 0x39b1ffbf
  p.position_modeler_params.drag_constant = 72.f;                  // 0x42900000
  p.position_modeler_params.loop_contraction_mitigation_params.is_enabled = false;  // [rsp+0xb0] = 0
  p.position_modeler_params.loop_contraction_mitigation_params.speed_lower_bound = -1.f;
  p.position_modeler_params.loop_contraction_mitigation_params.speed_upper_bound = -1.f;
  p.position_modeler_params.loop_contraction_mitigation_params.interpolation_strength_at_speed_lower_bound = -1.f;
  p.position_modeler_params.loop_contraction_mitigation_params.interpolation_strength_at_speed_upper_bound = -1.f;
  p.position_modeler_params.loop_contraction_mitigation_params.min_speed_sampling_window =
      ink::stroke_model::Duration(-1);

  // SamplingParams (f64(360), f32(0.001), 20, 2000, f64(-1))
  p.sampling_params.min_output_rate = 360.0;
  p.sampling_params.end_of_stroke_stopping_distance = 0.001f;
  p.sampling_params.end_of_stroke_max_iterations = 20;             // 0x14
  p.sampling_params.max_outputs_per_call = 2000;                   // 0x7d0
  p.sampling_params.max_estimated_angle_to_traverse_per_input = -1.0;

  // StylusStateModelerParams: [rsp+0xf0] = 1 (use_stroke_normal_projection)
  p.stylus_state_modeler_params.use_stroke_normal_projection = true;

  // KalmanPredictorParams (variant index at [rsp+0x140] = 1)
  ink::stroke_model::KalmanPredictorParams kalman{};
  kalman.process_noise = -1.0;                                     // [rsp+0xe8] f64(-1)
  kalman.measurement_noise = -1.0;
  kalman.min_stable_iteration = 4;                                 // [rsp+0x30] = 4
  kalman.max_time_samples = 20;                                    // [rsp+0x34] = 0x14
  kalman.min_catchup_velocity = scaled / 1000.0f;                   // 0x180002385 divss 1000 -> 0.5f * dpi
  kalman.acceleration_weight = 0.5f;                               // 0x3f000000
  kalman.jerk_weight = 0.1f;                                       // 0x3dcccccd
  kalman.prediction_interval = ink::stroke_model::Duration(1.0 / 60.0);  // 0x18000239d f64(0.0166666666667)
  kalman.confidence_params.desired_number_of_samples = 10;          // [rsp+0x50] = 0xa
  kalman.confidence_params.max_estimation_distance = 0.015f;        // 0x3c75c28f
  kalman.confidence_params.min_travel_speed = 0.05f * scaled;       // 0x1800023b8 -> 25.0f * dpi
  kalman.confidence_params.max_travel_speed = 0.25f * scaled;       // 0x1800023c0 -> 125.0f * dpi
  kalman.confidence_params.max_linear_deviation = 0.1f;             // 0x180002423 f32(0.1)
  kalman.confidence_params.baseline_linearity_confidence = 0.4f;    // 0x1800023c8 f32(0.4)
  p.prediction_params = kalman;

  return p;
}

int EmitResults(const std::vector<Result>& src, WsInkResult* dst, int capacity) {
  if (capacity < 0 || dst == nullptr) return -1;
  const int n = static_cast<int>(src.size());
  if (n > kMaxOutputCapacity || n > capacity) return -2;
  for (int i = 0; i < n; ++i) {
    dst[i].x = src[i].position.x;
    dst[i].y = src[i].position.y;
    dst[i].seconds = src[i].time.Value();
    dst[i].pressure = src[i].pressure;
    dst[i].reserved = 0.f;
  }
  return n;
}

}  // namespace

extern "C" {

WsInkHandle* ws_ink_create(float dpi) {
  if (!(dpi > 0.f)) return nullptr;

  WsInkHandle* h = static_cast<WsInkHandle*>(::operator new(sizeof(WsInkHandle), std::nothrow));
  if (!h) return nullptr;

  new (h->storage + 0x380) std::vector<Result>();
  new (h->storage + 0x398) std::vector<Result>();
  new (h->storage) StrokeModeler();

  const StrokeModelParams params = MakeParams(dpi);
  if (!Model(h).Reset(params).ok()) {
    PredictionResults(h).~vector();
    UpdateResults(h).~vector();
    Model(h).~StrokeModeler();
    ::operator delete(h);
    return nullptr;
  }
  LastInput(h) = Input{};
  g_live_models.fetch_add(1, std::memory_order_relaxed);
  return h;
}

void ws_ink_destroy(WsInkHandle* h) {
  if (!h) return;
  PredictionResults(h).~vector();
  UpdateResults(h).~vector();
  Model(h).~StrokeModeler();
  ::operator delete(h);
  g_live_models.fetch_sub(1, std::memory_order_relaxed);
}

int ws_ink_live_models(void) {
  return g_live_models.load(std::memory_order_relaxed);
}

int ws_ink_update(WsInkHandle* h, int kind, float x, float y, double seconds,
                  float pressure, WsInkResult* output, int capacity) {
  if (!h || static_cast<unsigned>(kind) > 2u) return -1;

  Input input{};
  input.event_type = static_cast<Input::EventType>(kind);
  input.position = {x, y};
  input.time = ink::stroke_model::Time(seconds);
  input.pressure = pressure;
  input.tilt = -1.f;
  input.orientation = -1.f;

  auto& results = UpdateResults(h);
  results.clear();
  if (!Model(h).Update(input, results).ok()) return -1;
  LastInput(h) = input;
  return EmitResults(results, output, capacity);
}

int ws_ink_preview(WsInkHandle* h, double idle_seconds, WsInkResult* output,
                   int capacity) {
  if (!h) return -1;

  auto& results = PredictionResults(h);
  results.clear();

  if (idle_seconds > 0.0) {
    Input continuation = LastInput(h);
    continuation.event_type = Input::EventType::kMove;
    continuation.time = continuation.time +
        ink::stroke_model::Duration(idle_seconds < kIdleStepCap ? idle_seconds : kIdleStepCap);
    auto& update_results = UpdateResults(h);
    if (!Model(h).Update(continuation, update_results).ok()) {
      Model(h).Restore();
      return -1;
    }
  }

  if (!Model(h).Predict(results).ok()) return -1;
  const int n = EmitResults(results, output, capacity);
  Model(h).Restore();
  return n;
}

}  // extern "C"
