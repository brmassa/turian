// Lighting shared by every lit surface: the global UBO (set 0), the lighting set (set 3) and shadeSurface, which adds
// direct light with shadows, indirect diffuse from irradiance volumes and indirect specular from probes and screen-space
// reflections. Included by the engine's lit shaders. The shader graph brick embeds this file.
// Colours are linear HDR; tone mapping happens in composite.slang.

static const int uboLights = 10;
static const int uboDirectionalLights = 4;
static const int viewCascades = 4;       // cascades fitted to the camera; the one after them covers the probe captures
static const int maxReflectionProbes = 8;
static const int maxIrradianceVolumes = 4;
static const float PI = 3.14159265359;

// Prefiltered cubes: mips 0..4 hold GGX lobes of roughness mip/4, mip 5 holds the cosine-convolved diffuse radiance.
static const float specularMips = 4.0;
static const float diffuseMip = 5.0;

// Probe atlases: 128 probes per row, each tile one texel of border around its octahedral map.
static const int probesPerRow = 128;
static const int irradianceTexels = 6;
static const int distanceTexels = 14;

struct PointLight {
    float4 position;  // w = bits of the layer mask the light reaches
    float4 color;     // w = intensity
};

struct DirectionalLight {
    float4 direction; // xyz = direction the light travels, normalized; w = bits of the layer mask the light reaches
    float4 color;     // w = intensity; zero disables the slot
};

struct GlobalUbo {
    column_major float4x4 projection;
    column_major float4x4 view;
    float4 front;
    float4 ambientColor;
    PointLight pointLights[uboLights];
    DirectionalLight directionalLights[uboDirectionalLights];
    float4 timing; // x = seconds the renderer has run
};

struct ReflectionProbe {
    float4 position; // xyz = capture position, w = intensity
    float4 boxMin;   // w = blend distance inside the box, in metres
    float4 boxMax;   // w = cube slot
};

struct IrradianceVolume {
    float4 origin;   // xyz = world position of the first cell's probe, w = blend distance inside the volume
    float4 spacing;  // xyz = distance between probes, w = intensity
    int4 counts;     // xyz = probes per axis, w = atlas layer
    int4 baseCell;   // xyz = grid cell of the first probe; a probe is stored at cell modulo counts
};

struct LightingUbo {
    column_major float4x4 viewProjection;
    column_major float4x4 inverseViewProjection;
    column_major float4x4 previousViewProjection;
    column_major float4x4 cascadeMatrices[viewCascades + 1];
    float4 cascades[viewCascades + 1]; // x = texel size in metres, y = depth range in metres, z = 1 when rendered
    float4 directionalShadow;          // x = directional slot with shadows or -1, y = normal bias in texels, z = tangent of the source's angular radius, w = shadow distance
    float4 pointShadows[uboLights];    // x = cube index or -1, y = far plane, z = normal bias in texels, w = source radius in metres
    float4 cameraPosition;             // w = 1 for a perspective camera, 0 for an orthographic one
    float4 viewport;                   // xy = size in pixels, zw = 1 / size
    float4 features;                   // x = ambient occlusion on, y = screen-space reflections on, z = debug view, w = 1 for a probe capture
    float4 environment;                // x = intensity, y = reflection probe count, z = irradiance volume count, w = frame number
    float4 shadowMaps;                 // x = 1 / cascade map size, y = 1 / point map size, z = point map near plane, w = unused
    ReflectionProbe probes[maxReflectionProbes];
    IrradianceVolume volumes[maxIrradianceVolumes];
};

[[vk::binding(0, 0)]] ConstantBuffer<GlobalUbo> ubo;

