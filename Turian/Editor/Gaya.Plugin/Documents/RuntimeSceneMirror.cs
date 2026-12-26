using System.Text;
using System.Text.Json.Nodes;
using Turian.Editor.Core.Play;

namespace Gaya.Plugin.Turian;

/// <summary>
/// Shows the worker's running scene in the editor's own panels while the playing tab is active: it loads the scene as a
/// mirror, keeps it up to date, and sends what was edited in it back to the worker. One request is in flight at a time,
/// and an answer to a request that predates an edit is dropped.
/// </summary>
sealed partial class RuntimeSceneMirror : IDisposable
{
    static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(250);

    readonly record struct Reply(JsonObject? Values, byte[]? Scene = null, Node? Incoming = null, string? Snapshot = null,
        IReadOnlyDictionary<Guid, IReadOnlySet<string>?>? Changed = null);

    readonly StudioPlayProcessSession session;
    readonly SceneTreeController sceneTree;
    readonly NodeInspectorController inspector;
    readonly AssetManager assets;
    readonly IDocumentService documents;
    readonly ILogger? logger;
    Guid sessionId;
    Node? mirror;
    string baseline = "";
    byte[]? received;
    long sentEdits;
    long trackedEdits;
    Guid[] sentSelection = [];
    TimeSpan sendCost;
    Task<Reply>? request;
    long requested;
    TimeSpan wait = Interval;
    bool failed;

    /// <summary>Creates the mirror; subscribe it before anything that reads the selection on a tab change.</summary>
    /// <param name="session">The play session whose worker owns the running scene.</param>
    /// <param name="sceneTree">Shows the mirror in place of the edited scene.</param>
    /// <param name="inspector">The selection, carried over between the two scenes by id.</param>
    /// <param name="assets">Told when the mirror's tree changed.</param>
    /// <param name="documents">The mirror shows only while the playing document is active.</param>
    /// <param name="logger">Receives a scene that cannot be shown.</param>
    public RuntimeSceneMirror(StudioPlayProcessSession session, SceneTreeController sceneTree,
        NodeInspectorController inspector, AssetManager assets, IDocumentService documents, ILogger? logger = null)
    {
        this.session = session;
        this.sceneTree = sceneTree;
        this.inspector = inspector;
        this.assets = assets;
        this.documents = documents;
        this.logger = logger;
        documents.ActiveChanged += OnActiveChanged;
    }

    bool Shown => mirror is not null && ReferenceEquals(sceneTree.CurrentSceneRoot, mirror);

    bool Plays(IDocument? document) =>
        session.IsActive && document is not null && session.PlayingDocumentId == document.Id;

    /// <summary>Runs one step of the loop on the UI thread; the window calls it each frame.</summary>
    public void Tick()
    {
        if (!session.IsActive || session.SessionId != sessionId)
        {
            Restart();
        }

        if (!Plays(documents.Active))
        {
            return;
        }

        Show();
        // An object added in the mirror is already there when the game's answer comes, so it is marked here.
        if (mirror is { } edited && sceneTree.RuntimeEdits != trackedEdits)
        {
            Track(edited);
        }

        Answer();
        TickPoses();
        if (IsDue())
        {
            Send();
        }
    }

    void Restart()
    {
        Hide(keepSelection: true);
        sessionId = session.SessionId;
        Drop();
        DropPoses();
        (baseline, mirror, received, request, wait, failed) = ("", null, null, null, Interval, false);
    }

    void Answer()
    {
        if (request is { IsCompleted: true } answered)
        {
            request = null;
            Receive(answered);
        }
    }

    // A newly selected node gets its live values at once.
    bool IsDue() => request is null && session.IsReady
        && (Stopwatch.GetElapsedTime(requested) >= wait || !Selected.SequenceEqual(sentSelection));

