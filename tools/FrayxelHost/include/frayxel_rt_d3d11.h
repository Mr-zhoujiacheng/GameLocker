#pragma once
#include <stdint.h>
#include <d3d11.h>
#include "frayxel_rt.h"

#ifdef __cplusplus
extern "C" {
#endif

// Windows x64. Zero-initialize every structure and set structSize to sizeof it.
// One stream per source. Serialize calls on the immediate-context owner thread.
typedef struct FxRtStream11 FxRtStream11;

// Per-submit flags. Opt in only when the corresponding capability is advertised.
enum { FXRT_SKIP_TIMING = 2u, FXRT_READ_SCENE_CUT = 4u };
typedef struct FxRtSceneCut11 {
    uint32_t structSize, sceneCut;
    uint64_t previousId, currentId;
} FxRtSceneCut11;

// Both optional exports preserve the V2 API table. prepare never advances history.
typedef int32_t (*FxRtPrepare11Fn)(FxRtStream11*, uint32_t, uint32_t, uint32_t);
FX_API int32_t fxPrepareD3D11(FxRtStream11*, uint32_t width, uint32_t height, uint32_t inputFormat);
typedef int32_t (*FxRtPollSceneCut11Fn)(FxRtStream11*, FxRtSceneCut11*);
FX_API int32_t fxPollSceneCutD3D11(FxRtStream11*, FxRtSceneCut11*);

typedef struct FxRtInput11 {
    uint32_t structSize, flags, multiplier, outputMask;
    uint64_t frameId, timestampNs; // timestamp 0 disables continuity check
    ID3D11ShaderResourceView* current;
    // Bit i selects (i+1)/multiplier. Unused slots MUST be NULL.
    // Zero mask still snapshots current for the next pair.
    ID3D11UnorderedAccessView* outputs[FX_MAX_OUTPUTS];
} FxRtInput11;

typedef struct FxRtApi11 {
    uint32_t structSize, abiVersion;
    int32_t (*getCaps)(ID3D11Device*, FxRtCaps11*);
    int32_t (*create)(ID3D11Device*, const FxRtConfig11*, FxRtStream11**);
    int32_t (*queryFormat)(FxRtStream11*, uint32_t format, uint32_t* flags);
    int32_t (*submit)(FxRtStream11*, const FxRtInput11*, FxRtResult11*);
    void (*reset)(FxRtStream11*);
    void (*destroy)(FxRtStream11*);
    const char* (*lastError)(void);
    // Optional GPU measurements, oldest first. Never waits or flushes.
    int32_t (*pollTiming)(FxRtStream11*, FxRtTiming11*);
} FxRtApi11;

typedef int32_t (*FxRtGetApi11Fn)(uint32_t requestedAbi, FxRtApi11* api);
// Optional standalone export. Check FXRT_CAP_PHASES and resolve from the stream's DLL.
typedef int32_t (*FxRtSubmitPhases11Fn)(FxRtStream11 *stream, const FxRtInput11 *input,
    const FxRtPhases *phases, FxRtResult *result);
FX_API int32_t fxSubmitPhasesD3D11(FxRtStream11 *stream, const FxRtInput11 *input,
    const FxRtPhases *phases, FxRtResult *result);

// Check FXRT_CAP_CACHED_FLOW. See the split FLOW contract in frayxel_rt.h.
typedef int32_t (*FxRtSubmitFlow11Fn)(FxRtStream11*, const FxRtInput11*, FxRtResult*);
FX_API int32_t fxSubmitFlowD3D11(FxRtStream11*, const FxRtInput11*, FxRtResult*);
typedef int32_t (*FxRtSubmitCompose11Fn)(FxRtStream11*, const FxRtInput11*, const FxRtPhases*, FxRtResult*);
FX_API int32_t fxSubmitComposeD3D11(FxRtStream11*, const FxRtInput11*, const FxRtPhases*, FxRtResult*);

FX_API int32_t fxGetRealtimeApiD3D11(uint32_t requestedAbi, FxRtApi11* api);

#ifdef __cplusplus
}
#endif
