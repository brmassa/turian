// Screen-space reflections: a jittered linear march in screen space with binary refinement. A surface only counts
// when the ray ends up within its thickness, so the ray passes behind thin objects and carries on.
//
// Set 0: 0 uniform buffer (LightingUbo)
//        1 sampled image  depth, full resolution
//        2 sampled image  normal / roughness, full resolution
//        3 sampled image  previous frame's resolved HDR colour (premultiplied coverage)
//        4 sampler        linear, clamp to edge
//        5 storage image  rgba16f, rgb = radiance, a = confidence; half or full resolution
//        6 sampled image  object motion, full resolution
// Push constants (12 bytes): float maxDistance (metres); float thickness (metres); int steps.
// Dispatch: ceil(outputSize / 8).

#include "screenSpace.slang"

[[vk::binding(1, 0)]] Texture2D<float> depthMap;
[[vk::binding(2, 0)]] Texture2D<float4> normalMap;
[[vk::binding(3, 0)]] Texture2D<float4> previousColor;
[[vk::binding(4, 0)]] SamplerState linearClamp;
[[vk::binding(5, 0)]] [[vk::image_format("rgba16f")]] RWTexture2D<float4> output;
[[vk::binding(6, 0)]] Texture2D<float2> motionMap;

struct Push {
    float maxDistance;
    float thickness;
    int steps;
};
[[vk::push_constant]] Push push;

static const float fadeStartRoughness = 0.4;
static const float maxRoughness = 0.6;

/// How far behind the visible surface a ray point lies, in world units along the view ray; negative in front.
float behind(float3 ndc, int2 fullSize, out float sceneDepth) {
    float2 uv = ndc.xy * 0.5 + 0.5;
    int2 texel = clamp(int2(uv * float2(fullSize)), int2(0), fullSize - 1);
    sceneDepth = depthMap[texel];
    if (sceneDepth >= 1.0) return -1e9;
    float2 centre = (float2(texel) + 0.5) / float2(fullSize);
    float3 eye = worldPosition(centre, 0.0);
    return distance(worldPosition(centre, ndc.z), eye) - distance(worldPosition(centre, sceneDepth), eye);
}

float edgeFade(float2 uv) {
    float2 margin = min(uv, 1.0 - uv);
    return saturate(min(margin.x, margin.y) / 0.1);
}

/// GGX half vector around N, with the tail trimmed to keep the noise the filter has to remove low.
float3 sampleHalfVector(float3 N, float roughness, float2 random) {
    float a = roughness * roughness;
    float u = random.y * 0.7;
    float cosine = sqrt((1.0 - u) / (1.0 + (a * a - 1.0) * u));
    float sine = sqrt(saturate(1.0 - cosine * cosine));
    float phi = 2.0 * PI * random.x;
    float3 tangent = normalize(cross(N, abs(N.y) < 0.99 ? float3(0, 1, 0) : float3(1, 0, 0)));
    return normalize(tangent * (sine * cos(phi)) + cross(N, tangent) * (sine * sin(phi)) + N * cosine);
}

/// Reads the hit's colour from the previous frame and rates how far it can be trusted.
float4 shadeHit(float2 hitUv, float sceneDepth, int2 fullSize, float3 R, float roughness, float travelled) {
    int2 texel = clamp(int2(hitUv * float2(fullSize)), int2(0), fullSize - 1);
    float3 hitNormal = decodeNormal(normalMap[texel].rg);
    float3 previous = previousPlace(hitUv, sceneDepth, motionMap[texel]);
    if (previous.z <= 0.0) return float4(0.0);
    float2 previousUv = previous.xy;
    if (any(previousUv < 0.0) || any(previousUv > 1.0)) return float4(0.0);
    float4 color = previousColor.SampleLevel(linearClamp, previousUv, 0.0);
    if (!(color.a > 1e-3)) return float4(0.0);

    float confidence = color.a * edgeFade(hitUv) * edgeFade(previousUv)
        * (1.0 - smoothstep(0.8, 1.0, travelled))
        * (1.0 - smoothstep(-0.1, 0.1, dot(hitNormal, R)))
        * (1.0 - smoothstep(fadeStartRoughness, maxRoughness, roughness));
    // max() also turns a NaN from a broken history pixel into black.
    return float4(max(color.rgb / color.a, 0.0), saturate(confidence));
}