[[vk::binding(0, 3)]] ConstantBuffer<LightingUbo> lighting;
[[vk::binding(1, 3)]] Texture2DArray<float> cascadeMaps;
[[vk::binding(2, 3)]] TextureCubeArray<float> pointShadowMaps;
[[vk::binding(3, 3)]] SamplerComparisonState shadowSampler;
[[vk::binding(4, 3)]] SamplerState linearClamp;
[[vk::binding(5, 3)]] SamplerState pointClamp;
[[vk::binding(6, 3)]] Texture2D<float> ambientOcclusion;
[[vk::binding(7, 3)]] Texture2D<float4> screenReflections;     // rgb = radiance, a = confidence
[[vk::binding(8, 3)]] TextureCubeArray<float4> environmentMaps; // slot 0 = environment, then reflection probes
[[vk::binding(9, 3)]] Texture2DArray<float4> probeIrradiance;  // rgb = sqrt of cosine-weighted mean radiance, a = 0 when empty, 1 when in full use
[[vk::binding(10, 3)]] Texture2DArray<float2> probeDistance;   // x = mean distance, y = mean squared distance

/// What a lit material hands to the shared lighting.
struct Surface {
    float3 position;
    float3 normal;          // shading normal, normalized
    float3 geometricNormal; // interpolated vertex normal, normalized
    float3 albedo;
    float metallic;
    float roughness;
    float occlusion;        // baked occlusion of the material, 1 = open
    float3 emissive;
    uint layerMask;
    float2 pixel;           // SV_Position.xy
    bool screenSpace;       // false for blended surfaces: the screen-space maps describe what is behind them
    float steps;            // 0 = smooth diffuse; n > 0 = direct diffuse quantized to n bands
};

float interleavedGradientNoise(float2 pixel) {
    return frac(52.9829189 * frac(dot(pixel, float2(0.06711056, 0.00583715))));
}

float2 vogelDisk(int index, int count, float rotation) {
    float angle = float(index) * 2.39996323 + rotation;
    return sqrt((float(index) + 0.5) / float(count)) * float2(cos(angle), sin(angle));
}

float2 octEncode(float3 direction) {
    float3 n = direction / (abs(direction.x) + abs(direction.y) + abs(direction.z));
    float2 side = float2(n.x >= 0.0 ? 1.0 : -1.0, n.y >= 0.0 ? 1.0 : -1.0);
    return n.z >= 0.0 ? n.xy : (1.0 - abs(n.yx)) * side;
}

float3 octDecode(float2 encoded) {
    float3 n = float3(encoded, 1.0 - abs(encoded.x) - abs(encoded.y));
    float fold = saturate(-n.z);
    n.x += n.x >= 0.0 ? -fold : fold;
    n.y += n.y >= 0.0 ? -fold : fold;
    return normalize(n);
}

// --- BRDF ---

float3 fresnelSchlick(float cosTheta, float3 F0) {
    return F0 + (1.0 - F0) * pow(clamp(1.0 - cosTheta, 0.0, 1.0), 5.0);
}

float distributionGGX(float3 N, float3 H, float roughness) {
    float a = roughness * roughness;
    float a2 = a * a;
    float NdotH = max(dot(N, H), 0.0);
    float denom = NdotH * NdotH * (a2 - 1.0) + 1.0;
    return a2 / (PI * denom * denom);
}

float geometrySchlickGGX(float NdotV, float roughness) {
    // Direct-lighting remapping (k = (r+1)^2 / 8).
    float k = (roughness + 1.0) * (roughness + 1.0) / 8.0;
    return NdotV / (NdotV * (1.0 - k) + k);
}

float geometrySmith(float3 N, float3 V, float3 L, float roughness) {
    return geometrySchlickGGX(max(dot(N, V), 0.0), roughness) * geometrySchlickGGX(max(dot(N, L), 0.0), roughness);
}

/// One Cook-Torrance evaluation, shared by every light type.
float3 shadeLight(Surface s, float3 V, float3 L, float3 F0, float3 radiance) {
    float3 H = normalize(V + L);
    float NDF = distributionGGX(s.normal, H, s.roughness);
    float G = geometrySmith(s.normal, V, L, s.roughness);
    float3 F = fresnelSchlick(max(dot(H, V), 0.0), F0);
    float NdotL = max(dot(s.normal, L), 0.0);
    float3 specular = NDF * G * F / (4.0 * max(dot(s.normal, V), 0.0) * NdotL + 1e-4);
    float3 kD = (float3(1.0) - F) * (1.0 - s.metallic);
    if (s.steps > 0.5) NdotL = floor(NdotL * s.steps) / s.steps;
    return (kD * s.albedo / PI + specular) * radiance * NdotL;
}