    // The selection is left alone: the selection memory records it before this tab goes, and restores it after.
    void OnActiveChanged(IDocument? document)
    {
        if (!Plays(document))
        {
            Hide(keepSelection: false);
        }
        else if (mirror is not null && !Shown)
        {
            sceneTree.ShowRuntimeScene(mirror);
        }
    }

    void Show()
    {
        if (mirror is { } running && !Shown)
        {
            KeepingSelection(() => sceneTree.ShowRuntimeScene(running));
        }
    }

    void Hide(bool keepSelection)
    {
        if (!Shown)
        {
            return;
        }

        if (keepSelection)
        {
            KeepingSelection(sceneTree.ShowEditorScene);
        }
        else
        {
            sceneTree.ShowEditorScene();
        }
    }

    // Both scenes hold objects with the same ids.
    void KeepingSelection(Action swap)
    {
        var selected = inspector.SelectedNodes.Select(static node => node.Id).ToList();
        var active = inspector.SelectedNode?.Id;
        swap();
        if (selected.Count == 0 || sceneTree.CurrentSceneRoot is not { } root)
        {
            return;
        }

        var found = selected.Select(id => SceneTreeController.FindNodeById(root, id)).OfType<Node>().ToList();
        inspector.SelectMany(found, found.Find(node => node.Id == active));
    }

    // shortcut: live values cover the first 64 selected nodes of the shared selection, not a locked Inspector's own.
    IEnumerable<Guid> Selected => inspector.SelectedNodes.Select(static node => node.Id).Take(64);

    void Send()
    {
        var started = Stopwatch.GetTimestamp();
        var before = baseline;
        // Serializing is most of what is left on the UI thread, so only an edited mirror is written.
        if (mirror is not null && sceneTree.RuntimeEdits != sentEdits)
        {
            baseline = Text(mirror);
            sentEdits = sceneTree.RuntimeEdits;
            received = null;
        }

        sentSelection = [.. Selected];
        requested = Stopwatch.GetTimestamp();
        (Dictionary<Guid, Transform>, Dictionary<Guid, float[]>)? game = null;
        if (!ReferenceEquals(before, baseline))
        {
            game = (new(streamed), new(weights));
            Sending();
        }

        request = RequestAsync(session, before, baseline, game, received, sentSelection, sceneTree.AssetLoader);
        sendCost = Stopwatch.GetElapsedTime(started);
    }

    static string Text(Node root) => Encoding.UTF8.GetString(SceneMirror.Snapshot(root));

    // Diffing and loading touch nothing on screen, so they happen off the UI thread.
    static async Task<Reply> RequestAsync(StudioPlayProcessSession session, string before, string sent,
        (Dictionary<Guid, Transform> Poses, Dictionary<Guid, float[]> Weights)? game, byte[]? last, Guid[] selected, IAssetLoader loader)
    {
        var playing = session.SessionId;
        var patch = game is null
            ? null
            : await Task.Run(() => PoseStream.WithoutStreamed(SceneMirror.Diff(before, sent),
                    game.Value.Poses, game.Value.Weights))
                .ConfigureAwait(false);
        if (session.SessionId != playing
            || await session.SyncRuntimeAsync(patch, selected).ConfigureAwait(false) is not { } answer)
        {
            return default;
        }

        var split = Array.IndexOf(answer, (byte)'\n');
        var values = Serializer.ParseNode(Encoding.UTF8.GetString(answer, 0, split)) as JsonObject;
        var scene = answer[(split + 1)..];
        return IsNews(scene, last) ? Read(values, scene, sent, loader) : new Reply(values);
    }

    static bool IsNews(byte[] scene, byte[]? last) =>
        !scene.AsSpan().SequenceEqual("null"u8) && !scene.AsSpan().SequenceEqual(last);

