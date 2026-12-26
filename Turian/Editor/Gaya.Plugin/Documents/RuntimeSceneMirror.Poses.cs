using System.Buffers.Binary;
using Turian.Editor.Core.Play;

namespace Gaya.Plugin.Turian;

// Motion arrives apart from the scene sync, as often as the frames: one small request is in flight while mirrored.
sealed partial class RuntimeSceneMirror
{
    // The last transform the game is known to hold for each node; a mirror value that differs was edited here.
    readonly Dictionary<Guid, Transform> streamed = [];
    readonly Dictionary<Guid, float[]> weights = [];
    readonly Dictionary<Guid, SkinnedModelComponent> morphed = [];
    Dictionary<Guid, Node>? posed;
    Task<byte[]?>? poses;

    void TickPoses()
    {
        if (poses is { IsCompleted: true } answered)
        {
            poses = null;
            if (answered.IsCompletedSuccessfully && answered.Result is { } message)
            {
                ApplyPoses(message);
            }
        }

        if (poses is null && mirror is not null && session.IsReady)
        {
            poses = session.RequestPosesAsync();
        }
    }

    void ApplyPoses(ReadOnlySpan<byte> message)
    {
        if (!PoseStream.TrySplit(message, out var transforms, out var morphs))
        {
            return;
        }

        // An edit not sent yet wins over the game's motion.
        var unsent = sceneTree.RuntimeEdits != sentEdits;
        ApplyTransforms(transforms, unsent);
        ApplyWeights(morphs, unsent);
    }

    void ApplyTransforms(ReadOnlySpan<byte> transforms, bool unsent)
    {
        for (; !transforms.IsEmpty; transforms = transforms[PoseStream.RecordLength..])
        {
            if (PoseStream.TryRead(transforms[..PoseStream.RecordLength], out var id, out var pose)
                && Posed.TryGetValue(id, out var node) && !(unsent && EditedTransform(id, node)))
            {
                node.Transform = streamed[id] = pose;
            }
        }
    }

    bool EditedTransform(Guid id, Node node) => streamed.TryGetValue(id, out var last) && !node.Transform.Equals(last);

    bool EditedWeights(Guid id, SkinnedModelComponent component) =>
        weights.TryGetValue(id, out var last) && !Holds(component, last);

    void ApplyWeights(ReadOnlySpan<byte> morphs, bool unsent)
    {
        while (PoseStream.TryReadWeights(ref morphs, out var id, out var bytes))
        {
            if (Morphed(id) is { } component && !(unsent && EditedWeights(id, component)))
            {
                Weigh(component, Keep(id, bytes));
            }
        }
    }

    // Records what the game says a component's weights are.
    float[] Keep(Guid id, ReadOnlySpan<byte> bytes)
    {
        var count = bytes.Length / sizeof(float);
        if (!weights.TryGetValue(id, out var held) || held.Length != count)
        {
            weights[id] = held = new float[count];
        }

        for (var i = 0; i < count; i++)
        {
            var weight = BinaryPrimitives.ReadSingleLittleEndian(bytes[(i * sizeof(float))..]);
            held[i] = float.IsFinite(weight) ? weight : 0;
        }

        return held;
    }

    static bool Holds(SkinnedModelComponent component, float[] held) =>
        CollectionsMarshal.AsSpan(component.MorphWeights).SequenceEqual(held);

    static void Weigh(SkinnedModelComponent component, float[] held)
    {
        CollectionsMarshal.SetCount(component.MorphWeights, held.Length);
        held.CopyTo(CollectionsMarshal.AsSpan(component.MorphWeights));
    }

    // A scene sync may carry an older pose than the stream already showed.
    void ReapplyPoses()
    {
        foreach (var (id, pose) in streamed)
        {
            if (Posed.TryGetValue(id, out var node))
            {
                node.Transform = pose;
            }
        }

        foreach (var (id, held) in weights)
        {
            if (Morphed(id) is { } component)
            {
                Weigh(component, held);
            }
        }
    }

    // What an edit sends is now what the game holds.
    void Sending()
    {
        foreach (var id in streamed.Keys)
        {
            if (Posed.TryGetValue(id, out var node))
            {
                streamed[id] = node.Transform;
            }
        }

        foreach (var id in weights.Keys)
        {
            if (Morphed(id) is { } component)
            {
                weights[id] = [.. component.MorphWeights];
            }
        }
    }

    // The component map is built with the node map.
    SkinnedModelComponent? Morphed(Guid id) => Posed.Count > 0 ? morphed.GetValueOrDefault(id) : null;

    Dictionary<Guid, Node> Posed
    {
        get
        {
            if (posed is null)
            {
                posed = [];
                morphed.Clear();
                foreach (var target in SceneMirror.Objects(mirror!))
                {
                    if (target is Node node)
                    {
                        posed.TryAdd(node.Id, node);
                    }
                    else if (target is SkinnedModelComponent component)
                    {
                        morphed.TryAdd(component.Id, component);
                    }
                }
            }

            return posed;
        }
    }

    void DropPoses()
    {
        streamed.Clear();
        weights.Clear();
        morphed.Clear();
        (posed, poses) = (null, null);
    }
}