/// Split-sum environment BRDF, analytic fit by Karis, so no lookup texture is needed.
float3 environmentBrdf(float3 F0, float roughness, float NdotV) {
    float4 r = roughness * float4(-1.0, -0.0275, -0.572, 0.022) + float4(1.0, 0.0425, 1.04, -0.04);
    float a004 = min(r.x * r.x, exp2(-9.28 * NdotV)) * r.x + r.y;
    float2 scaleBias = float2(-1.04, 1.04) * a004 + r.zw;
    return F0 * scaleBias.x + scaleBias.y;
}

// --- Shadows ---

// How the map depth of the receiver's plane changes per map UV, so a filter tap compares against the surface it lands
// on. The cascade matrices are orthographic, hence their rows are orthogonal axes.
float2 receiverSlope(int cascade, float3 normal) {
    float3 x = lighting.cascadeMatrices[cascade][0].xyz;
    float3 y = lighting.cascadeMatrices[cascade][1].xyz;
    float3 z = lighting.cascadeMatrices[cascade][2].xyz;
    float along = min(dot(normal, z) / length(z), -0.05);
    return float2(dot(normal, x) / dot(x, x), dot(normal, y) / dot(y, y)) * (-2.0 * length(z) / along);
}

float sampleCascade(int cascade, Surface s, float3 L, float rotation) {
    float4 info = lighting.cascades[cascade];
    // The offset grows with the slope, so faces turned towards the light keep their contact shadows.
    float slope = saturate(1.0 - dot(s.geometricNormal, L));
    float3 position = s.position + s.geometricNormal * (lighting.directionalShadow.y * info.x * (0.25 + slope));
    float3 clip = mul(lighting.cascadeMatrices[cascade], float4(position, 1.0)).xyz;
    float2 uv = clip.xy * 0.5 + 0.5;
    // Each tap clamps after adding its slope: casters flattened on the near plane must not shade a receiver there.
    float depth = clip.z;
    float2 gradient = receiverSlope(cascade, s.geometricNormal);
    float worldToUv = lighting.shadowMaps.x / info.x;
    float tangent = lighting.directionalShadow.z;
    float minimum = 1.5 * lighting.shadowMaps.x;
    float radius = minimum;
    if (tangent > 0.0 && lighting.features.w < 0.5) {
        // Percentage-closer soft shadows: the mean blocker distance sets the penumbra width.
        float search = clamp(tangent * info.y * 0.05 * worldToUv, minimum, 16.0 * lighting.shadowMaps.x);
        float blockers = 0.0, count = 0.0;
        for (int i = 0; i < 8; i++) {
            float2 offset = vogelDisk(i, 8, rotation) * search;
            float blocker = cascadeMaps.SampleLevel(pointClamp, float3(uv + offset, cascade), 0.0);
            if (blocker < depth + dot(gradient, offset)) { blockers += blocker; count += 1.0; }
        }
        if (count < 0.5) return 1.0;
        float width = (depth - blockers / count) * info.y * tangent * worldToUv;
        radius = clamp(width, minimum, 16.0 * lighting.shadowMaps.x);
    }

    float lit = 0.0;
    for (int i = 0; i < 16; i++) {
        float2 offset = vogelDisk(i, 16, rotation) * radius;
        lit += cascadeMaps.SampleCmpLevelZero(shadowSampler, float3(uv + offset, cascade),
            saturate(depth + dot(gradient, offset)));
    }
    return lit / 16.0;
}

/// The distance to a cascade's edge in clip units; negative outside it.
float cascadeMargin(int cascade, float3 position) {
    if (lighting.cascades[cascade].z < 0.5) return -1.0;
    float3 clip = mul(lighting.cascadeMatrices[cascade], float4(position, 1.0)).xyz;
    return clip.z > 1.0 ? -1.0 : 1.0 - max(abs(clip.x), abs(clip.y));
}

