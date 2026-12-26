// Blends captured depth cubes into the distance atlas: each probe's 16 x 16 tile (14 x 14 plus border) stores the
// mean radial distance and mean squared distance. Dispatch(2, 2, probe count).
// Set 0: binding 0 = StructuredBuffer<ProbeUpdate> (probeCommon.slang); 1 = capture depth 2D array, 6 layers per
// slot; 2 = atlas, rgba16f 2D array (storage, read and write; xy used).
// No push constants. Clear the atlas once on creation; invalidated probes are left as they are.
// shortcut: back faces are not told apart, classify or relocate probes when ones inside geometry show.
#include "probeCommon.slang"

static const int interior = 14;
static const float sharpness = 50.0;
static const float minimumCosine = 0.8; // 0.8 ^ 50 is about 1e-5: texels further off cannot matter

[[vk::binding(0, 0)]] StructuredBuffer<ProbeUpdate> probes;
[[vk::binding(1, 0)]] Texture2DArray<float> captureDepth;
[[vk::binding(2, 0)]] [[vk::image_format("rgba16f")]] RWTexture2DArray<float4> atlas;

[shader("compute")]
[numthreads(8, 8, 1)]
void main(uint3 group : SV_GroupID, uint3 id : SV_DispatchThreadID) {
    ProbeUpdate probe = probes[group.z];
    if (probe.hysteresis < 0.0) return;

    int3 texel = atlasTexel(probe, id.xy, interior + 2);
    float3 n = tileDirection(int2(id.xy), interior);
    uint size, height, layers;
    captureDepth.GetDimensions(size, height, layers);
    float2 sum = float2(0.0);
    float total = 0.0;
    for (uint face = 0; face < 6; face++) {
        for (uint y = 0; y < size; y++) {
            for (uint x = 0; x < size; x++) {
                float3 ray = faceDirection(face, texelSt(uint2(x, y), size));
                float stretch = length(ray); // radial distance per unit of view depth
                float cosine = dot(n, ray) / stretch;
                if (cosine <= minimumCosine) continue;
                float weight = pow(cosine, sharpness) / (stretch * stretch * stretch);
                float depth = captureDepth.Load(int4(x, y, probe.capture * 6 + face, 0));
                // The sky is depth 1: it counts as light at the maximum distance.
                float distance = probe.maxDistance;
                if (depth < 1.0) {
                    float view = probe.nearPlane * probe.farPlane
                        / (probe.farPlane - depth * (probe.farPlane - probe.nearPlane));
                    distance = min(view * stretch, probe.maxDistance);
                }
                sum += float2(distance, distance * distance) * weight;
                total += weight;
            }
        }
    }

    bool fresh = probe.hysteresis <= 0.0;
    float2 old = atlas[texel].xy;
    if (total <= 0.0) {
        if (fresh) atlas[texel] = float4(probe.maxDistance, probe.maxDistance * probe.maxDistance, 0.0, 0.0);
        return;
    }
    float2 moments = sum / total;
    atlas[texel] = float4(fresh ? moments : lerp(moments, old, probe.hysteresis), 0.0, 0.0);
}
