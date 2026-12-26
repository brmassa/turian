// Spatial filter over the SSR trace, wider on rougher surfaces, then a temporal blend with the previous result
// clamped to what the trace holds around the pixel now.
//
// Set 0: 0 uniform buffer (LightingUbo)
//        1 sampled image  depth, full resolution
//        2 sampled image  normal / roughness, full resolution
//        3 sampled image  trace from ssr (rgba16f), half or full resolution
//        4 sampled image  this shader's output of the previous frame, full resolution
//        5 sampler        linear, clamp to edge
//        6 storage image  rgba16f, rgb = radiance, a = confidence, full resolution (screenReflections)
//        7 sampled image  object motion, full resolution
// Push constants (4 bytes): float historyWeight (0 when the history image holds nothing valid, else about 0.9; scaled
// here by roughness).
// Dispatch: ceil(outputSize / 8).
// shortcut: history is reprojected with the surface, not the reflected point, so sharp reflections lag behind a
// moving camera within the clamp; store the hit distance and reproject that point if the lag shows.

#include "screenSpace.slang"

[[vk::binding(1, 0)]] Texture2D<float> depthMap;
[[vk::binding(2, 0)]] Texture2D<float4> normalMap;
[[vk::binding(3, 0)]] Texture2D<float4> traced;
[[vk::binding(4, 0)]] Texture2D<float4> history;
[[vk::binding(5, 0)]] SamplerState linearClamp;
[[vk::binding(6, 0)]] [[vk::image_format("rgba16f")]] RWTexture2D<float4> output;
[[vk::binding(7, 0)]] Texture2D<float2> motionMap;

struct Push {
    float historyWeight;
};
[[vk::push_constant]] Push push;

/// Premultiplied by confidence for filtering, and weighted down by brightness against fireflies.
float4 compress(float4 value) {
    float peak = max(value.r, max(value.g, value.b));
    return float4(value.rgb / (1.0 + peak) * value.a, value.a);
}

float4 expand(float4 value) {
    if (value.a <= 1e-4) return float4(0.0);
    float3 color = value.rgb / value.a;
    float peak = max(color.r, max(color.g, color.b));
    return float4(color / max(1.0 - peak, 1e-3), saturate(value.a));
}

[shader("compute")]
[numthreads(8, 8, 1)]
void computeMain(uint3 id : SV_DispatchThreadID) {
    int2 size;
    int2 rawSize;
    output.GetDimensions(size.x, size.y);
    traced.GetDimensions(rawSize.x, rawSize.y);
    int2 pixel = int2(id.xy);
    if (any(pixel >= size)) return;

    float depth = depthMap[pixel];
    float4 surface = normalMap[pixel];
    float roughness = surface.b;
    if (depth >= 1.0 || roughness >= 0.6) {
        output[pixel] = float4(0.0);
        return;
    }
    float2 uv = (float2(pixel) + 0.5) / float2(size);
    float3 P = worldPosition(uv, depth);
    float3 N = decodeNormal(surface.rg);
    float pixelSize = length(worldPosition(uv + float2(1.0 / size.x, 0.0), depth) - P);

    float2 position = (float2(pixel) + 0.5) * float2(rawSize) / float2(size) - 0.5;
    int2 centre = int2(round(position));
    float spread = 1.0 + 4.0 * roughness;
    float sharpness = lerp(4.0, 0.5, saturate(roughness * 5.0));
    float4 sum = float4(0.0);
    float total = 0.0;
    float4 lowest = float4(1e9);
    float4 highest = float4(-1e9);
    for (int y = -1; y <= 1; y++) {
        for (int x = -1; x <= 1; x++) {
            float4 near = compress(traced[clamp(centre + int2(x, y), int2(0), rawSize - 1)]);
            lowest = min(lowest, near);
            highest = max(highest, near);

            int2 tap = clamp(int2(round(position + float2(x, y) * spread)), int2(0), rawSize - 1);
            // Rough reflections are noisy, so their clamp also covers the filter's wider footprint.
            float4 wide = compress(traced[tap]);
            lowest = min(lowest, wide);
            highest = max(highest, wide);
            int2 guide = guidePixel(tap, rawSize, size);
            float tapDepth = depthMap[guide];
            if (tapDepth >= 1.0) continue;
            float3 tapPosition = worldPosition((float2(guide) + 0.5) / float2(size), tapDepth);
            float2 offset = (float2(tap) - position) / spread;
            float weight = exp(-sharpness * dot(offset, offset))
                * surfaceWeight(P, N, pixelSize, tapPosition, decodeNormal(normalMap[guide].rg));
            sum += wide * weight;
            total += weight;
        }
    }
    float4 current = total > 1e-4 ? sum / total : compress(traced[clamp(centre, int2(0), rawSize - 1)]);

    float3 previous = previousPlace(uv, depth, motionMap[pixel]);
    if (push.historyWeight > 0.0 && previous.z > 0.0) {
        float2 previousUv = previous.xy;
        if (all(previousUv >= 0.0) && all(previousUv <= 1.0)) {
            float4 old = compress(max(history.SampleLevel(linearClamp, previousUv, 0.0), 0.0));
            // A mirror's trace is nearly noise-free and shows lag most; noise on rougher surfaces needs a longer average.
            float keep = push.historyWeight * lerp(0.65, 1.05, saturate(roughness * 4.0));
            current = lerp(current, clamp(old, lowest, highest), keep);
        }
    }
    output[pixel] = expand(current);
}
