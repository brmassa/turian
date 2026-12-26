// Edge-aware 4x4 filter over one period of the GTAO noise, upsampling to full resolution on the way.
//
// Set 0: 0 uniform buffer (LightingUbo)
//        1 sampled image  depth, full resolution
//        2 sampled image  normal / roughness, full resolution
//        3 sampled image  raw visibility from gtao (r), half or full resolution
//        4 storage image  rgba8, r = visibility, full resolution (the lit shaders' ambientOcclusion)
// No push constants. Dispatch: ceil(outputSize / 8).

#include "screenSpace.slang"

[[vk::binding(1, 0)]] Texture2D<float> depthMap;
[[vk::binding(2, 0)]] Texture2D<float4> normalMap;
[[vk::binding(3, 0)]] Texture2D<float4> rawVisibility;
[[vk::binding(4, 0)]] [[vk::image_format("rgba8")]] RWTexture2D<float4> output;

[shader("compute")]
[numthreads(8, 8, 1)]
void computeMain(uint3 id : SV_DispatchThreadID) {
    int2 size;
    int2 rawSize;
    output.GetDimensions(size.x, size.y);
    rawVisibility.GetDimensions(rawSize.x, rawSize.y);
    int2 pixel = int2(id.xy);
    if (any(pixel >= size)) return;

    float depth = depthMap[pixel];
    if (depth >= 1.0) {
        output[pixel] = float4(1.0);
        return;
    }
    float2 uv = (float2(pixel) + 0.5) / float2(size);
    float3 P = worldPosition(uv, depth);
    float3 N = decodeNormal(normalMap[pixel].rg);
    float pixelSize = length(worldPosition(uv + float2(1.0 / size.x, 0.0), depth) - P);

    float2 position = (float2(pixel) + 0.5) * float2(rawSize) / float2(size) - 0.5;
    int2 first = int2(floor(position)) - 1;
    float sum = 0.0;
    float total = 0.0;
    for (int y = 0; y < 4; y++) {
        for (int x = 0; x < 4; x++) {
            int2 tap = clamp(first + int2(x, y), int2(0), rawSize - 1);
            int2 guide = guidePixel(tap, rawSize, size);
            float tapDepth = depthMap[guide];
            if (tapDepth >= 1.0) continue;
            float3 tapPosition = worldPosition((float2(guide) + 0.5) / float2(size), tapDepth);
            float weight = surfaceWeight(P, N, pixelSize, tapPosition, decodeNormal(normalMap[guide].rg));
            sum += rawVisibility[tap].r * weight;
            total += weight;
        }
    }
    int2 nearest = clamp(int2(round(position)), int2(0), rawSize - 1);
    output[pixel] = float4(total > 1e-4 ? sum / total : rawVisibility[nearest].r);
}
