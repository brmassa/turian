// The glow around bright surfaces: a chain of ever smaller images of the scene, blurred on the way down and again when
// each is mixed into the one above it. There is no threshold: the composite mixes the result in, which keeps the
// scene's energy.
//
// Set 0: 1 sampled image  the scene, or the mip this step reads
//        2 sampler        linear, clamp to edge
//        3 storage image  rgba16f, the mip this step writes
// Push constants (8 bytes): uint step (0 = scene to the first mip, 1 = down, 2 = up), float scatter (the share of the
// smaller mip when going up).
// Dispatch: ceil(outputSize / 8).

[[vk::binding(1, 0)]] Texture2D<float4> source;
[[vk::binding(2, 0)]] SamplerState linearClamp;
[[vk::binding(3, 0)]] [[vk::image_format("rgba16f")]] RWTexture2D<float4> output;

struct Push {
    uint step;
    float scatter;
};
[[vk::push_constant]] Push push;

float3 tap(float2 uv, float2 offset) {
    return max(source.SampleLevel(linearClamp, uv + offset, 0.0).rgb, 0.0);
}

/// Weighs a block of taps down by its brightness, so that one very bright pixel does not flicker through the chain.
float4 block(float3 color, float weight) {
    weight /= push.step == 0u ? 1.0 + max(color.r, max(color.g, color.b)) : 1.0;
    return float4(color * weight, weight);
}

/// Thirteen taps in five overlapping blocks (Jimenez 2014), which does not shimmer as plain halving does.
float3 down(float2 uv, float2 texel) {
    float3 a = tap(uv, texel * float2(-2, -2));
    float3 b = tap(uv, texel * float2(0, -2));
    float3 c = tap(uv, texel * float2(2, -2));
    float3 d = tap(uv, texel * float2(-1, -1));
    float3 e = tap(uv, texel * float2(1, -1));
    float3 f = tap(uv, texel * float2(-2, 0));
    float3 g = tap(uv, 0.0);
    float3 h = tap(uv, texel * float2(2, 0));
    float3 i = tap(uv, texel * float2(-1, 1));
    float3 j = tap(uv, texel * float2(1, 1));
    float3 k = tap(uv, texel * float2(-2, 2));
    float3 l = tap(uv, texel * float2(0, 2));
    float3 m = tap(uv, texel * float2(2, 2));
    float4 sum = block((d + e + i + j) * 0.25, 0.5);
    sum += block((a + b + f + g) * 0.25, 0.125);
    sum += block((b + c + g + h) * 0.25, 0.125);
    sum += block((f + g + k + l) * 0.25, 0.125);
    sum += block((g + h + l + m) * 0.25, 0.125);
    return sum.rgb / sum.a;
}

float3 tent(float2 uv, float2 texel) {
    float3 sum = 0.0;
    for (int y = -1; y <= 1; y++) {
        for (int x = -1; x <= 1; x++) {
            sum += tap(uv, texel * float2(x, y)) * float((2 - abs(x)) * (2 - abs(y)));
        }
    }
    return sum / 16.0;
}

[shader("compute")]
[numthreads(8, 8, 1)]
void computeMain(uint3 id : SV_DispatchThreadID) {
    uint2 size;
    uint2 sourceSize;
    output.GetDimensions(size.x, size.y);
    source.GetDimensions(sourceSize.x, sourceSize.y);
    if (any(id.xy >= size)) return;

    float2 uv = (float2(id.xy) + 0.5) / float2(size);
    float2 texel = 1.0 / float2(sourceSize);
    float3 color = push.step == 2u
        ? lerp(output[id.xy].rgb, tent(uv, texel), push.scatter)
        : down(uv, texel);
    output[id.xy] = float4(color, 1.0);
}
