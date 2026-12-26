// The geometry prepass: the shading normal, octahedral encoded in rg, and the roughness in b, for the screen-space
// passes. The attachment is A2B10G10R10 unorm.

#include "../Lighting/lighting.slang"
#include "standardMaterial.slang"

[shader("fragment")]
float4 psMain(FragmentInput input) : SV_Target0 {
    float alpha = baseColorTex.Sample(input.fragUv).a * mat.baseColorFactor.a * input.fragInstanceColor.a;
    if (mat.alpha.x > 0.0 && alpha < mat.alpha.x) discard;

    float3 normal = sampleNormal(input.fragNormalWorld, input.fragTangentWorld, input.fragBitangentWorld, input.fragUv);
    float roughness = clamp(metallicRoughnessTex.Sample(input.fragUv).g * mat.roughnessFactor, 0.04, 1.0);
    return float4(octEncode(normal) * 0.5 + 0.5, roughness, 0.0);
}
