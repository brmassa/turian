// Shared by the two probe atlas shaders: the per-probe request and the octahedral tile layout of lighting.slang.
#include "cubeCommon.slang"

static const uint probesPerRow = 128;

/// One probe of a dispatch (32 bytes). hysteresis: share of the old value kept, 0 for a new probe, -1 to invalidate the
/// probe and -2 to fade a new one in by a step (nothing is read from the capture then).
struct ProbeUpdate {
    uint index;        // storage index of the probe in its volume
    uint layer;        // atlas layer of the volume
    uint capture;      // cube slot of the capture arrays: layers capture * 6 .. capture * 6 + 5
    float hysteresis;
    float maxDistance; // 1.5 * length(spacing)
    float nearPlane;   // of the capture's 90 degree projection
    float farPlane;
    float unused;
};

float3 octDecode(float2 encoded) {
    float3 n = float3(encoded, 1.0 - abs(encoded.x) - abs(encoded.y));
    float fold = saturate(-n.z);
    n.x += n.x >= 0.0 ? -fold : fold;
    n.y += n.y >= 0.0 ? -fold : fold;
    return normalize(n);
}

/// The direction of a tile texel; a border texel takes the direction of the interior texel across the octahedral
/// seam, so the gutter needs no copy pass.
float3 tileDirection(int2 texel, int interior) {
    int last = interior + 1;
    bool edgeX = texel.x == 0 || texel.x == last;
    bool edgeY = texel.y == 0 || texel.y == last;
    int2 source = texel;
    if (edgeX && edgeY) {
        source = int2(texel.x == 0 ? interior : 1, texel.y == 0 ? interior : 1);
    } else if (edgeY) {
        source = int2(last - texel.x, texel.y == 0 ? 1 : interior);
    } else if (edgeX) {
        source = int2(texel.x == 0 ? 1 : interior, last - texel.y);
    }
    return octDecode((float2(source - 1) + 0.5) / float(interior) * 2.0 - 1.0);
}

int3 atlasTexel(ProbeUpdate probe, uint2 texel, uint tile) {
    uint2 corner = uint2(probe.index % probesPerRow, probe.index / probesPerRow) * tile;
    return int3(int2(corner + texel), int(probe.layer));
}