/// Visibility of the shadowed directional light, picking the sharpest cascade that holds the position.
float directionalVisibility(Surface s, float3 L) {
    float rotation = interleavedGradientNoise(s.pixel) * 2.0 * PI;
    if (lighting.features.w > 0.5) {
        return cascadeMargin(viewCascades, s.position) > 0.02 ? sampleCascade(viewCascades, s, L, rotation) : 1.0;
    }

    float viewDistance = length(s.position - lighting.cameraPosition.xyz);
    float fade = saturate((lighting.directionalShadow.w - viewDistance) / (0.1 * lighting.directionalShadow.w));
    if (fade <= 0.0) return 1.0;
    for (int i = 0; i < viewCascades; i++) {
        float margin = cascadeMargin(i, s.position);
        if (margin < 0.02) continue;
        float lit = sampleCascade(i, s, L, rotation);
        // The outer band blends into the next cascade, which hides the change of resolution.
        float blend = saturate((margin - 0.02) / 0.08);
        if (blend < 1.0 && i + 1 < viewCascades && cascadeMargin(i + 1, s.position) > 0.02) {
            lit = lerp(sampleCascade(i + 1, s, L, rotation), lit, blend);
        }
        return lerp(1.0, lit, fade);
    }
    return 1.0;
}

float cubeDepth(float axisDistance, float farPlane) {
    float nearPlane = lighting.shadowMaps.z;
    return farPlane / (farPlane - nearPlane) * (1.0 - nearPlane / max(axisDistance, nearPlane));
}

/// Visibility of a point light from its cube shadow map; 1 when the light has none.
float pointVisibility(int light, Surface s, float3 L, float distance) {
    float4 info = lighting.pointShadows[light];
    if (info.x < 0.0 || distance >= info.y) return 1.0;

    // A cube face spans 90 degrees, so a texel covers 2 * distance / size metres.
    float texel = 2.0 * distance * lighting.shadowMaps.y;
    float slope = saturate(1.0 - dot(s.geometricNormal, L));
    float3 position = s.position + s.geometricNormal * (info.z * texel * (0.25 + slope));
    float3 ray = position - ubo.pointLights[light].position.xyz;
    float plane = dot(s.geometricNormal, ray);

    float3 forward = normalize(ray);
    float3 tangent = normalize(cross(forward, abs(forward.y) < 0.99 ? float3(0, 1, 0) : float3(1, 0, 0)));
    float3 bitangent = cross(forward, tangent);
    float rotation = interleavedGradientNoise(s.pixel) * 2.0 * PI;
    float radius = max(1.5 * texel, info.w * 0.25);
    float lit = 0.0;
    for (int i = 0; i < 12; i++) {
        float2 disk = vogelDisk(i, 12, rotation) * radius;
        // Each tap compares against where its own ray meets the receiver's plane.
        float3 tap = ray + tangent * disk.x + bitangent * disk.y;
        float along = dot(s.geometricNormal, tap);
        float scale = abs(along) > 1e-5 ? clamp(plane / along, 0.8, 1.2) : 1.0;
        float3 axis = abs(tap) * scale;
        lit += pointShadowMaps.SampleCmpLevelZero(shadowSampler, float4(tap, info.x),
            cubeDepth(max(axis.x, max(axis.y, axis.z)), info.y));
    }
    return lit / 12.0;
}

// --- Indirect light ---

float3 environmentIrradiance(float3 N) {
    return environmentMaps.SampleLevel(linearClamp, float4(N, 0.0), diffuseMip).rgb * lighting.environment.x;
}

float2 probeUv(int3 cell, IrradianceVolume volume, float3 direction, int texels, float2 atlasSize) {
    int3 stored = ((cell % volume.counts.xyz) + volume.counts.xyz) % volume.counts.xyz;
    int index = stored.x + volume.counts.x * (stored.y + volume.counts.y * stored.z);
    float2 tile = float2(index % probesPerRow, index / probesPerRow) * float(texels + 2) + 1.0;
    return (tile + (octEncode(direction) * 0.5 + 0.5) * float(texels)) / atlasSize;
}