float4 trace(int2 pixel, int2 guide, int2 fullSize) {
    float depth = depthMap[guide];
    float4 surface = normalMap[guide];
    float roughness = surface.b;
    if (depth >= 1.0 || roughness >= maxRoughness) return float4(0.0);

    float2 uv = (float2(guide) + 0.5) / float2(fullSize);
    float3 P = worldPosition(uv, depth);
    float3 N = decodeNormal(surface.rg);
    float3 V = towardsCamera(P, uv);
    float frameNumber = fmod(frame.environment.w, 64.0);
    float2 noisePixel = float2(pixel) + 5.588238 * frameNumber;
    float2 random = float2(interleavedGradientNoise(noisePixel), interleavedGradientNoise(noisePixel.yx + 17.0));
    float3 R = reflect(-V, sampleHalfVector(N, roughness, random));
    if (dot(R, N) <= 0.0) R = reflect(-V, N);

    float pixelSize = length(worldPosition(uv + float2(1.0 / fullSize.x, 0.0), depth) - P);
    float3 origin = P + N * (2.0 * pixelSize);
    float4 start = mul(frame.viewProjection, float4(origin, 1.0));
    float4 end = mul(frame.viewProjection, float4(origin + R * push.maxDistance, 1.0));
    // Clip against the near plane (clip z = 0), so that a ray towards the camera stays projectable.
    if (end.z < 0.0) end = lerp(start, end, saturate(start.z / (start.z - end.z)) * 0.99);
    float3 from = start.xyz / start.w;
    float3 step = end.xyz / end.w - from;

    // Shorten the ray to the part that is on screen.
    float limit = 1.0;
    for (int i = 0; i < 2; i++) {
        if (abs(step[i]) > 1e-6) limit = min(limit, ((step[i] > 0.0 ? 1.0 : -1.0) - from[i]) / step[i]);
    }
    step *= saturate(limit);
    float pixels = length(step.xy * 0.5 * float2(fullSize));
    if (pixels < 1.0) return float4(0.0);

    float previous = 0.0;
    float sceneDepth;
    for (int i = 0; i < push.steps; i++) {
        // Steps grow with the distance, so contact reflections keep their detail.
        float linear01 = (float(i) + random.x) / float(push.steps);
        float s = min(max(linear01 * linear01, (float(i) + 1.0 + random.x) / pixels), 1.0);
        float gap = behind(from + step * s, fullSize, sceneDepth);
        if (gap > 0.0) {
            float unused;
            // Judged at this step's texel: a ray that was already far behind the surface there passes it by.
            float3 segmentStart = float3(from.xy + step.xy * s, from.z + step.z * previous);
            if (behind(segmentStart, fullSize, unused) <= push.thickness) {
                float low = previous;
                float high = s;
                for (int j = 0; j < 6; j++) {
                    float middle = 0.5 * (low + high);
                    if (behind(from + step * middle, fullSize, unused) > 0.0) high = middle;
                    else low = middle;
                }
                float3 hit = from + step * high;
                float hitGap = behind(hit, fullSize, sceneDepth);
                if (hitGap >= 0.0 && hitGap < push.thickness) {
                    return shadeHit(hit.xy * 0.5 + 0.5, sceneDepth, fullSize, R, roughness, s);
                }
            }
        }
        if (s >= 1.0) break;
        previous = s;
    }
    return float4(0.0);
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
    output[pixel] = trace(pixel, guidePixel(pixel, size, fullSize), fullSize);
}
