// Draws the HDR scene over the background colour in the host's display render pass. The HDR image holds
// premultiplied colour and coverage, so the background reaches the screen exactly where nothing was drawn.

struct CompositePush {
    float4 background;
    float exposure;
    uint tonemapper; // the Tonemapper enum: 0 ACES, 1 AgX, 2 Khronos neutral, 3 Reinhard
    float bloom;     // the share of the glow, 0 without one
};

[[vk::binding(0, 0)]] Texture2D<float4> hdr;
[[vk::binding(1, 0)]] Texture2D<float4> glow;
[[vk::binding(2, 0)]] SamplerState linearClamp;
[[vk::push_constant]] CompositePush push;

[shader("vertex")]
float4 vsMain(uint vertex : SV_VulkanVertexID) : SV_Position {
    // One triangle covering the screen.
    return float4(float2((vertex << 1) & 2, vertex & 2) * 2.0 - 1.0, 0.0, 1.0);
}

float3 aces(float3 x) {
    return saturate((x * (2.51 * x + 0.03)) / (x * (2.43 * x + 0.59) + 0.14));
}

// Minimal AgX by Benjamin Wrensch (MIT).
float3 agx(float3 color) {
    static const float3x3 inset = float3x3(
        0.842479062253094, 0.0784335999999992, 0.0792237451477643,
        0.0423282422610123, 0.878468636469772, 0.0791661274605434,
        0.0423756549057051, 0.0784336, 0.879142973793104);
    static const float3x3 outset = float3x3(
        1.19687900512017, -0.0980208811401368, -0.0990297440797205,
        -0.0528968517574562, 1.15190312990417, -0.0989611768448433,
        -0.0529716355144438, -0.0980434501171241, 1.15107367264116);
    float3 x = mul(inset, color);
    x = (clamp(log2(max(x, 1e-10)), -12.47393, 4.026069) + 12.47393) / 16.5;
    float3 x2 = x * x;
    float3 x4 = x2 * x2;
    x = 15.5 * x4 * x2 - 40.14 * x4 * x + 31.96 * x4 - 6.868 * x2 * x + 0.4298 * x2 + 0.1191 * x - 0.00232;
    // The curve's output is display encoded; the sRGB target encodes again, so decode here.
    return pow(max(mul(outset, x), 0.0), 2.2);
}

// Khronos PBR Neutral.
float3 neutral(float3 color) {
    const float start = 0.8 - 0.04;
    const float desaturation = 0.15;
    float lowest = min(color.r, min(color.g, color.b));
    color -= lowest < 0.08 ? lowest - 6.25 * lowest * lowest : 0.04;
    float peak = max(color.r, max(color.g, color.b));
    if (peak < start) return color;
    float range = 1.0 - start;
    float compressed = 1.0 - range * range / (peak + range - start);
    color *= compressed / peak;
    float blend = 1.0 - 1.0 / (desaturation * (peak - compressed) + 1.0);
    return lerp(color, float3(compressed), blend);
}

float3 tonemap(float3 color) {
    if (push.tonemapper == 1u) return saturate(agx(color));
    if (push.tonemapper == 2u) return saturate(neutral(color));
    if (push.tonemapper == 3u) return color / (1.0 + color);
    return aces(color);
}

// Half a display step of noise, applied in encoded space, hides banding in dark gradients.
float3 dither(float3 color, float2 pixel) {
    float3 encoded = select(color <= 0.0031308, color * 12.92, 1.055 * pow(color, 1.0 / 2.4) - 0.055);
    float3 noise = frac(dot(float2(171.0, 231.0), pixel).xxx / float3(103.0, 71.0, 97.0));
    encoded = saturate(encoded + (noise - 0.5) / 255.0);
    return select(encoded <= 0.04045, encoded / 12.92, pow((encoded + 0.055) / 1.055, 2.4));
}

[shader("fragment")]
float4 psMain(float4 pixel : SV_Position) : SV_Target0 {
    float4 scene = hdr.Load(int3(int2(pixel.xy), 0));
    float coverage = saturate(scene.a);
    if (coverage <= 0.0) return push.background;
    float3 light = max(scene.rgb / coverage, 0.0);
    if (push.bloom > 0.0) {
        float2 size;
        hdr.GetDimensions(size.x, size.y);
        light = lerp(light, glow.SampleLevel(linearClamp, pixel.xy / size, 0.0).rgb, push.bloom);
    }
    float3 color = dither(tonemap(light * push.exposure), pixel.xy);
    return float4(lerp(push.background.rgb, color, coverage), coverage + push.background.a * (1.0 - coverage));
}
