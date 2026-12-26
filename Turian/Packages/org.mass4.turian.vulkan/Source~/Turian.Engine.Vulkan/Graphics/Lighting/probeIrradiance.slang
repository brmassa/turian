// Blends captured radiance cubes into the irradiance atlas: each probe's 8 x 8 tile (6 x 6 plus border) stores
// sqrt of the cosine-weighted mean radiance, a = how far the probe has faded in. Dispatch(1, 1, probe count).
// Set 0: binding 0 = StructuredBuffer<ProbeUpdate> (probeCommon.slang); 1 = capture colour 2D array, 6 layers per
// slot; 2 = atlas, rgba16f 2D array (storage, read and write). No push constants.
#include "probeCommon.slang"

static const int interior = 6;
// A larger change of the encoded value than this is a real change of the scene, so the old value is dropped faster.
static const float changeThreshold = 0.2;
// ProbeGrid.FadeFrames steps make a new probe count in full.
static const float fadeStep = 1.0 / 16.0;

[[vk::binding(0, 0)]] StructuredBuffer<ProbeUpdate> probes;
[[vk::binding(1, 0)]] Texture2DArray<float4> captureColor;
[[vk::binding(2, 0)]] [[vk::image_format("rgba16f")]] RWTexture2DArray<float4> atlas;

[shader("compute")]
[numthreads(8, 8, 1)]
void main(uint3 group : SV_GroupID, uint3 local : SV_GroupThreadID) {
    ProbeUpdate probe = probes[group.z];
    int3 texel = atlasTexel(probe, local.xy, interior + 2);
    if (probe.hysteresis < -1.5) {
        float4 faded = atlas[texel];
        atlas[texel] = float4(faded.rgb, min(faded.a + fadeStep, 1.0));
        return;
    }
    if (probe.hysteresis < 0.0) {
        atlas[texel] = float4(0.0);
        return;
    }

    float3 n = tileDirection(int2(local.xy), interior);
    uint size, height, layers;
    captureColor.GetDimensions(size, height, layers);
    float3 sum = float3(0.0);
    float total = 0.0;
    for (uint face = 0; face < 6; face++) {
        for (uint y = 0; y < size; y++) {
            for (uint x = 0; x < size; x++) {
                float3 ray = faceDirection(face, texelSt(uint2(x, y), size));
                float cosine = dot(n, normalize(ray));
                if (cosine <= 0.0) continue;
                float lengthSquared = dot(ray, ray);
                float weight = cosine / (lengthSquared * sqrt(lengthSquared));
                float3 radiance = captureColor.Load(int4(x, y, probe.capture * 6 + face, 0)).rgb;
                sum += safeRadiance(radiance) * weight;
                total += weight;
            }
        }
    }

    float3 encoded = sqrt(sum / total);
    float4 old = atlas[texel];
    float keep = old.a < 0.5 ? 0.0 : probe.hysteresis;
    float3 change = abs(encoded - old.rgb);
    if (max(change.r, max(change.g, change.b)) > changeThreshold) keep = max(keep - 0.75, 0.0);
    atlas[texel] = float4(lerp(encoded, old.rgb, keep), probe.hysteresis <= 0.0 ? fadeStep : 1.0);
}
