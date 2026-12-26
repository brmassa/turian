// Takes sample 0 of the multisampled prepass normals: an average of octahedral normals is wrong at silhouettes, and
// colour resolves of this format can only average. Depth resolves with sample 0 in the prepass itself.
//
// Set 0: 1 sampled image  multisampled normal / roughness
//        2 storage image  rgba16f, the single-sample copy
// No push constants. Dispatch: ceil(outputSize / 8).

[[vk::binding(1, 0)]] Texture2DMS<float4> samples;
[[vk::binding(2, 0)]] [[vk::image_format("rgba16f")]] RWTexture2D<float4> output;

[shader("compute")]
[numthreads(8, 8, 1)]
void computeMain(uint3 id : SV_DispatchThreadID) {
    int2 size;
    output.GetDimensions(size.x, size.y);
    if (any(int2(id.xy) >= size)) return;
    output[id.xy] = samples.Load(int2(id.xy), 0);
}
