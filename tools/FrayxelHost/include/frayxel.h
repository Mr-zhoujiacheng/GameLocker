#pragma once
#include <stddef.h>
#include <stdint.h>

#ifdef FRAYXEL_BUILD
#define FX_API __declspec(dllexport)
#else
#define FX_API __declspec(dllimport)
#endif

#ifdef __cplusplus
extern "C" {
#endif

// Texture encoding is fixed for a context. HDR requires embedded pure flow.
// scRGB = RGBA16F linear Rec.709 (1.0 = 80 nits, negatives permitted).
// HDR10 = RGB10A2 full-range ST 2084 PQ, BT.2020. Inputs and outputs match.
enum { FX_COLOR_SDR = 0, FX_COLOR_SCRGB = 1, FX_COLOR_HDR10_PQ = 2 };

// A context holds a D3D11 device reference. Use it on one thread at a time.
// adapter = -1 selects the hardware adapter with the most dedicated memory.
enum { FX_MAX_FLOW_MULTIPLIER = 6, FX_MAX_OUTPUTS = FX_MAX_FLOW_MULTIPLIER - 1 };
typedef struct FxContext FxContext;
typedef struct FxTiming {
    double flow_ms;
    double fusion_ms;
} FxTiming;

// fxCreate and fxCreateD3D11 accept a path or one of these embedded selectors.
// A supplied file must exist. Only exact source matches use the built-in DXBC.
#define FX_SHADER_STANDARD L":frayxel-standard"
#define FX_SHADER_PERFORMANCE L":frayxel-performance"
FX_API int fxUsesEmbeddedShaders(FxContext* context);
FX_API FxContext* fxCreate(const wchar_t* shader, int adapter);
FX_API const wchar_t* fxAdapter(FxContext* context);
FX_API const char* fxLastError(void);
FX_API void fxDestroy(FxContext* context);
// Opt in to half-resolution motion with full-resolution colour sampling.
// Embedded pure flow only. Use 1 to enable, 0 to disable (default).
// Inputs with a side below 40 pixels have no second level and use normal flow.
FX_API int fxSetHalfFlow(FxContext* context, int enabled);
// Override automatic horizontal pan search for pure flow. Standard embedded
// full-resolution flow uses it on six-level pyramids. Pass 1 to force it on
// (requires embedded shaders) or 0 to force local search for this context.
FX_API int fxSetWideMotion(FxContext* context, int enabled);
// Optional integer translation of isolated sprites on flat backgrounds.
// Disabled by default. Requires embedded shaders, affects pure flow only.
FX_API int fxSetPixelArt(FxContext* context, int enabled);
// Opt in to R8G8_UNORM for the two luminance channels (default R16G16_FLOAT).
// Applies to both context types. At the next use, only levels whose
// luminance format changes are replaced if the resolution stays the same.
// Returns 0 on success. Unsupported devices retain the previous setting.
FX_API int fxSetLuma8(FxContext* context, int enabled);
// Mixed precision uses 8-bit storage for the finest four levels only.
enum { FX_LUMA_FLOAT16 = 0, FX_LUMA_UNORM8 = 1, FX_LUMA_MIXED = 2 };
FX_API int fxSetLumaMode(FxContext* context, int mode);

// GPU-only context for a caller-owned D3D11 device. Call on the thread that
// owns the immediate context. Dispatch is asynchronous and restores its state.
struct ID3D11Device;
struct ID3D11ShaderResourceView;
struct ID3D11UnorderedAccessView;
FX_API FxContext* fxCreateD3D11(const wchar_t* shader, struct ID3D11Device* device);
// Explicit encoding. The original creator selects FX_COLOR_SDR.
FX_API FxContext* fxCreateD3D11Ex(const wchar_t* shader, struct ID3D11Device* device, unsigned color);
// Query a typed DXGI view format on an fxCreateD3D11 context. Zero return
// means success. Unsupported formats yield zero flags. No implicit fallback.
enum { FX_FORMAT_INPUT = 1, FX_FORMAT_OUTPUT = 2,
       FX_SDR_INPUT = FX_FORMAT_INPUT, FX_SDR_OUTPUT = FX_FORMAT_OUTPUT };
FX_API int fxQueryFormatD3D11(FxContext* context, unsigned dxgiFormat, unsigned* flags);
// SDR input SRVs and distinct output UAVs: RGBA8, RGB10A2 or RGBA16 UNORM,
// or RGBA16_FLOAT. BGRA8 UNORM is also accepted for input. Hardware must
// support filtered sampling / typed stores respectively. Use matching SDR
// encodings in [0,1]. HDR contexts require the formats above. Alpha ignored.
// All views must be ordinary, equally sized 2D textures at mip 0.
// Use the same weight layout as fxMidpoint. Zero means submitted, not completed.
FX_API int fxMidpointD3D11(FxContext* context, struct ID3D11ShaderResourceView* a,
                          struct ID3D11ShaderResourceView* b, const float* weights,
                          struct ID3D11UnorderedAccessView* output);

// Packed RGBA8, width*height*4 bytes each. Input alpha is ignored.
// weights: 121 floats in row-major w, b, out, bias order. Null selects flow only.
// Returns 0 on success. Timing excludes uploads, readback and compilation.
FX_API int fxMidpoint(FxContext* context, unsigned width, unsigned height,
                      const uint8_t* a, const uint8_t* b, const float* weights,
                      uint8_t* result, FxTiming* timing);

// Pure flow, multiplier 2..6. Estimate once and emit multiplier-1 frames
// at t = 1/multiplier, ..., (multiplier-1)/multiplier, in that order.
// results: tightly packed consecutive RGBA8 frames. Timing covers the batch.
FX_API int fxInterpolate(FxContext* context, unsigned width, unsigned height,
                         const uint8_t* a, const uint8_t* b, unsigned multiplier,
                         uint8_t* results, size_t capacityBytes, FxTiming* timing);
// Same inputs and timing as fxInterpolate (A and B are packed RGBA8).
// Output: multiplier-1 consecutive, tightly packed RGB8 frames, no alpha.
// Embedded shaders pack RGB before readback. Custom HLSL retains RGBA output
// on the GPU and drops alpha when copying into the caller's buffer.
FX_API int fxInterpolateRGB(FxContext* context, unsigned width, unsigned height,
                            const uint8_t* a, const uint8_t* b, unsigned multiplier,
                            uint8_t* results, size_t capacityBytes, FxTiming* timing);
// Continue a sequence on an fxCreate context. Use the last successful
// pure-flow memory batch's B as A, uploading only the new packed RGBA8 B.
// Output layout and capacity are identical to fxInterpolate / fxInterpolateRGB.
// Start or restart with a full pair after a seek, resize, model call, sampling
// or transfer failure. Argument validation errors do not advance the sequence.
FX_API int fxInterpolateNext(FxContext* context, unsigned width, unsigned height,
                             const uint8_t* b, unsigned multiplier,
                             uint8_t* results, size_t capacityBytes, FxTiming* timing);
FX_API int fxInterpolateNextRGB(FxContext* context, unsigned width, unsigned height,
                                const uint8_t* b, unsigned multiplier,
                                uint8_t* results, size_t capacityBytes, FxTiming* timing);
// Supply multiplier-1 distinct UAVs following the fxMidpointD3D11 contract.
// No readback. All views are validated before submission.
FX_API int fxInterpolateD3D11(FxContext* context, struct ID3D11ShaderResourceView* a,
                              struct ID3D11ShaderResourceView* b, unsigned multiplier,
                              struct ID3D11UnorderedAccessView* const* outputs,
                              unsigned outputCount);
// Same as fxInterpolateD3D11, but null slots skip synthesis for those times.
// Still pass multiplier-1 slots. Slot i is always t=(i+1)/multiplier.
// At least one slot must be non-null. All requested times share one flow.
FX_API int fxInterpolateSelectedD3D11(FxContext* context, struct ID3D11ShaderResourceView* a,
                                      struct ID3D11ShaderResourceView* b, unsigned multiplier,
                                      struct ID3D11UnorderedAccessView* const* outputs,
                                      unsigned outputCount);

// Each index is y*width+x. Each record contains 8+8 features, 3+3+3 RGB values.
// This path runs the exact motion and candidate shaders used at inference.
FX_API int fxSamples(FxContext* context, unsigned width, unsigned height,
                     const uint8_t* a, const uint8_t* b, const uint32_t* indices,
                     unsigned count, float* records);

#ifdef __cplusplus
}
#endif
