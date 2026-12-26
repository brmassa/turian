namespace Turian.Tests;

/// <summary>Verifies the joint and weight attributes of skinned glTF primitives.</summary>
public class GltfModelReaderSkinTests
{
    /// <summary>Every joint and weight encoding reads the same influences, normalized to sum to one.</summary>
    [Theory]
    [InlineData(5121, 5126)]
    [InlineData(5123, 5121)]
    [InlineData(5121, 5123)]
    public void ReadsJointsAndWeights(int jointType, int weightType)
    {
        var builder = Read(jointType, weightType, [0.5f, 0.5f, 0, 0, 0.2f, 0.2f, 0, 0, 0, 0, 0, 0]);

        Assert.Equal(6, builder.SkinVertices.Length);
        var first = builder.SkinVertices[0];
        Assert.Equal(SkinVertex.Pack(1, 2, 3, 4), first.Joints);
        Assert.Equal(0.5f, first.Weights.X, 0.01f);
        Assert.Equal(1f, builder.SkinVertices[1].Weights.X + builder.SkinVertices[1].Weights.Y, 1e-5f);
        Assert.Equal(new SkinVertex(0, Vector4.UnitX), builder.SkinVertices[2]);
        // The second primitive has no joints: its vertices are rigid.
        Assert.All(builder.SkinVertices[3..], static vertex => Assert.Equal(default, vertex));
    }

    /// <summary>A model without skinned primitives has no skin data.</summary>
    [Fact]
    public void UnskinnedModelHasNoSkinVertices() =>
        Assert.Empty(Read(5121, 5126, new float[12], skinned: false).SkinVertices);

    /// <summary>Integer weights that are not normalized are rejected.</summary>
    [Fact]
    public void RejectsUnnormalizedIntegerWeights() =>
        Assert.Throws<InvalidDataException>(static () => Read(5121, 5121, new float[12], normalized: false));

    /// <summary>Joint indices that are not small unsigned integers are rejected.</summary>
    [Fact]
    public void RejectsFloatJoints() =>
        Assert.Throws<InvalidDataException>(static () => Read(5126, 5126, new float[12]));

    /// <summary>A target that cannot be read drops the mesh's targets, not the model.</summary>
    [Fact]
    public void UnreadableTargetsAreDropped()
    {
        var data = Convert.ToBase64String(new byte[36]);
        var model = GltfModelReader.Read(Encoding.UTF8.GetBytes($$$"""
            {"asset":{"version":"2.0"},
             "buffers":[{"byteLength":36,"uri":"data:application/octet-stream;base64,{{{data}}}"}],
             "bufferViews":[{"buffer":0,"byteLength":36}],
             "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"},
                {"bufferView":0,"componentType":5126,"count":2,"type":"VEC3"}],
             "meshes":[{"primitives":[{"attributes":{"POSITION":0},"targets":[{"POSITION":1}]}]}]}
            """));

        Assert.Equal(3, model.Vertices.Length);
        Assert.Empty(model.MorphDeltas);
    }

    static ModelBuilder Read(int jointType, int weightType, float[] weights, bool skinned = true,
        bool normalized = true)
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        foreach (var value in new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 })
        {
            writer.Write(value);
        }

        var jointStart = (int)data.Length;
        for (var i = 0; i < 12; i++)
        {
            Write(writer, jointType, i % 4 + 1);
        }

        var weightStart = (int)data.Length;
        foreach (var weight in weights)
        {
            Write(writer, weightType, weightType == 5126 ? weight : weight * (weightType == 5121 ? 255 : 65535));
        }

        var attributes = skinned
            ? """{"POSITION":0,"JOINTS_0":1,"WEIGHTS_0":2}"""
            : """{"POSITION":0}""";
        var json = $$$"""
            {"asset":{"version":"2.0"},
             "buffers":[{"byteLength":{{{data.Length}}},
                "uri":"data:application/octet-stream;base64,{{{Convert.ToBase64String(data.ToArray())}}}"}],
             "bufferViews":[{"buffer":0,"byteLength":36},
                {"buffer":0,"byteOffset":{{{jointStart}}},"byteLength":{{{weightStart - jointStart}}}},
                {"buffer":0,"byteOffset":{{{weightStart}}},"byteLength":{{{data.Length - weightStart}}}}],
             "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"},
                {"bufferView":1,"componentType":{{{jointType}}},"count":3,"type":"VEC4"},
                {"bufferView":2,"componentType":{{{weightType}}},"count":3,"type":"VEC4",
                 "normalized":{{{(weightType != 5126 && normalized ? "true" : "false")}}}}],
             "meshes":[{"primitives":[{"attributes":{{{attributes}}}},{"attributes":{"POSITION":0}}]}]}
            """;
        return GltfModelReader.Read(Encoding.UTF8.GetBytes(json));
    }

    static void Write(BinaryWriter writer, int type, float value)
    {
        switch (type)
        {
            case 5121: writer.Write((byte)MathF.Round(value)); break;
            case 5123: writer.Write((ushort)MathF.Round(value)); break;
            default: writer.Write(value); break;
        }
    }
}
