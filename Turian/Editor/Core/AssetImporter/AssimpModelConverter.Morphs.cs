namespace Turian.Editor.Core;

// Assimp's glTF exporter writes garbage deltas for the morph shapes of some files, so it is given none and the targets
// are written here.
public static partial class AssimpModelConverter
{
    // Assimp lists a mesh's shapes in a different order from one load to the next, so targets are ordered by name.
    internal static unsafe int[] ShapeOrder(AssimpMesh* mesh)
    {
        var names = new string[mesh->MNumAnimMeshes];
        for (var i = 0; i < names.Length; i++)
        {
            names[i] = mesh->MAnimMeshes[i]->MName.AsString;
        }

        return [.. Enumerable.Range(0, names.Length).OrderBy(i => names[i], StringComparer.Ordinal)];
    }

    static unsafe bool HasMorphTargets(AssimpScene* scene)
    {
        for (uint i = 0; i < scene->MNumMeshes; i++)
        {
            if (scene->MMeshes[i]->MNumAnimMeshes > 0)
            {
                return true;
            }
        }

        return false;
    }

    // Morphs are extra: whatever goes wrong here, the model still imports without them.
    static unsafe void WriteMorphTargets(string path, AssimpScene* scene)
    {
        var data = File.ReadAllBytes(path);
        var jsonLength = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12)));
        var root = JsonNode.Parse(data.AsSpan(20, jsonLength))!.AsObject();
        using var binary = new MemoryStream();
        binary.Write(data.AsSpan(28 + jsonLength));
        var model = GltfModelReader.Load(path);
        using var document = JsonDocument.Parse(data.AsMemory(20, jsonLength));
        var written = AddTargets(scene, root, binary, model.Vertices, document.RootElement);
        WarnUnmatched(scene, written);
        root["buffers"]![0]!["byteLength"] = binary.Length;
        WriteGlb(path, root, binary);
    }

    // Gives every mesh with shapes its targets, and returns the scene meshes whose shapes were written.
    static unsafe HashSet<int> AddTargets(AssimpScene* scene, JsonObject root, MemoryStream binary, Vertex[] vertices,
        JsonElement document)
    {
        var accessors = document.GetProperty("accessors");
        var meshes = root["meshes"]!.AsArray();
        var vertex = 0;
        HashSet<int> visited = [];
        HashSet<int> written = [];
        foreach (var index in GltfModelReader.GetMeshOrder(document))
        {
            var primitives = meshes[index]!["primitives"]!.AsArray();
            var found = MatchPrimitives(scene, primitives, accessors, vertices, ref vertex);
            var targets = found.Max(f => f.Mesh < 0 ? 0 : (int)scene->MMeshes[f.Mesh]->MNumAnimMeshes);
            if (targets == 0 || !visited.Add(index))
            {
                continue;
            }

            for (var p = 0; p < found.Length; p++)
            {
                var (match, start, count) = found[p];
                var mesh = match < 0 ? null : scene->MMeshes[match];
                primitives[p]!["targets"] = Targets(root, binary, mesh, targets, vertices.AsSpan(start, count));
                _ = written.Add(match);
            }
        }

        return written;
    }

    // Each primitive's scene mesh and its range of the model's vertices, which follow one another.
    static unsafe (int Mesh, int Start, int Count)[] MatchPrimitives(AssimpScene* scene, JsonArray primitives,
        JsonElement accessors, Vertex[] vertices, ref int vertex)
    {
        var found = new (int Mesh, int Start, int Count)[primitives.Count];
        for (var p = 0; p < found.Length; p++)
        {
            var count = AccessorCount(accessors, primitives[p]!["attributes"]!["POSITION"]!);
            var indices = primitives[p]!["indices"] is { } list ? AccessorCount(accessors, list) : count;
            found[p] = (FindMesh(scene, vertices.AsSpan(vertex, count), indices), vertex, count);
            vertex += count;
        }

        return found;
    }

    static int AccessorCount(JsonElement accessors, JsonNode accessor) =>
        accessors[accessor.GetValue<int>()].GetProperty("count").GetInt32();

    static unsafe void WarnUnmatched(AssimpScene* scene, HashSet<int> written)
    {
        for (var m = 0; m < scene->MNumMeshes; m++)
        {
            if (scene->MMeshes[m]->MNumAnimMeshes > 0 && !written.Contains(m))
            {
                Log.Logger.LogWarning("Morph targets of mesh {Mesh} could not be matched and are not imported",
                    scene->MMeshes[m]->MName.AsString);
            }
        }
    }

    // The exporter joins the vertices again, which can reorder them, so a primitive is the mesh that has all of its
    // positions; face and vertex counts break ties.
    static unsafe int FindMesh(AssimpScene* scene, ReadOnlySpan<Vertex> vertices, int indices)
    {
        var best = -1;
        var bestDifference = (Faces: long.MaxValue, Vertices: long.MaxValue);
        for (var m = 0; m < scene->MNumMeshes; m++)
        {
            var mesh = scene->MMeshes[m];
            var difference = (Math.Abs((mesh->MNumFaces * 3L) - indices),
                Math.Abs(mesh->MNumVertices - vertices.Length));
            if (difference.CompareTo(bestDifference) >= 0)
            {
                continue;
            }

            var positions = new HashSet<Vector3>(new ReadOnlySpan<Vector3>(mesh->MVertices, (int)mesh->MNumVertices)
                .ToArray());
            var all = true;
            for (var i = 0; all && i < vertices.Length; i++)
            {
                all = positions.Contains(vertices[i].Position);
            }

            if (all)
            {
                (best, bestDifference) = (m, difference);
            }
        }

        return best;
    }

    // For each exported vertex, the mesh's own: same position, then the closest normal and UV (exported with V down).
    static unsafe int[] Sources(AssimpMesh* mesh, ReadOnlySpan<Vertex> vertices)
    {
        Dictionary<Vector3, List<int>> at = [];
        for (var i = 0; i < mesh->MNumVertices; i++)
        {
            if (!at.TryGetValue(mesh->MVertices[i], out var list))
            {
                at[mesh->MVertices[i]] = list = [];
            }

            list.Add(i);
        }

        var result = new int[vertices.Length];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = Closest(mesh, at[vertices[i].Position], vertices[i], i);
        }

        return result;
    }

    // A tie goes to the candidate at the exported vertex's own index.
    static unsafe int Closest(AssimpMesh* mesh, List<int> candidates, Vertex vertex, int own)
    {
        var best = float.MaxValue;
        var closest = 0;
        foreach (var candidate in candidates)
        {
            var distance = Difference(mesh, candidate, vertex);
            if (distance < best || (distance <= best && candidate == own))
            {
                (best, closest) = (distance, candidate);
            }
        }

        return closest;
    }

    static unsafe float Difference(AssimpMesh* mesh, int candidate, Vertex vertex)
    {
        var distance = mesh->MNormals is null
            ? 0
            : Vector3.DistanceSquared(mesh->MNormals[candidate], vertex.Normal);
        if (mesh->MTextureCoords[0] is not null)
        {
            var uv = mesh->MTextureCoords[0][candidate];
            distance += Vector2.DistanceSquared(new Vector2(uv.X, 1 - uv.Y), vertex.Uv);
        }

        return distance;
    }

    // Assimp stores a shape as whole vertices; glTF as differences from the mesh.
    static unsafe JsonArray Targets(JsonObject root, MemoryStream binary, AssimpMesh* mesh, int targets,
        ReadOnlySpan<Vertex> vertices)
    {
        var order = mesh is null ? [] : ShapeOrder(mesh);
        var sources = mesh is null ? [] : Sources(mesh, vertices);
        var list = new JsonArray();
        for (var t = 0; t < targets; t++)
        {
            var shape = t < order.Length ? mesh->MAnimMeshes[order[t]] : null;
            list.Add(Target(root, binary, mesh, shape, sources, vertices.Length));
        }

        return list;
    }

    // A shape that does not fit the mesh is written as no movement, so targets keep their numbers.
    static unsafe JsonObject Target(JsonObject root, MemoryStream binary, AssimpMesh* mesh,
        Silk.NET.Assimp.AnimMesh* shape, int[] sources, int count)
    {
        var positions = new Vector3[count];
        var normals = new Vector3[count];
        if (shape is not null && shape->MNumVertices == mesh->MNumVertices && shape->MVertices is not null)
        {
            var turned = NormalDeltas(mesh, shape);
            for (var i = 0; i < count; i++)
            {
                positions[i] = shape->MVertices[sources[i]] - mesh->MVertices[sources[i]];
                normals[i] = turned[sources[i]];
            }
        }

        var target = new JsonObject { ["POSITION"] = AppendVectors(root, binary, positions) };
        if (normals.AsSpan().ContainsAnyExcept(Vector3.Zero))
        {
            target["NORMAL"] = AppendVectors(root, binary, normals);
        }

        return target;
    }

    // The shape's own normals; where the file gives none (all equal the mesh's), they come from the moved triangles.
    static unsafe Vector3[] NormalDeltas(AssimpMesh* mesh, Silk.NET.Assimp.AnimMesh* shape)
    {
        var deltas = new Vector3[mesh->MNumVertices];
        if (mesh->MNormals is null)
        {
            return deltas;
        }

        if (!GivenNormals(mesh, shape, deltas))
        {
            SmoothedNormals(mesh, shape, deltas);
        }

        return deltas;
    }

    static unsafe bool GivenNormals(AssimpMesh* mesh, Silk.NET.Assimp.AnimMesh* shape, Vector3[] deltas)
    {
        var given = false;
        for (var i = 0; shape->MNormals is not null && i < deltas.Length; i++)
        {
            deltas[i] = shape->MNormals[i] - mesh->MNormals[i];
            given |= deltas[i].LengthSquared() > 1e-8f;
        }

        return given;
    }

    // Vertices split for UVs share position and normal and stay smooth; hard edges keep their own.
    static unsafe void SmoothedNormals(AssimpMesh* mesh, Silk.NET.Assimp.AnimMesh* shape, Vector3[] deltas)
    {
        Dictionary<(Vector3, Vector3), (Vector3 Still, Vector3 Moved)> smooth = [];
        for (var f = 0; f < mesh->MNumFaces; f++)
        {
            var face = mesh->MFaces[f];
            if (face.MNumIndices != 3)
            {
                continue;
            }

            var (a, b, c) = (face.MIndices[0], face.MIndices[1], face.MIndices[2]);
            var rest = Vector3.Cross(mesh->MVertices[b] - mesh->MVertices[a], mesh->MVertices[c] - mesh->MVertices[a]);
            var moved = Vector3.Cross(
                shape->MVertices[b] - shape->MVertices[a], shape->MVertices[c] - shape->MVertices[a]);
            foreach (var i in (ReadOnlySpan<uint>)[a, b, c])
            {
                var key = (mesh->MVertices[i], mesh->MNormals[i]);
                var sum = smooth.GetValueOrDefault(key);
                smooth[key] = (sum.Still + rest, sum.Moved + moved);
            }
        }

        for (var i = 0; i < deltas.Length; i++)
        {
            deltas[i] = NormalTurn(smooth, (mesh->MVertices[i], mesh->MNormals[i]));
        }
    }

    static Vector3 NormalTurn(Dictionary<(Vector3, Vector3), (Vector3 Still, Vector3 Moved)> smooth,
        (Vector3, Vector3) vertex) =>
        smooth.TryGetValue(vertex, out var sum)
        && sum.Still.LengthSquared() > 0 && sum.Moved.LengthSquared() > 0 && sum.Still != sum.Moved
            ? Vector3.Normalize(sum.Moved) - Vector3.Normalize(sum.Still)
            : Vector3.Zero;

    static int AppendVectors(JsonObject root, MemoryStream binary, Vector3[] values)
    {
        var views = root["bufferViews"]!.AsArray();
        var accessors = root["accessors"]!.AsArray();
        var min = values.Aggregate(new Vector3(float.MaxValue), Vector3.Min);
        var max = values.Aggregate(new Vector3(float.MinValue), Vector3.Max);
        views.Add(new JsonObject
        {
            ["buffer"] = 0,
            ["byteOffset"] = binary.Position,
            ["byteLength"] = values.Length * 12L,
        });
        accessors.Add(new JsonObject
        {
            ["bufferView"] = views.Count - 1,
            ["componentType"] = 5126,
            ["count"] = values.Length,
            ["type"] = "VEC3",
            ["min"] = new JsonArray(min.X, min.Y, min.Z),
            ["max"] = new JsonArray(max.X, max.Y, max.Z),
        });
        binary.Write(MemoryMarshal.AsBytes(values.AsSpan()));
        return accessors.Count - 1;
    }
}
