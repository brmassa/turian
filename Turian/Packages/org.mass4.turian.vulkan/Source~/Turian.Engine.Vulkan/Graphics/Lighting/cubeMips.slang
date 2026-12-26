// Box filters one mip of the unfiltered source cube into the next; run once per mip with a barrier in between.
// Set 0: binding 0 = mip i - 1 as rgba16f 2D array (storage, read); 1 = mip i (storage, write). No push constants.
// Dispatch(ceil(size of mip i / 8), ceil(size of mip i / 8), 6). Power-of-two sizes.

[[vk::binding(0, 0)]] [[vk::image_format("rgba16f")]] RWTexture2DArray<float4> source;
[[vk::binding(1, 0)]] [[vk::image_format("rgba16f")]] RWTexture2DArray<float4> target;

[shader("compute")]
[numthreads(8, 8, 1)]
void main(uint3 id : SV_DispatchThreadID) {
    uint width, height, layers;
    target.GetDimensions(width, height, layers);
    if (id.x >= width || id.y >= height) return;

    int3 first = int3(int2(id.xy) * 2, int(id.z));
    target[id] = 0.25 * (source[first] + source[first + int3(1, 0, 0)]
        + source[first + int3(0, 1, 0)] + source[first + int3(1, 1, 0)]);
}