/// Distance-weighted share of a box: 0 outside, rising to 1 over the blend distance inside it.
float boxWeight(float3 position, float3 boxMin, float3 boxMax, float blend) {
    float3 inside = min(position - boxMin, boxMax - position);
    return saturate(min(inside.x, min(inside.y, inside.z)) / max(blend, 1e-3));
}

/// Interpolates the eight probes around a point, rejecting those a wall hides; a = share of the light they supplied.
float4 volumeIrradiance(IrradianceVolume volume, float3 position, float3 N, float3 V) {
    float3 extent = float3(volume.counts.xyz - 1) * volume.spacing.xyz;
    float share = boxWeight(position, volume.origin.xyz, volume.origin.xyz + extent, volume.origin.w);
    if (share <= 0.0) return float4(0.0);

    float smallest = min(volume.spacing.x, min(volume.spacing.y, volume.spacing.z));
    float3 biased = position + (N * 0.2 + V * 0.8) * 0.25 * smallest;
    float3 grid = clamp((biased - volume.origin.xyz) / volume.spacing.xyz, float3(0.0), float3(volume.counts.xyz - 1));
    int3 first = min(int3(grid), volume.counts.xyz - 2);
    float3 alpha = saturate(grid - float3(first));

    float2 irradianceSize, distanceSize;
    float layers;
    probeIrradiance.GetDimensions(irradianceSize.x, irradianceSize.y, layers);
    probeDistance.GetDimensions(distanceSize.x, distanceSize.y, layers);

    float3 sum = float3(0.0);
    float total = 0.0, valid = 0.0;
    for (int i = 0; i < 8; i++) {
        int3 offset = int3(i & 1, (i >> 1) & 1, (i >> 2) & 1);
        int3 cell = first + offset;
        float3 probePosition = volume.origin.xyz + float3(cell) * volume.spacing.xyz;
        float3 trilinear = lerp(1.0 - alpha, alpha, float3(offset));
        float corner = trilinear.x * trilinear.y * trilinear.z;

        // Wrap shading: a probe behind the surface contributes little, without a hard cut.
        float wrap = dot(normalize(probePosition - position), N) * 0.5 + 0.5;
        float weight = wrap * wrap + 0.2;

        // Chebyshev's inequality on the stored distances estimates whether the probe sees the point.
        float3 fromProbe = biased - probePosition;
        float distance = length(fromProbe);
        int3 stored = cell + volume.baseCell.xyz;
        float2 distanceUv = probeUv(stored, volume, fromProbe / max(distance, 1e-4), distanceTexels, distanceSize);
        float2 moments = probeDistance.SampleLevel(linearClamp, float3(distanceUv, volume.counts.w), 0.0);
        if (distance > moments.x) {
            float variance = abs(moments.y - moments.x * moments.x), delta = distance - moments.x;
            float visible = variance / (variance + delta * delta);
            weight *= max(visible * visible * visible, 0.05);
        }

        // Tiny weights are crushed so that light from a hidden probe does not leak through in the dark.
        weight = max(weight, 1e-6);
        if (weight < 0.2) weight *= weight * weight / (0.2 * 0.2);
        weight *= corner + 1e-4;

        float2 uv = probeUv(stored, volume, N, irradianceTexels, irradianceSize);
        float4 probe = probeIrradiance.SampleLevel(linearClamp, float3(uv, volume.counts.w), 0.0);
        sum += probe.rgb * weight * probe.a;
        total += weight * probe.a;
        valid += corner * probe.a;
    }

    // A capture takes a probe it has no light for yet as dark: falling back to the sky there would feed it into rooms
    // the sky does not reach, and the probes would keep it for many refreshes.
    float claim = lighting.features.w > 0.5 ? share : share * saturate(valid);
    if (total <= 0.0) return float4(0.0, 0.0, 0.0, lighting.features.w > 0.5 ? share : 0.0);
    float3 root = sum / total;
    return float4(root * root * volume.spacing.w, claim);
}

