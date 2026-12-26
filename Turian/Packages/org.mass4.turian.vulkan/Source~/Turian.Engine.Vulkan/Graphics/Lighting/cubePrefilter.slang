// Filters one mip of a prefiltered cube: mips 0..4 are GGX lobes of roughness mip / 4, mip 5 is the cosine-convolved
// mean radiance. Run once per mip; Dispatch(ceil(size of mip / 8), ceil(size of mip / 8), 6).
// Set 0: binding 0 = source cube with its full box-filtered mip chain; 1 = sampler (linear, linear mips);
// 2 = every layer of the destination mip as rgba16f 2D array (storage). Push constants (8 bytes): uint mip, uint
// layer (first of the destination cube's six layers).
#include "cubeCommon.slang"

static const uint ggxSamples = 64;
static const uint diffuseSource = 16; // face size the cosine convolution integrates over

struct PrefilterPush {
    uint mip;
    uint layer;
};

[[vk::push_constant]] ConstantBuffer<PrefilterPush> push;
[[vk::binding(0, 0)]] TextureCube<float4> source;
[[vk::binding(1, 0)]] SamplerState sourceSampler;
[[vk::binding(2, 0)]] [[vk::image_format("rgba16f")]] RWTexture2DArray<float4> target;

float3 diffuse(float3 N, float sourceSize) {
    uint size = min(uint(sourceSize), diffuseSource);
    float level = log2(sourceSize / float(size));
    float3 sum = float3(0.0);
    float total = 0.0;
    for (uint face = 0; face < 6; face++) {
        for (uint y = 0; y < size; y++) {
            for (uint x = 0; x < size; x++) {
                float2 st = texelSt(uint2(x, y), size);
                float3 ray = faceDirection(face, st);
                float cosine = dot(N, normalize(ray));
                if (cosine <= 0.0) continue;
                float lengthSquared = dot(ray, ray);
                float weight = cosine / (lengthSquared * sqrt(lengthSquared)); // solid angle of the texel
                sum += source.SampleLevel(sourceSampler, ray, level).rgb * weight;
                total += weight;
            }
        }
    }
    return sum / total;
}

/// GGX importance sampling with N = V = R; each sample reads the mip whose texel matches its solid angle.
float3 specular(float3 N, float roughness, float sourceSize) {
    float a = roughness * roughness;
    float a2 = a * a;
    float3 up = abs(N.y) < 0.99 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0);
    float3 T = normalize(cross(up, N));
    float3 B = cross(N, T);
    float texelAngle = 4.0 * PI / (6.0 * sourceSize * sourceSize);

    float3 sum = float3(0.0);
    float total = 0.0;
    for (uint i = 0; i < ggxSamples; i++) {
        float2 xi = float2(float(i) / float(ggxSamples), float(reversebits(i)) * 2.3283064365386963e-10);
        float phi = 2.0 * PI * xi.x;
        float cosTheta = sqrt((1.0 - xi.y) / (1.0 + (a2 - 1.0) * xi.y));
        float sinTheta = sqrt(max(1.0 - cosTheta * cosTheta, 0.0));
        float3 H = (T * cos(phi) + B * sin(phi)) * sinTheta + N * cosTheta;
        float3 L = 2.0 * dot(N, H) * H - N;
        float cosine = dot(N, L);
        if (cosine <= 0.0) continue;
        float denom = cosTheta * cosTheta * (a2 - 1.0) + 1.0;
        float pdf = a2 / (PI * denom * denom) * 0.25;
        float sampleAngle = 1.0 / (float(ggxSamples) * pdf + 1e-4);
        float level = max(0.5 * log2(sampleAngle / texelAngle) + 1.0, 0.0);
        sum += source.SampleLevel(sourceSampler, L, level).rgb * cosine;
        total += cosine;
    }
    return sum / max(total, 1e-4);
}

[shader("compute")]
[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID) {
    uint size, height, layers;
    target.GetDimensions(size, height, layers);
    if (id.x >= size || id.y >= size) return;

    uint sourceWidth, sourceHeight, levels;
    source.GetDimensions(0, sourceWidth, sourceHeight, levels);
    float sourceSize = float(sourceWidth);

    float3 N = normalize(faceDirection(id.z, texelSt(id.xy, size)));
    float3 colour;
    if (push.mip == 0u) {
        colour = source.SampleLevel(sourceSampler, N, max(log2(sourceSize / float(size)), 0.0)).rgb;
    } else if (push.mip >= 5u) {
        colour = diffuse(N, sourceSize);
    } else {
        colour = specular(N, float(push.mip) / 4.0, sourceSize);
    }
    target[uint3(id.xy, push.layer + id.z)] = float4(colour, 1.0);
}
