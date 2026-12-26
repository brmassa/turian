// Shared by the screen-space passes. Binding (0, 0) is the same uniform buffer the lit shaders read as LightingUbo
// (lighting.slang); this declares its leading members only, so the two layouts must change together.

static const float PI = 3.14159265359;

struct ScreenSpaceUbo {
    column_major float4x4 viewProjection;
    column_major float4x4 inverseViewProjection;
    column_major float4x4 previousViewProjection;
    column_major float4x4 cascadeMatrices[5]; // unused, keeps the offsets
    float4 cascades[5];                       // unused
    float4 directionalShadow;                 // unused
    float4 pointShadows[10];                  // unused
    float4 cameraPosition;                    // w = 1 for a perspective camera, 0 for an orthographic one
    float4 viewport;
    float4 features;
    float4 environment;                       // w = frame number
};

[[vk::binding(0, 0)]] ConstantBuffer<ScreenSpaceUbo> frame;

/// World position of what a pixel shows. The only reconstruction: it holds for perspective and orthographic cameras.
float3 worldPosition(float2 uv, float depth) {
    float4 h = mul(frame.inverseViewProjection, float4(uv * 2.0 - 1.0, depth, 1.0));
    return h.xyz / h.w;
}

/// Whether the motion map holds an object's own motion; elsewhere only the camera moved.
bool hasMotion(float2 motion) {
    return motion.x < 1000.0;
}

/// Where the previous frame shows a pixel's surface, as a uv; z <= 0 when that is behind its camera.
float3 previousPlace(float2 uv, float depth, float2 motion) {
    if (hasMotion(motion)) return float3(uv + motion, 1.0);
    float4 previous = mul(frame.previousViewProjection, float4(worldPosition(uv, depth), 1.0));
    return float3(previous.xy / previous.w * 0.5 + 0.5, previous.w);
}

/// Unit vector from a surface point towards the camera.
float3 towardsCamera(float3 position, float2 uv) {
    return frame.cameraPosition.w > 0.5
        ? normalize(frame.cameraPosition.xyz - position)
        : normalize(worldPosition(uv, 0.0) - worldPosition(uv, 1.0));
}

float3 decodeNormal(float2 stored) {
    float2 e = stored * 2.0 - 1.0;
    float3 n = float3(e, 1.0 - abs(e.x) - abs(e.y));
    float fold = saturate(-n.z);
    n.x += n.x >= 0.0 ? -fold : fold;
    n.y += n.y >= 0.0 ? -fold : fold;
    return normalize(n);
}

/// The full-resolution texel a pixel of a smaller (or equal) image takes its depth and normal from.
int2 guidePixel(int2 pixel, int2 size, int2 fullSize) {
    return min(int2((float2(pixel) + 0.5) * float2(fullSize) / float2(size)), fullSize - 1);
}

float interleavedGradientNoise(float2 pixel) {
    return frac(52.9829189 * frac(dot(pixel, float2(0.06711056, 0.00583715))));
}

/// 1 on the plane of the centre surface, falling off with the distance from it measured in pixel footprints.
float surfaceWeight(float3 centre, float3 normal, float pixelSize, float3 tap, float3 tapNormal) {
    float plane = abs(dot(normal, tap - centre)) / max(pixelSize, 1e-6);
    return exp(-plane * 0.5) * pow(saturate(dot(normal, tapNormal)), 8.0);
}
