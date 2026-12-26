// Object motion: draws what moved or changed its pose since the previous frame over a map that says "only the camera
// moved" everywhere else. Only the surface the prepass kept writes, so it needs no material and no depth attachment.
//
// Set 0: 0 sampled image  depth of the prepass, one sample
// Set 1: 0 storage buffer the instances of this frame, as the scene draws them
// Set 2: 0 storage buffer the same instances a frame ago
// Vertex buffers: 0 the positions of this frame, 1 the positions a frame ago
// Push constants (128 bytes): the camera's matrix with this frame's jitter; the matrix a frame ago, moved by the same
// jitter, so that it drops out of the difference.
// Output: rg16f, what to add to a pixel's uv to find its surface in the previous frame.
// shortcut: a surface program's own vertex stage is not evaluated; where it moves the surface away from its mesh, the
// camera's motion stays. Evaluate it for both frames when such surfaces look soft.

struct Instance {
    column_major float4x4 model;
    float4 unused[6];
};

[[vk::binding(0, 0)]] Texture2D<float> depthMap;
[[vk::binding(0, 1)]] StructuredBuffer<Instance> instances;
[[vk::binding(0, 2)]] StructuredBuffer<Instance> previousInstances;

struct Push {
    column_major float4x4 viewProjection;
    column_major float4x4 previousViewProjection;
};
[[vk::push_constant]] Push push;

struct VertexOutput {
    [[vk::location(0)]] float4 now;
    [[vk::location(1)]] float4 before;
    float4 position : SV_Position;
};

struct FragmentInput {
    [[vk::location(0)]] float4 now;
    [[vk::location(1)]] float4 before;
    float4 position : SV_Position;
};

[shader("vertex")]
VertexOutput vsMain([[vk::location(0)]] float3 position, [[vk::location(1)]] float3 previousPosition,
    uint index : SV_VulkanInstanceID) {
    VertexOutput output;
    output.now = mul(push.viewProjection, mul(instances[index].model, float4(position, 1.0)));
    output.before = mul(push.previousViewProjection,
        mul(previousInstances[index].model, float4(previousPosition, 1.0)));
    output.position = output.now;
    return output;
}

[shader("fragment")]
float2 psMain(FragmentInput input) : SV_Target0 {
    float depth = input.position.z;
    if (abs(depth - depthMap[int2(input.position.xy)]) > 0.5 * fwidth(depth) + 2e-6) discard;
    // Behind the previous camera: off the screen, where there is no history.
    if (input.before.w <= 0.0) return float2(2.0);
    return (input.before.xy / input.before.w - input.now.xy / input.now.w) * 0.5;
}
