#pragma once
#include "frayxel.h"

// Optional fxGetVersion export on each DLL. Resolve via GetProcAddress.
// Bits 31..24 major, 23..16 minor, 15..0 patch. Independent of the ABI.
typedef uint32_t (*FxGetVersionFn)(void);

// Windows x64. V2 requires five output slots. Rebuild hosts with these headers.
#define FXRT_ABI_V2 0x00020000u
enum {
    FXRT_OK = 0, FXRT_WARMUP = 1, FXRT_HISTORY_ONLY = 2, FXRT_NOT_READY = 3,
    FXRT_INVALID = -1, FXRT_UNSUPPORTED = -2, FXRT_DEVICE_LOST = -3,
    FXRT_FAILED = -4, FXRT_ABI_MISMATCH = -5
};
enum { FXRT_FLOW = 0, FXRT_MODEL_2X = 1 };
// Keep the original numeric values. BALANCED uses full-resolution FLOW,
// lumaMode=0 and no HALF_FLOW or PIXEL_ART. HDR uses standard precision.
// PERFORMANCE + HALF_FLOW keeps full-size output. SDR uses UNORM8 for the
// two finest active search levels when supported and lumaMode is zero.
enum { FXRT_STANDARD = 0, FXRT_PERFORMANCE = 1, FXRT_BALANCED = 2 };
enum { FXRT_RESET_BEFORE = 1u };
enum { FXRT_CAP_FLOW = 1u, FXRT_CAP_MODEL_2X = 2u, FXRT_CAP_SELECT = 4u, FXRT_CAP_TIMING = 8u,
       FXRT_CAP_SCRGB = 16u, FXRT_CAP_HDR10_PQ = 32u, FXRT_CAP_PHASES = 64u, FXRT_CAP_BALANCED = 128u,
       FXRT_CAP_PREPARE = 256u, FXRT_CAP_SCENE_CUT = 512u, FXRT_CAP_SKIP_TIMING = 1024u,
       FXRT_CAP_TYPED_VIEWS = 2048u,
       // Optional SDR output in the input's own BGRA8 format (FXRT_BGRA_OUTPUT).
       FXRT_CAP_BGRA_OUTPUT = 4096u, FXRT_CAP_CACHED_FLOW = 8192u };
// WIDE_MOTION explicitly requests the long-range search even in performance
// mode. Standard full-resolution flow selects it automatically at six levels.
enum { FXRT_HALF_FLOW = 1u, FXRT_WIDE_MOTION = 2u, FXRT_PIXEL_ART = 4u, FXRT_TIMING = 8u,
       // Select at most one. Recreate the stream on encoding changes.
       FXRT_SCRGB = 16u, FXRT_HDR10_PQ = 32u,
       // Vulkan only. BGRA8 input may keep BGRA8 outputs (views are BGRA8 storage images);
       // SDR only, requires FXRT_CAP_BGRA_OUTPUT. Default output remains RGBA8.
       FXRT_BGRA_OUTPUT = 64u };

// Optional V2 phase entry points, FLOW only (no pixel art). Leave the input's
// multiplier and outputMask zero. Supply count distinct outputs in slots [0,count),
// null elsewhere. Times are strictly increasing between previous (0) and current
// (1), excluding both endpoints. Zero count updates history. Copied during call.
// Use the same stream, result, timing and submission rules as submit/record.
typedef struct FxRtPhases {
    uint32_t count;
    float times[FX_MAX_OUTPUTS];
} FxRtPhases;

// Optional split FLOW exports (no MODEL_2X or PIXEL_ART). Estimate takes a
// new current with zero multiplier/mask and no outputs. WARMUP snapshots only.
// OK makes one pair available after submission, until reset or the next
// accepted input. Use unique frame IDs. Compose takes NULL current, matching
// frameId, zero timestamp and no reset. Supply a nonempty fixed mask or
// nonempty phases as above. It never advances history. A stale ID is INVALID,
// no pair is NOT_READY. GPU timings report zero for the omitted stage.
// D3D12/Vulkan: same queue and record/submitted/cancel/retire rules for each
// call. Cancel leaves the last submitted pair intact. Vulkan repeats its size
// and format. The SDK owns both snapshots and the motion field.
typedef struct FxRtConfig11 {
    uint32_t structSize, algorithm, shaderVariant, weightCount;
    const float* weights; // copied at create, 121 for MODEL_2X, otherwise NULL
    uint32_t options, lumaMode; // FXRT_* option bits and FX_LUMA_* from frayxel.h
} FxRtConfig11;

typedef struct FxRtCaps11 {
    uint32_t structSize, flags, maxFlowMultiplier, maxModelMultiplier;
} FxRtCaps11;

typedef struct FxRtResult11 {
    uint32_t structSize, validMask; // submitted slots, not a completion fence
    uint64_t previousId, currentId;
} FxRtResult11;

typedef struct FxRtTiming11 {
    uint32_t structSize, validMask;
    uint64_t previousId, currentId;
    double flowMs, fusionMs;
} FxRtTiming11;

typedef FxRtConfig11 FxRtConfig;
typedef FxRtCaps11 FxRtCaps;
typedef FxRtResult11 FxRtResult;
typedef FxRtTiming11 FxRtTiming;
enum { FXRT_SLOT_COUNT = 3 };
