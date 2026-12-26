// The alpha test of a masked material in a shadow map, which has no colour attachment.

#include "standardMaterial.slang"

[shader("fragment")]
void psMain(FragmentInput input) {
    float alpha = baseColorTex.Sample(input.fragUv).a * mat.baseColorFactor.a * input.fragInstanceColor.a;
    if (alpha < mat.alpha.x) discard;
}