/// Mean radiance arriving over the hemisphere of N: volumes by priority, then the environment.
float3 indirectIrradiance(float3 position, float3 N, float3 V) {
    float3 result = float3(0.0);
    float remaining = 1.0;
    int count = int(lighting.environment.z);
    for (int i = 0; i < count && remaining > 0.01; i++) {
        float4 light = volumeIrradiance(lighting.volumes[i], position, N, V);
        result += light.rgb * light.a * remaining;
        remaining *= 1.0 - light.a;
    }
    return result + environmentIrradiance(N) * remaining;
}

/// How much of the environment a direction sees: the volumes' irradiance over the environment's own.
float environmentShare(float3 irradiance, float3 direction) {
    static const float3 luminance = float3(0.2126, 0.7152, 0.0722);
    float open = dot(environmentIrradiance(direction), luminance);
    return open > 1e-5 ? saturate(dot(irradiance, luminance) / open) : 1.0;
}

/// Keeps the environment out of the reflections of rooms that have no reflection probe. A wide lobe reuses the
/// irradiance at the normal; a narrow one looks the volumes up again along the reflection.
float environmentVisibility(Surface s, float3 irradiance, float3 R, float3 V) {
    if (lighting.environment.z < 0.5) return 1.0;
    float wide = saturate((s.roughness - 0.3) / 0.2);
    float share = wide > 0.0 ? environmentShare(irradiance, s.normal) : 0.0;
    return wide < 1.0 ? lerp(environmentShare(indirectIrradiance(s.position, R, V), R), share, wide) : share;
}

/// Prefiltered radiance along R: reflection probes by priority with box projection, then the environment.
float3 indirectRadiance(Surface s, float3 irradiance, float3 R, float3 V) {
    float3 position = s.position;
    float mip = s.roughness * specularMips;
    float3 result = float3(0.0);
    float remaining = 1.0;
    int count = int(lighting.environment.y);
    for (int i = 0; i < count && remaining > 0.01; i++) {
        ReflectionProbe probe = lighting.probes[i];
        float weight = boxWeight(position, probe.boxMin.xyz, probe.boxMax.xyz, probe.boxMin.w);
        if (weight <= 0.0) continue;
        // Box projection: the reflected ray meets the room's walls, not a sphere at infinity.
        float3 safe = float3(abs(R.x) < 1e-5 ? 1e-5 : R.x, abs(R.y) < 1e-5 ? 1e-5 : R.y, abs(R.z) < 1e-5 ? 1e-5 : R.z);
        float3 planes = max((probe.boxMax.xyz - position) / safe, (probe.boxMin.xyz - position) / safe);
        float3 hit = position + R * min(planes.x, min(planes.y, planes.z));
        float3 radiance = environmentMaps.SampleLevel(linearClamp,
            float4(hit - probe.position.xyz, probe.boxMax.w), mip).rgb * probe.position.w;
        result += radiance * weight * remaining;
        remaining *= 1.0 - weight;
    }
    if (remaining <= 0.01) return result;
    float3 environment = environmentMaps.SampleLevel(linearClamp, float4(R, 0.0), mip).rgb * lighting.environment.x;
    return result + environment * environmentVisibility(s, irradiance, R, V) * remaining;
}

// --- Surface ---

