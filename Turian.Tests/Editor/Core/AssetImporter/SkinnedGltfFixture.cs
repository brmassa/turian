using System.Runtime.InteropServices;

namespace Turian.Tests;

/// <summary>Writes a tiny rigged glb: a root joint, a child joint, one skinned triangle and one clip.</summary>
/// <remarks>
/// With morphs the triangle has two targets: <c>smile</c> (sparse) lifts vertex 0 along Z, <c>frown</c> (normalized
/// shorts, with normals and tangents) moves vertex 2 along X; the clip also animates their weights.
/// </remarks>
static class SkinnedGltfFixture
{
    /// <summary>
    /// Writes the glb. Without <paramref name="withMesh"/> it holds only the joints and the clip, as an
    /// animation-only file does.
    /// </summary>
    internal static void Save(string path, bool withMesh = true, bool morphs = false, bool skinned = true,
        int clips = 1, bool twin = false)
    {
        var binary = new MemoryStream();
        List<object> views = [];
        List<object> accessors = [];

        int Add<T>(T[] data, int componentType, string type, int count) where T : unmanaged
        {
            var bytes = MemoryMarshal.AsBytes(data.AsSpan());
            views.Add(new { buffer = 0, byteOffset = (int)binary.Length, byteLength = bytes.Length });
            binary.Write(bytes);
            binary.Write(new byte[(4 - (bytes.Length % 4)) % 4]);
            accessors.Add(new
            {
                bufferView = views.Count - 1,
                componentType,
                count,
                type,
                min = type == "VEC3" ? new float[] { 0, 0, 0 } : null,
                max = type == "VEC3" ? new float[] { 1, 2, 0 } : null,
            });
            return accessors.Count - 1;
        }

        var position = Add<float>([0, 1, 0, 1, 1, 0, 0, 2, 0], 5126, "VEC3", 3);
        var joints = Add<byte>([0, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0], 5121, "VEC4", 3);
        var weights = Add<float>([1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0], 5126, "VEC4", 3);
        var indices = Add<uint>([0, 1, 2], 5125, "SCALAR", 3);
        var inverseBinds = Add<float>(
            [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, -1, 0, 1],
            5126, "MAT4", 2);
        var times = Add([0.5f, 1f, 1.5f], 5126, "SCALAR", 3);
        // Linear: the middle key is exactly between the outer ones, so reduction drops it.
        var translation = Add<float>([0, 1, 0, 1, 1, 0, 2, 1, 0], 5126, "VEC3", 3);
        // Step orientation in normalized shorts.
        var rotation = Add<short>([0, 0, 0, 32767, 0, 0, 23170, 23170, 0, 0, 32767, 0], 5122, "VEC4", 3);
        // Cubic spline: in-tangent, value, out-tangent for each key.
        var scale = Add<float>(
            [0, 0, 0, 1, 1, 1, 0, 0, 0, 0, 0, 0, 2, 2, 2, 0, 0, 0, 0, 0, 0, 1, 1, 1, 0, 0, 0], 5126, "VEC3", 9);
        // Equal to the root's rest position, so the track is dropped.
        var still = Add<float>([0, 0, 0, 0, 0, 0, 0, 0, 0], 5126, "VEC3", 3);
        var smile = -1;
        var frown = -1;
        var frownNormal = -1;
        var frownTangent = -1;
        var weightKeys = -1;
        if (morphs)
        {
            Add<uint>([0], 5125, "SCALAR", 1);
            Add<float>([0, 0, 1], 5126, "VEC3", 1);
            accessors.RemoveRange(accessors.Count - 2, 2);
            accessors.Add(new
            {
                componentType = 5126,
                count = 3,
                type = "VEC3",
                sparse = new
                {
                    count = 1,
                    indices = new { bufferView = views.Count - 2, componentType = 5125 },
                    values = new { bufferView = views.Count - 1 },
                },
            });
            smile = accessors.Count - 1;
            frown = Add<short>([0, 0, 0, 0, 0, 0, 32767, 0, 0], 5122, "VEC3", 3);
            var shorts = JsonSerializer.SerializeToNode(accessors[frown])!;
            shorts["normalized"] = true;
            accessors[frown] = shorts;
            frownNormal = Add<float>([0, 0, 0, 0, 0, 0, 0, 1, 0], 5126, "VEC3", 3);
            frownTangent = Add<float>([0, 0, 0, 0, 0, 0, 0, 0, 1], 5126, "VEC3", 3);
            weightKeys = Add([0, 0, 1, 0.5f, 0, 1], 5126, "SCALAR", 6);
        }

        var root = JsonSerializer.SerializeToNode(accessors[rotation])!;
        root["normalized"] = true;
        accessors[rotation] = root;

        List<object> nodes =
        [
            new { name = "Root", children = new[] { 1 } },
            new { name = "Tip", translation = new[] { 0, 1, 0 } },
            !withMesh ? new { name = "Unused" }
                : skinned ? new { name = "Body", mesh = 0, skin = 0 }
                : new { name = "Body", mesh = 0 },
        ];
        if (twin)
        {
            nodes.Add(new { name = "Twin", mesh = 1, skin = 0 });
        }

        var document = new Dictionary<string, object>
        {
            ["asset"] = new { version = "2.0" },
            ["buffers"] = new[] { new { byteLength = (int)binary.Length } },
            ["bufferViews"] = views,
            ["accessors"] = accessors,
            ["scene"] = 0,
            ["scenes"] = new[] { new { nodes = !withMesh ? [0] : twin ? new[] { 0, 2, 3 } : [0, 2] } },
            ["nodes"] = nodes,
        };
        List<object> samplers =
        [
            new { input = times, output = translation },
            new { input = times, output = rotation, interpolation = "STEP" },
            new { input = times, output = scale, interpolation = "CUBICSPLINE" },
            new { input = times, output = still },
        ];
        var channels = new[] { (0, 1, "translation"), (1, 1, "rotation"), (2, 1, "scale"), (3, 0, "translation") }
            .ToList();
        if (morphs)
        {
            samplers.Add(new { input = times, output = weightKeys });
            channels.Add((4, 2, "weights"));
        }

        var animated = channels
            .Select(static c => new { sampler = c.Item1, target = new { node = c.Item2, path = c.Item3 } })
            .ToArray();
        document["animations"] = Enumerable.Range(0, clips)
            .Select(i => new { name = i == 0 ? "Wave" : $"Wave {i}", samplers, channels = animated })
            .ToArray();

        if (withMesh)
        {
            var attributes = new Dictionary<string, int> { ["POSITION"] = position };
            if (skinned)
            {
                attributes["JOINTS_0"] = joints;
                attributes["WEIGHTS_0"] = weights;
                document["skins"] = new[] { new { joints = new[] { 0, 1 }, inverseBindMatrices = inverseBinds } };
            }

            var primitive = new Dictionary<string, object> { ["attributes"] = attributes, ["indices"] = indices };
            var mesh = new Dictionary<string, object> { ["primitives"] = new[] { primitive } };
            if (morphs)
            {
                primitive["targets"] = new[]
                {
                    new Dictionary<string, int> { ["POSITION"] = smile },
                    new Dictionary<string, int>
                    {
                        ["POSITION"] = frown, ["NORMAL"] = frownNormal, ["TANGENT"] = frownTangent,
                    },
                };
                mesh["weights"] = new[] { 0.25f, 0f };
                mesh["extras"] = new { targetNames = new[] { "smile", "frown" } };
            }

            document["meshes"] = twin ? new[] { mesh, mesh } : [mesh];
        }

        var text = JsonSerializer.SerializeToUtf8Bytes(document);
        var padded = (text.Length + 3) & ~3;
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write(0x46546c67u);
        writer.Write(2u);
        writer.Write((uint)(28 + padded + binary.Length));
        writer.Write((uint)padded);
        writer.Write(0x4e4f534au);
        writer.Write(text);
        writer.Write(Enumerable.Repeat((byte)' ', padded - text.Length).ToArray());
        writer.Write((uint)binary.Length);
        writer.Write(0x004e4942u);
        writer.Write(binary.ToArray());
    }
}
