// The PBR forward shader. Lighting lives in lighting.slang; this file samples the material.

#include "../Lighting/lighting.slang"
#include "standardMaterial.slang"

[shader("vertex")]
VertexOutput vsMain(VertexInput input, uint instanceIndex : SV_VulkanInstanceID) {
    // gl_InstanceIndex equivalent: includes the draw's first instance. Plain SV_InstanceID does not (it is relative).
    InstanceData inst = instances[instanceIndex];

    VertexOutput output;
    float4 positionWorld = mul(inst.model, float4(input.position, 1.0));
    output.position = mul(ubo.projection, mul(ubo.view, positionWorld));

    output.fragNormalWorld = normalize(transformDirection(inst.normal, input.normal));

    // Geometry without tangents carries a zero tangent; normalizing it would produce NaN.
    float3 tangentWorld = transformDirection(inst.normal, input.tangent.xyz);
    float tangentLength = length(tangentWorld);
    output.fragTangentWorld = tangentLength > 1e-6 ? tangentWorld / tangentLength : float3(0.0);
    output.fragBitangentWorld = cross(output.fragNormalWorld, output.fragTangentWorld) * input.tangent.w;

    output.fragPosWorld = positionWorld.xyz;
    output.fragUv = input.uv;
    output.fragColor = input.color;
    output.fragInstanceColor = inst.color;
    output.fragCustomData = inst.custom;
    output.fragLayerMask = asuint(inst.normal[3][3]);
    return output;
}

[shader("fragment")]
float4 psMain(FragmentInput input) : SV_Target0 {
    float4 baseColorSample = baseColorTex.Sample(input.fragUv) * mat.baseColorFactor * input.fragInstanceColor;
    // Mask materials cut out below the cutoff before any lighting; other modes carry zero and never discard.
    if (mat.alpha.x > 0.0 && baseColorSample.a < mat.alpha.x) discard;

    float3 mrSample = metallicRoughnessTex.Sample(input.fragUv).rgb;
    bool blended = mat.alpha.y > 0.5;

    Surface surface;
    surface.position = input.fragPosWorld;
    surface.geometricNormal = normalize(input.fragNormalWorld);
    surface.normal = sampleNormal(input.fragNormalWorld, input.fragTangentWorld, input.fragBitangentWorld, input.fragUv);
    surface.albedo = baseColorSample.rgb * input.fragColor;
    surface.metallic = mrSample.b * mat.metallicFactor;
    surface.roughness = clamp(mrSample.g * mat.roughnessFactor, 0.04, 1.0);
    surface.occlusion = lerp(1.0, occlusionTex.Sample(input.fragUv).r, mat.occlusionStrength);
    surface.emissive = emissiveTex.Sample(input.fragUv).rgb * mat.emissiveFactor.rgb;
    surface.layerMask = input.fragLayerMask;
    surface.pixel = input.pixel.xy;
    surface.screenSpace = !blended;
    surface.steps = 0.0;

    // Alpha is the target's coverage: only blended materials leave part of the background visible.
    return float4(shadeSurface(surface), blended ? baseColorSample.a : 1.0);
}