/// The colour a lit surface sends to the camera, in linear HDR.
float3 shadeSurface(Surface s) {
    // A probe capture looks from its own position, which only the view matrix of its global UBO holds.
    float3 eye = lighting.features.w > 0.5
        ? -mul(transpose(float3x3(ubo.view[0].xyz, ubo.view[1].xyz, ubo.view[2].xyz)),
            float3(ubo.view[0].w, ubo.view[1].w, ubo.view[2].w))
        : lighting.cameraPosition.xyz;
    float3 V = lighting.cameraPosition.w > 0.5 || lighting.features.w > 0.5
        ? normalize(eye - s.position)
        : normalize(-ubo.front.xyz);

    // F0 = 0.04 for dielectrics, base colour for metals.
    float3 F0 = lerp(float3(0.04), s.albedo, s.metallic);
    float3 direct = float3(0.0);

    for (int i = 0; i < uboLights; i++) {
        PointLight light = ubo.pointLights[i];
        if ((asuint(light.position.w) & s.layerMask) == 0u) continue;
        float3 toLight = light.position.xyz - s.position;
        float distSq = max(dot(toLight, toLight), 1e-4);
        float attenuation = 1.0 / distSq;
        if (attenuation * light.color.w < 0.01) continue;
        float distance = sqrt(distSq);
        float3 L = toLight / distance;
        if (dot(s.normal, L) <= 0.0) continue;
        float visibility = pointVisibility(i, s, L, distance);
        direct += shadeLight(s, V, L, F0, light.color.rgb * light.color.w * attenuation * visibility);
    }

    // Directional light does not attenuate: the sun reaches every surface at the same strength.
    for (int i = 0; i < uboDirectionalLights; i++) {
        DirectionalLight light = ubo.directionalLights[i];
        if ((asuint(light.direction.w) & s.layerMask) == 0u || light.color.w < 1e-4) continue;
        float3 L = normalize(-light.direction.xyz);
        if (dot(s.normal, L) <= 0.0) continue;
        float visibility = i == int(lighting.directionalShadow.x) ? directionalVisibility(s, L) : 1.0;
        direct += shadeLight(s, V, L, F0, light.color.rgb * light.color.w * visibility);
    }

    float NdotV = saturate(dot(s.normal, V));
    float2 screenUv = s.pixel * lighting.viewport.zw;
    float ao = s.occlusion;
    if (s.screenSpace && lighting.features.x > 0.5) ao *= ambientOcclusion.SampleLevel(linearClamp, screenUv, 0.0);

    float3 irradiance = indirectIrradiance(s.position, s.normal, V);
    float3 R = reflect(-V, s.normal);
    float3 radiance = indirectRadiance(s, irradiance, R, V);
    float4 screen = float4(0.0);
    if (s.screenSpace && lighting.features.y > 0.5) screen = screenReflections.SampleLevel(linearClamp, screenUv, 0.0);

    // Occlusion of the specular lobe (Lagarde); a screen-space hit already is what the ray meets.
    float specularAo = saturate(pow(NdotV + ao, exp2(-16.0 * s.roughness * s.roughness - 1.0)) - 1.0 + ao);
    radiance = lerp(radiance * specularAo, screen.rgb, screen.a);

    // Light bounces inside a crevice, so bright surfaces are occluded less than dark ones (Jimenez et al.).
    float3 a = 2.0404 * s.albedo - 0.3324;
    float3 b = -4.7951 * s.albedo + 0.6417;
    float3 c = 2.7552 * s.albedo + 0.6903;
    float3 multiBounce = max(float3(ao), ((ao * a + b) * ao + c) * ao);

    float3 specularShare = environmentBrdf(F0, s.roughness, NdotV);
    float3 indirect = irradiance * s.albedo * (1.0 - s.metallic) * (1.0 - specularShare) * multiBounce
        + radiance * specularShare;

    int debugView = int(lighting.features.z);
    if (debugView == 1) {
        static const float3 tints[4] = { float3(1, 0.3, 0.3), float3(0.3, 1, 0.3), float3(0.3, 0.3, 1), float3(1, 1, 0.3) };
        for (int i = 0; i < viewCascades; i++) {
            if (cascadeMargin(i, s.position) > 0.02) return (direct + indirect) * tints[i];
        }
    }
    if (debugView == 2) return float3(ao);
    if (debugView == 3) return screen.rgb * screen.a;
    if (debugView == 4) return irradiance;
    if (debugView == 5) return s.normal * 0.5 + 0.5;
    return direct + indirect + s.emissive;
}
