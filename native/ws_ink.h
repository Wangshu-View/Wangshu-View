#ifndef WS_INK_H_
#define WS_INK_H_

// Reconstructed C ABI of WangshuInkModeler.dll (x64, cdecl).
// Cross-checked against GoogleInkModel.cs P/Invoke declarations and the
// x64 disassembly of the five exported symbols.

#ifdef __cplusplus
extern "C" {
#endif

typedef struct WsInkHandle WsInkHandle;

typedef struct WsInkResult {
  double x;
  double y;
  double seconds;
  float pressure;
  float reserved;
} WsInkResult;

// dpi: screen DPI, must be > 0. Returns NULL on failure.
WsInkHandle* ws_ink_create(float dpi);
void ws_ink_destroy(WsInkHandle* handle);

// Number of currently live model handles.
int ws_ink_live_models(void);

// kind: 0 = kDown, 1 = kMove, 2 = kUp.
// Returns number of modeled results written to output, or negative on error.
int ws_ink_update(WsInkHandle* handle, int kind, float x, float y,
                  double seconds, float pressure, WsInkResult* output,
                  int capacity);

// Predicts the trailing stroke for idleSeconds (>= 0).
// Returns number of predicted results, or -1/-2/-3 on error.
int ws_ink_preview(WsInkHandle* handle, double idle_seconds,
                   WsInkResult* output, int capacity);

#ifdef __cplusplus
}
#endif

#endif  // WS_INK_H_
