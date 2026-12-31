// Wangshu's C ABI adapter. Google modeler sources in vendor/ are unmodified.
#include <algorithm>
#include <atomic>
#include <cmath>
#include <memory>
#include <vector>
#include "ink_stroke_modeler/stroke_modeler.h"

namespace sm = ink::stroke_model;
struct Output { double x, y, seconds; float pressure, reserved; };
struct Model {
  sm::StrokeModeler model;
  sm::Input last;
  std::vector<sm::Result> results, prediction;
};
static std::atomic<int> live_models{0};
static constexpr int kCapacity = 2048;
#define API extern "C" __declspec(dllexport)
static int Copy(const std::vector<sm::Result>& values, Output* output, int capacity) {
  if (!output || capacity < 0 || values.size() > static_cast<size_t>(capacity)) return -2;
  for (size_t i = 0; i < values.size(); ++i) {
    const auto& v = values[i];
    output[i] = {v.position.x, v.position.y, v.time.Value(), v.pressure, 0};
  }
  return static_cast<int>(values.size());
}
API void* ws_ink_create(float dpi_scale) noexcept {
  try {
    if (!std::isfinite(dpi_scale) || dpi_scale <= 0) return nullptr;
    const float speed = 500 * dpi_scale;
    sm::StrokeModelParams p;
    p.wobble_smoother_params = {true, sm::Duration(2.5 / 120), .015f * speed, .08f * speed};
    p.position_modeler_params.spring_mass_constant = 11.f / 32400;
    p.position_modeler_params.drag_constant = 72;
    p.sampling_params.min_output_rate = 360;
    p.sampling_params.end_of_stroke_stopping_distance = .001f;
    p.sampling_params.end_of_stroke_max_iterations = 20;
    p.sampling_params.max_outputs_per_call = 2000;
    p.stylus_state_modeler_params.use_stroke_normal_projection = true;
    sm::KalmanPredictorParams k;
    k.process_noise = .05; k.measurement_noise = .01;
    k.min_stable_iteration = 4; k.max_time_samples = 20;
    k.min_catchup_velocity = speed / 1000;
    k.acceleration_weight = .5f; k.jerk_weight = .1f;
    k.prediction_interval = sm::Duration(1.0 / 60);
    k.confidence_params.desired_number_of_samples = 10;
    k.confidence_params.max_estimation_distance = .015f;
    k.confidence_params.min_travel_speed = .05f * speed;
    k.confidence_params.max_travel_speed = .25f * speed;
    k.confidence_params.max_linear_deviation = .1f;
    k.confidence_params.baseline_linearity_confidence = .4f;
    p.prediction_params = k;
    auto m = std::make_unique<Model>();
    if (!m->model.Reset(p).ok()) return nullptr;
    m->results.reserve(kCapacity); m->prediction.reserve(kCapacity);
    ++live_models;
    return m.release();
  } catch (...) { return nullptr; }
}
API void ws_ink_destroy(void* handle) noexcept {
  if (handle) { delete static_cast<Model*>(handle); --live_models; }
}
API int ws_ink_live_models() noexcept { return live_models; }
API int ws_ink_update(void* handle, int event_type, float x, float y, double seconds,
                     float pressure, Output* output, int capacity) noexcept {
  try {
    if (!handle || event_type < 0 || event_type > 2) return -1;
    auto& m = *static_cast<Model*>(handle);
    sm::Input input{static_cast<sm::Input::EventType>(event_type), {x, y}, sm::Time(seconds), pressure};
    m.results.clear();
    if (!m.model.Update(input, m.results).ok()) return -1;
    m.last = input;
    return Copy(m.results, output, capacity);
  } catch (...) { return -3; }
}
// Stationary catch-up and prediction are speculative. Save/Restore leaves the
// accepted model untouched; these points must never enter saved stroke data.
API int ws_ink_preview(void* handle, double idle_seconds, Output* output, int capacity) noexcept {
  try {
    if (!handle) return -1;
    auto& m = *static_cast<Model*>(handle);
    m.results.clear(); m.prediction.clear();
    m.model.Save();
    if (idle_seconds > .001) {
      auto still = m.last; still.event_type = sm::Input::EventType::kMove;
      still.time += sm::Duration(std::min(idle_seconds, .1));
      if (!m.model.Update(still, m.results).ok()) { m.model.Restore(); return -1; }
    }
    auto status = m.model.Predict(m.prediction);
    m.model.Restore();
    if (!status.ok()) return -1;
    if (m.results.size() + m.prediction.size() > kCapacity) return -2;
    m.results.insert(m.results.end(), m.prediction.begin(), m.prediction.end());
    return Copy(m.results, output, capacity);
  } catch (...) { return -3; }
}