    static Reply Read(JsonObject? values, byte[] scene, string sent, IAssetLoader loader)
    {
        var incoming = Serializer.LoadData<Node>(Encoding.UTF8.GetString(scene), loader)
            ?? throw new InvalidDataException("The running scene is empty.");
        // Written before Sync takes the incoming objects apart, as this side would write the mirror afterwards.
        var snapshot = Text(incoming);
        var changed = sent.Length == 0 ? null : SceneMirror.Diff(sent, snapshot)?.ToDictionary(
            static entry => Guid.Parse(entry.Key), static _ => (IReadOnlySet<string>?)null);
        return new Reply(values, scene, incoming, snapshot, changed);
    }

    void Receive(Task<Reply> answered)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            var reply = answered.GetAwaiter().GetResult();
            ShowScene(reply);
            ShowValues(reply.Values);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            if (!failed)
            {
                logger?.LogWarning(error, "The running scene cannot be shown");
                failed = true;
            }
        }

        // shortcut: a sync uses the UI thread, so big scenes refresh less often to stay under a tenth of it.
        var cost = sendCost + Stopwatch.GetElapsedTime(started);
        wait = TimeSpan.FromTicks(Math.Max(Interval.Ticks, cost.Ticks * 10));
    }

    void ShowScene(Reply reply)
    {
        // An edit made since the request is newer than the answer; the next request carries it.
        if (reply.Incoming is not { } incoming || (mirror is not null && sceneTree.RuntimeEdits != sentEdits))
        {
            return;
        }

        if (mirror is null || mirror.Id != incoming.Id)
        {
            streamed.Clear();
            weights.Clear();
            Open(incoming);
            baseline = Text(incoming);
        }
        else
        {
            Refresh(mirror, incoming, reply);
        }

        received = reply.Scene;
    }

    void Refresh(Node shown, Node incoming, Reply reply)
    {
        if (reply.Changed is { } changed)
        {
            Update(shown, incoming, changed);
            ReapplyPoses();
        }

        baseline = reply.Snapshot!;
    }

    void ShowValues(JsonObject? values)
    {
        if (values is null)
        {
            return;
        }

        foreach (var node in inspector.SelectedNodes)
        {
            foreach (var target in node.Components.Cast<IdObject>().Prepend(node))
            {
                LiveValues.Update(target, values);
            }
        }
    }

    // Loaded as the edited scene was, so nothing runs here that opening a scene would not.
    void Open(Node incoming)
    {
        if (sceneTree.EditorSceneRoot is { } edited)
        {
            incoming.AwakeLike(edited);
        }
        else
        {
            incoming.Awake(null);
        }

        Drop();
        Track(incoming);
        mirror = incoming;
        sentEdits = sceneTree.RuntimeEdits;
        KeepingSelection(() => sceneTree.ShowRuntimeScene(incoming));
    }

    void Track(Node root)
    {
        trackedEdits = sceneTree.RuntimeEdits;
        posed = null;
        foreach (var target in SceneMirror.Objects(root))
        {
            LiveValues.Track(target);
        }
    }

    void Drop()
    {
        if (mirror is null)
        {
            return;
        }

        foreach (var target in SceneMirror.Objects(mirror))
        {
            LiveValues.Forget(target);
        }
    }

    void Update(Node root, Node incoming, IReadOnlyDictionary<Guid, IReadOnlySet<string>?> changed)
    {
        var result = SceneMirror.Sync(root, incoming, changed);
        foreach (var target in result.Added)
        {
            LiveValues.Track(target);
        }

        if (result.TreeChanged || result.Added.Count > 0)
        {
            posed = null;
        }

        if (!result.TreeChanged)
        {
            return;
        }

        var kept = inspector.SelectedNodes
            .Where(node => ReferenceEquals(SceneTreeController.FindNodeById(root, node.Id), node)).ToList();
        if (kept.Count != inspector.SelectedNodes.Count)
        {
            inspector.SelectMany(kept, inspector.SelectedNode);
        }

        assets.UpdateSelectedNode();
        inspector.RefreshSelection();
    }

    /// <inheritdoc />
    public void Dispose() => documents.ActiveChanged -= OnActiveChanged;
}
