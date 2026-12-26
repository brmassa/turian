// Temporal antialiasing: each frame samples the scene at another point inside the pixels, and this pass averages the
// frames. The history is followed with the motion of the camera and of objects, and clipped to the colours around the
// pixel now.
//
// Set 0: 0 uniform buffer (LightingUbo; its matrices hold this frame's jitter, except the previous one)
//        1 sampled image  the scene, jittered, premultiplied by its coverage
//        2 sampled image  depth
//        3 sampled image  this shader's output of the previous frame
//        4 sampler        linear, clamp to edge
//        5 storage image  rgba16f
//        6 sampled image  object motion
// Push constants (16 bytes): float2 jitter (in pixels), float keep (the history's weight, 0 without one),
// float showsMotion (1 to draw how many pixels each surface moved: red across, green along the height, full at 16).
// Dispatch: ceil(outputSize / 8).

#include "screenSpace.slang"

[[vk::binding(1, 0)]] Texture2D<float4> scene;
[[vk::binding(2, 0)]] Texture2D<float> depthMap;
[[vk::binding(3, 0)]] Texture2D<float4> history;
[[vk::binding(4, 0)]] SamplerState linearClamp;
[[vk::binding(5, 0)]] [[vk::image_format("rgba16f")]] RWTexture2D<float4> output;
[[vk::binding(6, 0)]] Texture2D<float2> motionMap;

struct Push {
    float2 jitter;
    float keep;
    float showsMotion;
};
[[vk::push_constant]] Push push;

/// Compressed so that a very bright pixel does not outweigh the others, then split into brightness and chroma.
float4 encode(float4 value) {
    float3 c = max(value.rgb, 0.0);
    c /= 1.0 + max(c.r, max(c.g, c.b));
    return float4(dot(c, float3(0.25, 0.5, 0.25)), dot(c, float3(0.5, 0.0, -0.5)), dot(c, float3(-0.25, 0.5, -0.25)),
        saturate(value.a));
}

float4 decode(float4 value) {
    float3 c = max(float3(value.x + value.y - value.z, value.x + value.z, value.x - value.y - value.z), 0.0);
    return float4(c / max(1.0 - max(c.r, max(c.g, c.b)), 1e-4), saturate(value.a));
}

/// Catmull-Rom, which keeps the history sharp while it moves; the corner taps weigh too little to matter.
float4 sampleHistory(float2 uv, float2 size) {
    float2 position = uv * size;
    float2 centre = floor(position - 0.5) + 0.5;
    float2 f = position - centre;
    float2 w0 = f * (-0.5 + f * (1.0 - 0.5 * f));
    float2 w1 = 1.0 + f * f * (-2.5 + 1.5 * f);
    float2 w2 = f * (0.5 + f * (2.0 - 1.5 * f));
    float2 w3 = f * f * (-0.5 + 0.5 * f);
    float2 w12 = w1 + w2;
    float2 p0 = (centre - 1.0) / size;
    float2 p12 = (centre + w2 / w12) / size;
    float2 p3 = (centre + 2.0) / size;
    float4 sum = history.SampleLevel(linearClamp, float2(p12.x, p0.y), 0.0) * (w12.x * w0.y);
    sum += history.SampleLevel(linearClamp, float2(p0.x, p12.y), 0.0) * (w0.x * w12.y);
    sum += history.SampleLevel(linearClamp, p12, 0.0) * (w12.x * w12.y);
    sum += history.SampleLevel(linearClamp, float2(p3.x, p12.y), 0.0) * (w3.x * w12.y);
    sum += history.SampleLevel(linearClamp, float2(p12.x, p3.y), 0.0) * (w12.x * w3.y);
    float total = w12.x * w0.y + w0.x * w12.y + w12.x * w12.y + w3.x * w12.y + w12.x * w3.y;
    return max(sum / total, 0.0);
}

[shader("compute")]
[numthreads(8, 8, 1)]
void computeMain(uint3 id : SV_DispatchThreadID) {
    int2 size;
    output.GetDimensions(size.x, size.y);
    int2 pixel = int2(id.xy);
    if (any(pixel >= size)) return;

    float4 sum = 0.0;
    float total = 0.0;
    float4 mean = 0.0;
    float4 square = 0.0;
    float nearest = 1.0;
    int2 front = pixel;
    for (int y = -1; y <= 1; y++) {
        for (int x = -1; x <= 1; x++) {
            int2 at = clamp(pixel + int2(x, y), int2(0), size - 1);
            float4 value = encode(scene[at]);
            // How far the sample lies from the middle of this pixel, once its jitter is undone.
            float2 offset = float2(x, y) - push.jitter;
            float weight = exp(-2.29 * dot(offset, offset));
            sum += value * weight;
            total += weight;
            mean += value;
            square += value * value;
            float depth = depthMap[at];
            if (depth < nearest) {
                nearest = depth;
                front = at;
            }
        }
    }

    float4 current = sum / total;
    float2 texel = 1.0 / float2(size);
    // Edges move with the nearest surface around them, or their history would come from the background.
    float2 frontUv = (float2(front) + 0.5) * texel;
    float2 motion = motionMap[front];
    bool visible = true;
    if (!hasMotion(motion)) {
        float3 before = previousPlace(frontUv, nearest, motion);
        motion = before.xy - (frontUv - push.jitter * texel);
        visible = before.z > 0.0;
    }
    if (push.showsMotion > 0.0) {
        output[pixel] = float4(abs(motion) * float2(size) / 16.0, 0.0, 1.0);
        return;
    }
    float2 uv = (float2(pixel) + 0.5) * texel + motion;
    if (push.keep > 0.0 && visible && all(uv >= 0.0) && all(uv <= 1.0)) {
        mean /= 9.0;
        float4 extent = 1.25 * sqrt(max(square / 9.0 - mean * mean, 0.0)) + 1e-4;
        float4 old = encode(sampleHistory(uv, float2(size)));
        float4 distance = abs(old - mean) / extent;
        float outside = max(distance.x, max(distance.y, distance.z));
        old.rgb = outside > 1.0 ? mean.rgb + (old.rgb - mean.rgb) / outside : old.rgb;
        old.a = clamp(old.a, mean.a - extent.a, mean.a + extent.a);
        current = lerp(current, old, push.keep);
    }
    output[pixel] = decode(current);
}
