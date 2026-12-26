// Writes mip 0 of the six faces of the environment cube from a three-colour gradient or an equirectangular HDR image.
// Radiance is clamped to 256 per channel (hue kept) against fireflies. Dispatch(ceil(size / 8), ceil(size / 8), 6).
// Set 0: binding 0 = cube mip 0 as rgba16f 2D array (storage); 1 = equirectangular source; 2 = its sampler (linear,
// repeat in U, clamp in V). Bindings 1 and 2 must be valid in gradient mode too.
// Push constants (56 bytes): float4 sky, float4 horizon, float4 ground (linear rgb), float rotation (radians around
// +Y), uint source (0 = gradient, 1 = equirectangular).
#include "cubeCommon.slang"

struct FillPush {
    float4 sky;
    float4 horizon;
    float4 ground;
    float rotation;
    uint source;
};

[[vk::push_constant]] ConstantBuffer<FillPush> push;
[[vk::binding(0, 0)]] [[vk::image_format("rgba16f")]] RWTexture2DArray<float4> cube;
[[vk::binding(1, 0)]] Texture2D<float4> equirect;
[[vk::binding(2, 0)]] SamplerState equirectSampler;

[shader("compute")]
[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID) {
    uint size, height, layers;
    cube.GetDimensions(size, height, layers);
    if (id.x >= size || id.y >= size) return;

    float3 d = normalize(faceDirection(id.z, texelSt(id.xy, size)));
    float3 colour;
    if (push.source == 0u) {
        float3 pole = d.y >= 0.0 ? push.sky.rgb : push.ground.rgb;
        colour = lerp(push.horizon.rgb, pole, smoothstep(0.0, 1.0, abs(d.y)));
    } else {
        float s = sin(push.rotation);
        float c = cos(push.rotation);
        float3 r = float3(c * d.x - s * d.z, d.y, s * d.x + c * d.z);
        float2 uv = float2(atan2(r.x, -r.z) / (2.0 * PI) + 0.5, acos(clamp(r.y, -1.0, 1.0)) / PI);
        uint width, rows, levels;
        equirect.GetDimensions(0, width, rows, levels);
        // A cube face spans a quarter of the image's width; explicit because of the wrap seam.
        float level = max(log2(float(width) / (4.0 * float(size))), 0.0);
        colour = equirect.SampleLevel(equirectSampler, uv, level).rgb;
    }
    cube[id] = float4(safeRadiance(colour), 1.0);
}
