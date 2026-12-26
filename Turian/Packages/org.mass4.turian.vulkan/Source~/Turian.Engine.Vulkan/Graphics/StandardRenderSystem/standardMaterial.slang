// The material, instance and vertex interface the standard shader shares with its prepass and shadow variants.
// The matrices are annotated column_major: Slangc.NET 2026.19 then emits the RowMajor SPIR-V decoration the
// renderer was verified against. Its default is ColMajor, and the keyword meaning differs between Slang releases,
// so the layout is pinned here rather than left to the compiler default.

struct PbrMaterial {
    float4 baseColorFactor;
    float4 emissiveFactor; // xyz emissive, w padding
    float metallicFactor;
    float roughnessFactor;
    float occlusionStrength;
    float flipGreenChannel;
    float4 alpha;          // x = mask cutoff, 0 = never discard; y = 1 when the material is blended
};

struct InstanceData {
    column_major float4x4 model;
    column_major float4x4 normal; // normal[3][3] carries the render layer's mask bits
    float4 color;
    float4 custom;
};

[[vk::binding(0, 1)]] ConstantBuffer<PbrMaterial> mat;
[[vk::binding(1, 1)]] Sampler2D<float4> baseColorTex;
[[vk::binding(2, 1)]] Sampler2D<float4> metallicRoughnessTex; // glTF: G=roughness, B=metallic
[[vk::binding(3, 1)]] Sampler2D<float4> normalTex;
[[vk::binding(4, 1)]] Sampler2D<float4> occlusionTex;         // R channel
[[vk::binding(5, 1)]] Sampler2D<float4> emissiveTex;
[[vk::binding(0, 2)]] StructuredBuffer<InstanceData> instances;

struct VertexInput {
    [[vk::location(0)]] float3 position;
    [[vk::location(1)]] float3 color;
    [[vk::location(2)]] float3 normal;
    [[vk::location(3)]] float2 uv;
    [[vk::location(4)]] float4 tangent;
};

struct VertexOutput {
    [[vk::location(0)]] float3 fragColor;
    [[vk::location(1)]] float3 fragPosWorld;
    [[vk::location(2)]] float3 fragNormalWorld;
    [[vk::location(3)]] float2 fragUv;
    [[vk::location(4)]] float3 fragTangentWorld;
    [[vk::location(5)]] float3 fragBitangentWorld;
    [[vk::location(6)]] nointerpolation float4 fragInstanceColor;
    [[vk::location(7)]] nointerpolation float4 fragCustomData;
    [[vk::location(8)]] nointerpolation uint fragLayerMask;
    float4 position : SV_Position;
};

struct FragmentInput {
    [[vk::location(0)]] float3 fragColor;
    [[vk::location(1)]] float3 fragPosWorld;
    [[vk::location(2)]] float3 fragNormalWorld;
    [[vk::location(3)]] float2 fragUv;
    [[vk::location(4)]] float3 fragTangentWorld;
    [[vk::location(5)]] float3 fragBitangentWorld;
    [[vk::location(6)]] nointerpolation float4 fragInstanceColor;
    [[vk::location(7)]] nointerpolation float4 fragCustomData;
    [[vk::location(8)]] nointerpolation uint fragLayerMask;
    float4 pixel : SV_Position;
};

// Direction transform by the upper 3x3 of a 4x4, equal to GLSL mat3(m) * v.
float3 transformDirection(float4x4 m, float3 v) {
    return mul(m, float4(v, 0.0)).xyz;
}

float3 sampleNormal(float3 N, float3 T, float3 B, float2 uv) {
    // The flat default normal map samples to (0,0), so this branchless path falls back to the geometric normal.
    float2 xy = normalTex.Sample(uv).xy * 2.0 - 1.0;

    // DirectX-convention maps store the green channel inverted; the flip happens here.
    if (mat.flipGreenChannel > 0.5) xy.y = -xy.y;

    // Z is reconstructed: BC5 stores only two channels.
    float z = sqrt(clamp(1.0 - dot(xy, xy), 0.0, 1.0));
    float3 n = float3(xy, z);

    if (length(T) < 1e-4) return normalize(N);
    return normalize(T * n.x + B * n.y + N * n.z);
}
