// Helpers shared by the global illumination compute shaders (environment cube, prefilter and probe atlases).

static const float PI = 3.14159265359;

// Radiance above this is clamped, so a sun texel cannot turn into fireflies or a runaway probe bounce.
static const float maxRadiance = 256.0;

/// World direction (not normalized) of a point of a Vulkan cube face, st in [-1, 1]; layers are +X -X +Y -Y +Z -Z.
float3 faceDirection(uint face, float2 st) {
    switch (face) {
        case 0: return float3(1.0, -st.y, -st.x);
        case 1: return float3(-1.0, -st.y, st.x);
        case 2: return float3(st.x, 1.0, st.y);
        case 3: return float3(st.x, -1.0, -st.y);
        case 4: return float3(st.x, -st.y, 1.0);
        default: return float3(-st.x, -st.y, -1.0);
    }
}

float2 texelSt(uint2 texel, uint size) {
    return (float2(texel) + 0.5) / float(size) * 2.0 - 1.0;
}

/// Drops NaN and negative values and limits the brightest channel to maxRadiance, keeping the hue.
float3 safeRadiance(float3 colour) {
    if (any(isnan(colour))) return float3(0.0);
    colour = clamp(colour, float3(0.0), float3(65504.0));
    float peak = max(colour.r, max(colour.g, colour.b));
    return peak > maxRadiance ? colour * (maxRadiance / peak) : colour;
}
