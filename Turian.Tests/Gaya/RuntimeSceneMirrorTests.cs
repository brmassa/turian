using System.Threading.Channels;
using Turian.Editor.Core.Play;

namespace Turian.Tests;

/// <summary>The play-mode mirror: the editor's own panels on a copy of the worker's scene.</summary>
public sealed class RuntimeSceneMirrorTests
{
    [TypeId("5b1f0d3a-8c57-4d8e-9a57-6f4d1c2b7e10")]
    sealed class Probe : Component
    {
        public int Count { get; set; } = 5;
        public float Speed { get; set; } = 1f;
    }

    sealed class Harness : IDisposable
    {
        internal readonly AssetManager Assets = new();
        internal readonly SceneTreeController Tree;
        internal readonly NodeInspectorController Inspector;
        internal readonly RuntimeSceneMirror Mirror;
        internal readonly StudioPlayProcessSession Session =
            new(null, NullLogger<StudioPlayProcessSession>.Instance);
        internal readonly Prefab Scene = new() { Id = Guid.NewGuid(), RelativePath = "Assets/scene.asset" };
        internal readonly Node Edited;
        internal readonly Node Worker;

        internal Harness()
        {
            Edited = new Node { Name = "Root" };
            Edited.AddComponent(new Probe());
            Edited.Children.Add(new Node { Name = "A" });
            Edited.Children.Add(new Node { Name = "B" });
            Tree = new SceneTreeController(Assets, new SettingsService(), null!, Substitute.For<IAssetLoader>(),
                Substitute.For<ISceneManager>(), new AssetDatabase());
            Assets.OpenAsset(Scene);
            Tree.OpenAsset(Scene);
            Tree.ReplaceSceneRoot(Scene.Id, Edited);
            Worker = Copy(Edited);
            Inspector = new NodeInspectorController(Assets);

            var process = (PlayProcessSupervisor)RuntimeHelpers.GetUninitializedObject(typeof(PlayProcessSupervisor));
            typeof(PlayProcessSupervisor).GetField("completion", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(process, new TaskCompletionSource<PlayProcessExit>().Task);
            typeof(PlayProcessSupervisor).GetField("running", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(process, true);
            Set("process", process);
            Set("playing", true);
            Set("sessionId", Guid.NewGuid());
            Set("<PlayingDocumentId>k__BackingField", "doc");
            Set("<IsReady>k__BackingField", true);
            var controls = typeof(StudioPlayProcessSession).GetField("controls",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            controls.SetValue(Session, typeof(Channel).GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Single(static method => method.Name == nameof(Channel.CreateUnbounded)
                    && method.GetParameters().Length == 0)
                .MakeGenericMethod(controls.FieldType.GenericTypeArguments[0]).Invoke(null, null));

            var documents = Substitute.For<IDocumentService>();
            documents.Active.Returns(new Gaya.Sdk.DocumentInfo("doc", "scene", "Scene"));
            Mirror = new RuntimeSceneMirror(Session, Tree, Inspector, Assets, documents);
        }

        internal Node Shown => Tree.CurrentSceneRoot!;

        internal static Node Copy(Node node) => Serializer.LoadData<Node>(Serializer.Serialize(node))!;

        /// <summary>One request and the worker's answer to it, holding the scene as it was when asked.</summary>
        internal void Sync(Action? beforeAnswer = null)
        {
            Send();
            var scene = Encoding.UTF8.GetBytes(Serializer.Serialize(Worker));
            beforeAnswer?.Invoke();
            Answer(scene);
        }

        internal JsonObject? Send()
        {
            typeof(RuntimeSceneMirror).GetField("requested", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(Mirror, 0L);
            typeof(RuntimeSceneMirror).GetField("wait", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(Mirror, TimeSpan.Zero);
            Mirror.Tick();
            var controls = typeof(StudioPlayProcessSession).GetField("controls",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            var reader = typeof(Channel<>).MakeGenericType(controls.FieldType.GenericTypeArguments[0])
                .GetProperty("Reader")!.GetValue(controls.GetValue(Session))!;
            var arguments = new object?[] { null };
            // An edited mirror is diffed off the UI thread before the request leaves; pose requests leave beside it.
            Assert.True(SpinWait.SpinUntil(
                () => (bool)reader.GetType().GetMethod("TryRead")!.Invoke(reader, arguments)!
                    && arguments[0]!.GetType().GetProperty("Kind")!.GetValue(arguments[0]) is "sync",
                TimeSpan.FromSeconds(10)));
            return (JsonObject?)arguments[0]!.GetType().GetProperty("Patch")!.GetValue(arguments[0]);
        }

        internal void Answer(byte[] scene, bool expectFailure = false)
        {
            var reply = (TaskCompletionSource<byte[]?>)typeof(StudioPlayProcessSession)
                .GetField("runtimeReply", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Session)!;
            reply.SetResult([.. "{}\n"u8, .. scene]);
            var request = (Task)typeof(RuntimeSceneMirror)
                .GetField("request", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Mirror)!;
            Assert.True(SpinWait.SpinUntil(() => request.IsCompleted, TimeSpan.FromSeconds(10)));
            Assert.Equal(expectFailure, request.IsFaulted);
            typeof(RuntimeSceneMirror).GetField("requested", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(Mirror, long.MaxValue);
            Mirror.Tick();
        }

        /// <summary>The worker's answer to the pose request the mirror has in flight.</summary>
        internal void Stream(PoseStream worker)
        {
            var reply = (TaskCompletionSource<byte[]?>)typeof(StudioPlayProcessSession)
                .GetField("poseReply", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Session)!;
            reply.SetResult(worker.Capture(Worker).ToArray());
            ((Task)typeof(RuntimeSceneMirror).GetField("poses", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(Mirror)!).Wait(TestContext.Current.CancellationToken);
            Mirror.Tick();
        }

        internal void Stop()
        {
            Set("playing", false);
            Mirror.Tick();
        }

        void Set(string name, object value) =>
            typeof(StudioPlayProcessSession).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(Session, value);

        public void Dispose() => Mirror.Dispose();
    }

    static IEnumerable<string> Shape(Node node) =>
        InspectorForms.BuildForNodes([node], static _ => { }, false).Sections.SelectMany(static section =>
            section.Fields.Select(field => $"{section.Title}/{field.Name}/{field.ValueType}/{field.IsReadOnly}"
                + $"/{field.GetValue() is IdObject}/{section.Removable}")
                .Prepend(section.Title));

    /// <summary>The running node has the same Inspector form as the edited one, and keeps the selection.</summary>
    [Fact]
    public void RunningNodeHasTheEditModeForm()
    {
        using var host = new Harness();
        host.Inspector.Select(host.Edited);

        host.Sync();

        Assert.NotSame(host.Edited, host.Shown);
        Assert.Same(host.Shown, host.Inspector.SelectedNode);
        Assert.Equal(Shape(host.Edited), Shape(host.Shown));
    }

    /// <summary>A sync keeps object identity and selection, and applies added, removed and moved objects.</summary>
    [Fact]
    public void SyncFollowsTheGameInPlace()
    {
        using var host = new Harness();
        host.Sync();
        var root = host.Shown;
        var (a, b) = (root.Children[0], root.Children[1]);
        var probe = root.GetComponent<Probe>()!;
        host.Inspector.Select(a);

        host.Worker.Children[0].Name = "Renamed";
        host.Worker.Children[1].Parent = host.Worker.Children[0];
        host.Worker.Children.Add(new Node { Name = "Spawned" });
        host.Worker.GetComponent<Probe>()!.Count = 9;
        host.Worker.Children[0].AddComponent(new Probe());
        host.Sync();

        Assert.Same(root, host.Shown);
        Assert.Same(a, root.Children[0]);
        Assert.Same(a, host.Inspector.SelectedNode);
        Assert.Equal("Renamed", a.Name);
        Assert.Same(b, a.Children.Single());
        Assert.Same(a, b.Parent);
        Assert.Equal("Spawned", root.Children[1].Name);
        Assert.Same(probe, root.GetComponent<Probe>());
        Assert.Equal(9, probe.Count);
        Assert.Single(a.Components);

        host.Worker.Children.RemoveAt(0);
        host.Sync();

        Assert.Equal("Spawned", root.Children.Single().Name);
        Assert.Null(host.Inspector.SelectedNode);
    }

    /// <summary>An edit reaches the worker as the changed member only; what the game changed meanwhile stays.</summary>
    [Fact]
    public void EditPatchLeavesTheGamesOwnChanges()
    {
        using var host = new Harness();
        host.Sync();
        host.Shown.GetComponent<Probe>()!.Count = 42;
        host.Shown.Children.Add(new Node { Name = "Created" });
        host.Shown.Children[1].Parent = host.Shown.Children[0];
        host.Shown.Children[0].AddComponent(new Probe { Count = 3 });
        host.Tree.MarkAssetModified();

        var patch = host.Send()!;
        var live = host.Worker;
        var liveProbe = live.GetComponent<Probe>()!;
        var (a, b) = (live.Children[0], live.Children[1]);
        liveProbe.Speed = 7f;
        live.Children.Add(new Node { Name = "Spawned" });
        Apply(live, patch);

        Assert.Same(liveProbe, live.GetComponent<Probe>());
        Assert.Equal((42, 7f), (liveProbe.Count, liveProbe.Speed));
        Assert.Equal(["A", "Created", "Spawned"], live.Children.Select(static child => child.Name));
        Assert.Same(b, a.Children.Single());
        Assert.Equal(3, a.GetComponent<Probe>()!.Count);

        live.Children[0].RemoveComponent(a.GetComponent<Probe>()!);
        var before = Serializer.Serialize(live);
        var edited = Harness.Copy(live);
        edited.Children.RemoveAt(2);
        edited.RemoveComponent(edited.GetComponent<Probe>()!);
        var removed = live.Children[2];
        Apply(live, SceneMirror.Diff(before, Serializer.Serialize(edited))!);

        Assert.Empty(live.Components);
        Assert.True(removed.IsDestroyed);
        Assert.Equal(["A", "Created"], live.Children.Select(static child => child.Name));
    }

    /// <summary>Moving an object the game is rotating writes the position only.</summary>
    [Fact]
    public void PositionEditKeepsTheGamesRotation()
    {
        using var host = new Harness();
        host.Sync();
        host.Shown.Position = new Vector3(1, 2, 3);
        host.Tree.MarkAssetModified();
        var patch = host.Send()!;
        host.Worker.Rotation = new Vector3(0, 90, 0);
        var rotated = host.Worker.Orientation;

        Apply(host.Worker, patch);

        Assert.Equal(new Vector3(1, 2, 3), host.Worker.Position);
        Assert.Equal(rotated, host.Worker.Orientation);
    }

    /// <summary>A joint deep in a prefab instance follows the game by stream and by scene sync, without an edit.</summary>
    [Fact]
    public void JointOfAPrefabInstanceFollowsTheGame()
    {
        using var host = new Harness();
        var prefab = Serializer.Serialize(new Node { Name = "Hero", Children = { new Node { Name = "Joint" } } });
        var instance = Serializer.LoadData<Node>(PrefabInstances.Expand(
            PrefabInstances.CreateInstanceJson(Guid.NewGuid(), Guid.NewGuid()), _ => prefab))!;
        host.Edited.Children.Add(instance);
        host.Worker.Children.Add(Harness.Copy(instance));
        host.Sync();
        var joint = host.Shown.Children[2].Children[0];
        var moving = host.Worker.Children[2].Children[0];
        var poses = new PoseStream();
        var edits = host.Tree.RuntimeEdits;

        moving.Position = new Vector3(0, 2, 0);
        host.Sync();

        Assert.Equal(moving.Position, joint.Position);

        moving.Rotation = new Vector3(0, 0, 45);
        host.Stream(poses);

        Assert.Equal(moving.Transform, joint.Transform);
        Assert.Equal(edits, host.Tree.RuntimeEdits);
        Assert.Empty(poses.Capture(host.Worker).ToArray());
    }

    /// <summary>Editing one object never sends another's streamed transform back to the game.</summary>
    [Fact]
    public void StreamedTransformsAreNotSentAsEdits()
    {
        using var host = new Harness();
        host.Sync();
        var poses = new PoseStream();
        host.Worker.Children[0].Position = new Vector3(5, 0, 0);
        host.Stream(poses);
        host.Shown.Children[1].Name = "Typed";
        host.Tree.MarkAssetModified();

        var patch = host.Send()!;

        Assert.Equal([host.Shown.Children[1].Id.ToString()], patch.Select(static entry => entry.Key));
    }

    /// <summary>A transform edited here beats the stream and reaches the game without the streamed rotation.</summary>
    [Fact]
    public void EditedTransformReachesTheGame()
    {
        using var host = new Harness();
        host.Sync();
        var poses = new PoseStream();
        var moving = host.Worker.Children[0];
        moving.Rotation = new Vector3(0, 30, 0);
        host.Stream(poses);
        var shown = host.Shown.Children[0];
        shown.Position = new Vector3(1, 2, 3);
        host.Tree.MarkAssetModified();
        moving.Rotation = new Vector3(0, 60, 0);
        host.Stream(poses);

        Assert.Equal(new Vector3(1, 2, 3), shown.Position);

        var patch = host.Send()!;
        moving.Rotation = new Vector3(0, 90, 0);
        var rotated = moving.Orientation;
        Apply(host.Worker, patch);

        Assert.Equal(new Vector3(1, 2, 3), moving.Position);
        Assert.Equal(rotated, moving.Orientation);
    }

    /// <summary>Morph weights follow the game by stream, and only an edit of them here is sent back.</summary>
    [Fact]
    public void MorphWeightsFollowTheGameAndAreNotSentAsEdits()
    {
        using var host = new Harness();
        var face = new SkinnedModelComponent { MorphWeights = [0f, 0f] };
        host.Edited.Children[0].AddComponent(face);
        host.Worker.Children[0].AddComponent(new SkinnedModelComponent { Id = face.Id, MorphWeights = [0f, 0f] });
        host.Sync();
        var game = host.Worker.Children[0].GetComponent<SkinnedModelComponent>()!;
        var shown = host.Shown.Children[0].GetComponent<SkinnedModelComponent>()!;
        var poses = new PoseStream();
        var edits = host.Tree.RuntimeEdits;

        game.MorphWeights[1] = 0.5f;
        host.Stream(poses);

        Assert.Equal([0f, 0.5f], shown.MorphWeights);
        Assert.Equal(edits, host.Tree.RuntimeEdits);

        // A scene older than the stream takes neither the weights nor a position back.
        var moved = host.Worker.Children[1];
        moved.Position = new Vector3(3, 0, 0);
        host.Stream(poses);
        moved.Position = Vector3.Zero;
        game.MorphWeights[1] = 0f;
        // Something new, or the same answer as before is not read at all.
        host.Worker.Name = "Later";
        host.Sync();
        Assert.Equal("Later", host.Shown.Name);
        Assert.Equal([0f, 0.5f], shown.MorphWeights);
        Assert.Equal(new Vector3(3, 0, 0), host.Shown.Children[1].Position);
        moved.Position = new Vector3(3, 0, 0);
        game.MorphWeights[1] = 0.5f;
        Assert.True(poses.Capture(host.Worker).IsEmpty);

        host.Shown.Children[1].Name = "Typed";
        host.Tree.MarkAssetModified();

        Assert.Equal([host.Shown.Children[1].Id.ToString()], host.Send()!.Select(static entry => entry.Key));

        shown.MorphWeights[0] = 1f;
        host.Tree.MarkAssetModified();
        game.MorphWeights[1] = 0.7f;
        host.Stream(poses);

        Assert.Equal([1f, 0.5f], shown.MorphWeights);
    }

    /// <summary>An answer that cannot be read leaves the last scene shown.</summary>
    [Fact]
    public void UnreadableAnswerKeepsTheShownScene()
    {
        using var host = new Harness();
        host.Sync();
        var shown = host.Shown;

        foreach (var _ in Enumerable.Range(0, 2))
        {
            host.Send();
            host.Answer("not a scene"u8.ToArray(), expectFailure: true);
        }

        Assert.Same(shown, host.Shown);
    }

    static void Apply(Node live, JsonObject patch)
    {
        var scene = SceneMirror.Apply(Serializer.Serialize(live), patch, out var touched);
        SceneMirror.Sync(live, Serializer.LoadData<Node>(scene)!, touched);
    }

    /// <summary>An answer asked for before an edit is dropped, so the edit is not undone on screen.</summary>
    [Fact]
    public void SnapshotOlderThanAnEditIsDropped()
    {
        using var host = new Harness();
        host.Sync();
        host.Worker.Name = "From the game";

        host.Sync(beforeAnswer: () =>
        {
            host.Shown.Children[0].Name = "Typed";
            host.Tree.MarkAssetModified();
        });

        Assert.Equal("Typed", host.Shown.Children[0].Name);
        Assert.Equal("Root", host.Shown.Name);

        // The edit leaves with the next request, alone, and what the game changed beside it then arrives.
        var patch = host.Send()!;
        Assert.Equal([host.Shown.Children[0].Id.ToString()], patch.Select(static entry => entry.Key));
        Apply(host.Worker, patch);
        host.Answer(Encoding.UTF8.GetBytes(Serializer.Serialize(host.Worker)));

        Assert.Equal("Typed", host.Shown.Children[0].Name);
        Assert.Equal("From the game", host.Shown.Name);
    }

    /// <summary>A limited sync writes the listed and new objects only, and still adds and removes them.</summary>
    [Fact]
    public void SyncOnlyTouchesTheListedObjects()
    {
        var live = new Node { Name = "Root" };
        live.Children.Add(new Node { Name = "A" });
        live.Children.Add(new Node { Name = "B" });
        var incoming = Harness.Copy(live);
        var removed = live.Children[1];
        incoming.Name = "Listed";
        incoming.Children[0].Name = "Unlisted";
        incoming.Children.RemoveAt(1);
        incoming.Children.Add(new Node { Name = "Added" });

        SceneMirror.Sync(live, incoming, new Dictionary<Guid, IReadOnlySet<string>?> { [live.Id] = null });

        Assert.Equal("Listed", live.Name);
        Assert.Equal(["A", "Added"], live.Children.Select(static child => child.Name));
        Assert.True(removed.IsDestroyed);
    }

    /// <summary>Editing the running scene never dirties or changes the edited one, which returns on stop.</summary>
    [Fact]
    public void EditedSceneIsUntouched()
    {
        using var host = new Harness();
        var saved = Serializer.Serialize(host.Edited);
        host.Sync();
        host.Inspector.Select(host.Shown.Children[0]);
        host.Inspector.AddComponent(typeof(LightComponent));
        host.Tree.MarkAssetModified();
        host.Assets.AlterAssetIfOpened();

        Assert.False(host.Scene.IsModified);

        host.Stop();

        Assert.Same(host.Edited, host.Shown);
        Assert.Same(host.Edited.Children[0], host.Inspector.SelectedNode);
        Assert.Equal(saved, Serializer.Serialize(host.Edited));
        host.Assets.AlterAssetIfOpened();
        Assert.True(host.Scene.IsModified);
    }
}
