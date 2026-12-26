// Ground-truth ambient occlusion (Jimenez et al.). Spatial noise with a 4x4 period only, removed by gtaoDenoise.
//
// Set 0: 0 uniform buffer (LightingUbo)
//        1 sampled image  depth, full resolution (1 sample)
//        2 sampled image  normal (rg, oct unorm) / roughness (b), full resolution
//        3 storage image  rgba8, r = visibility; half or full resolution, its size sets the pass resolution
// Push constants (16 bytes): float radius (metres); float power; int slices; int steps (per side of a slice).
// Dispatch: ceil(outputSize / 8).

#include "screenSpace.slang"

[[vk::binding(1, 0)]] Texture2D<float> depthMap;
[[vk::binding(2, 0)]] Texture2D<float4> normalMap;
[[vk::binding(3, 0)]] [[vk::image_format("rgba8")]] RWTexture2D<float4> output;

struct Push {
    float radius;
    float power;
    int slices;
    int steps;
};
[[vk::push_constant]] Push push;

float arc(float h, float n) {
    return 0.25 * (cos(n) + 2.0 * h * sin(n) - cos(2.0 * h - n));
}

/// Raises the horizon cosine towards one sample; samples near the radius fade out to avoid halos.
float horizon(float best, float2 pixel, int2 fullSize, float3 P, float3 V, float minimum) {
    if (any(pixel < 0.0) || any(pixel >= float2(fullSize))) return best;
    int2 texel = int2(pixel);
    float depth = depthMap[texel];
    if (depth >= 1.0) return best;
    float3 delta = worldPosition((float2(texel) + 0.5) / float2(fullSize), depth) - P;
    float squared = dot(delta, delta);
    if (squared < minimum * minimum) return best;
    float h = dot(delta, V) / sqrt(squared);
    float weight = saturate(2.0 * (1.0 - squared / (push.radius * push.radius)));
    return max(best, lerp(-1.0, h, weight));
}

[shader("compute")]
[numthreads(8, 8, 1)]
void computeMain(uint3 id : SV_DispatchThreadID) {
    int2 size;
    int2 fullSize;
    output.GetDimensions(size.x, size.y);
    depthMap.GetDimensions(fullSize.x, fullSize.y);
    int2 pixel = int2(id.xy);
    if (any(pixel >= size)) return;

    int2 guide = guidePixel(pixel, size, fullSize);
    float depth = depthMap[guide];
    if (depth >= 1.0) {
        output[pixel] = float4(1.0);
        return;
    }

    float2 uv = (float2(guide) + 0.5) / float2(fullSize);
    float3 P = worldPosition(uv, depth);
    float3 N = decodeNormal(normalMap[guide].rg);
    float3 V = towardsCamera(P, uv);
    float pixelSize = length(worldPosition(uv + float2(1.0 / fullSize.x, 0.0), depth) - P);
    // The upper bound keeps the samples of a surface close to the camera within reach of the texture cache.
    float radius = min(push.radius / max(pixelSize, 1e-6), 0.2 * float(fullSize.y));
    if (radius < 1.5) {
        output[pixel] = float4(1.0);
        return;
    }

    float angleNoise = float((((pixel.x + pixel.y) & 3) << 2) + (pixel.x & 3)) / 16.0;
    float stepNoise = float((pixel.y - pixel.x) & 3) / 4.0;
    float visibility = 0.0;
    for (int slice = 0; slice < push.slices; slice++) {
        float phi = (float(slice) + angleNoise) * PI / float(push.slices);
        float2 direction = float2(cos(phi), sin(phi));
        // Equal depth means a step parallel to the image plane, which gives the slice's tangent in world space.
        float3 tangent = worldPosition(uv + direction / float2(fullSize), depth) - P;
        float3 across = normalize(tangent - V * dot(tangent, V));
        float3 axis = normalize(cross(across, V));
        float3 projected = N - axis * dot(N, axis);
        float projectedLength = length(projected);
        float n = sign(dot(across, projected)) * acos(clamp(dot(projected, V) / max(projectedLength, 1e-5), -1.0, 1.0));

        float2 cosines = float2(-1.0);
        for (int i = 0; i < push.steps; i++) {
            float t = (float(i) + stepNoise) / float(push.steps);
            float2 offset = direction * max(t * t * radius, 1.0 + float(i));
            float2 centre = float2(guide) + 0.5;
            cosines.x = horizon(cosines.x, centre + offset, fullSize, P, V, pixelSize);
            cosines.y = horizon(cosines.y, centre - offset, fullSize, P, V, pixelSize);
        }
        float positive = n + min(acos(clamp(cosines.x, -1.0, 1.0)) - n, PI / 2.0);
        float negative = n + max(-acos(clamp(cosines.y, -1.0, 1.0)) - n, -PI / 2.0);
        visibility += projectedLength * (arc(positive, n) + arc(negative, n));
    }
    output[pixel] = float4(pow(saturate(visibility / float(push.slices)), push.power));
}
