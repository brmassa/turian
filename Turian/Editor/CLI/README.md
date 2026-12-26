# Turian CLI

## Component tests

`turian-cli test <project> [--filter <name>] [--list] [--results <junit.xml>]` builds the project's top-level `Tests/` folder separately and runs `[SceneTest]` methods without graphics or audio. Failures, compilation errors and empty runs exit nonzero. Reports default to `TestResults/results.xml`. See [Component testing](https://turian.mass4.org/docs/manual/debugging/component-testing/).

## Brick commands

The CLI discovers public `ICliPlugin` implementations in the compiled runtime and editor assemblies of installed bricks before parsing commands. Plugins reference `MASS4.Turian.Cli.Sdk` and `System.CommandLine`; they receive their brick folder, selected project and logger through `CliPluginContext`. Providers must have a public parameterless constructor and keep command creation free of workspace changes.

Project bricks come from the nearest `Bricks/manifest.json` above the current directory. Use the global `--cli-project <folder>` option to select a different project, independently of a command's destination options. Bricks installed with `brick add --studio` also contribute commands outside projects. A project installation takes precedence over a studio installation of the same brick. Discovery uses compiled precast payloads; build a source brick before linking it for CLI development. The CLI does not compile or execute project scripts while displaying help.

Each provider returns `CliCommand` registrations. An empty parent path adds a top-level command; `new CliCommand(command, "import")` adds a command under a shared `import` group. Multiple plugins may share groups. Built-in commands, existing commands and aliases cannot be replaced; an invalid provider's registrations are rejected together and logged without disabling other providers.

Unity package conversion is supplied by the optional `org.mass4.turian.unity-import` brick. Install its compiled distribution into the studio to import into arbitrary destinations:

```sh
turian-cli brick add org.mass4.turian.unity-import --studio
turian-cli import unitypackage assets.unitypackage --project path/to/game
```

The UI brick supplies the headless `ui` command. Select the project containing its compiled installation:

```sh
turian-cli --cli-project path/to/game ui --file path/to/menu.ui --out menu.png
```

Plugin commands and their options appear in normal `--help` output only when their provider brick is installed and compiled.

Headless tools for project compilation, asset import, builds, scene diagnostics and brick distribution.

From the repository root:

```sh
dotnet run --project Turian/Editor/CLI -- --help
```

Requires .NET 10. Commands share their implementation with Studio through [Editor Core](../Core/), which links no renderer or GUI toolkit.

## Rendering and optional commands

Rendering commands (`screenshot`, `play --out`, `pick`) reach graphics only through `IEditorRenderBackend`: the first assembly named `Turian.Editor.Rendering.*` beside the CLI or in a built-in brick's `Precast~/editor` folder supplies the device, offscreen captures and thumbnails. The CLI ships the Vulkan backend; another backend replaces it without CLI changes, and commands that render report a missing backend instead of failing to start.

`screenshot <project> --debug-view <name>` writes one lighting term instead of the lit result: `None` (default), `Cascades` (shadow cascades), `AmbientOcclusion`, `Reflections`, `Irradiance` or `Normals`.

Assemblies named `Turian.Cli.Plugins.*` beside the CLI are loaded as built-in `ICliPlugin` providers. The Studio publishes `theme verify` this way, so a CLI-only installation carries no GUI toolkit and lacks that command.

## Materialize producer sources

`brick materialize` downloads a pinned dependency's producer layout into a writable folder without changing a project manifest or lock. Store sources verify the registry signature, SHA256, identity, version and source variant before extraction. A destination must be absent or empty; failed fetches leave it untouched.

```sh
turian-cli brick materialize org.mass4.turian.physics@1.0.0
turian-cli brick materialize com.example.rules@1.2.3 --path Bricks/com.example.rules --store https://bricks.example.com --key path/to/store.pub --variant source
```

The default destination is `Bricks/<id>` and the default store is `https://bricks.mass4.org`, with its embedded signing trust. `--store` accepts a custom store origin or its `/v1` registry URL; use `--key` for independently verified public keys (repeat the option or separate key lines with newlines). Fetch authentication reads `SOURCE_DEP_TOKEN`, or the store's existing `GAYA_REGISTRY_TOKEN_<HOST>` environment variable and saved login. Public downloads require no token. The command never saves a supplied token.

The same command accepts typed JSON for reusable workflow dependencies. JSON paths are relative to `--root` (default `Bricks`); `--path` explicitly overrides the destination. The workflow caller's `brick` path is reserved.

```sh
turian-cli brick materialize '{"type":"store","id":"com.example.rules","version":"1.2.3","path":"com.example.rules"}'
turian-cli brick materialize '{"type":"git","url":"https://gitlab.com/team/rules.git","ref":"0123456789abcdef0123456789abcdef01234567","path":"com.example.rules"}'
turian-cli brick materialize '{"type":"archive","url":"https://example.com/rules.tar.gz","sha256":"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef","path":"com.example.rules"}'
```

Git requires HTTPS and a full commit SHA; protected `v<semver>` tags are also accepted for first-party `MASS4ORG` GitHub repositories. Legacy `repository/ref/path` JSON expands to a GitHub HTTPS source. Git metadata and fetch credentials are removed from the resulting layout. Archives require SHA256 and support ZIP, tar and tar.gz, with one optional enclosing folder. Archive traversal, symbolic links and hard links are refused. Fetch failures emit `::error::` and exit with status 1.

## Frame statistics

The optional UI brick provides a **Frame Statistics HUD** component (`FrameStatisticsHudComponent`), authored on a scene node through **Add Component → UI → Frame Statistics HUD**. Bistro includes a node named **Frame Statistics HUD**. Its Inspector exposes **Show Hud**, position, size and font size; disabling or removing the component disables its own frame collection. The GUI runs only during Play in the Game view or game player. Stopped previews and the Scene viewer exclude it. The HUD shows its latest 60 frames: actual FPS and frame interval, render CPU elapsed time, submitted standard geometry draws and triangles, CPU frustum culling, material descriptor binds and rendering-thread managed allocations. Numeric formatting uses BCL spans and the drawable reuses ASCII glyphs.

The Game panel header also has a **Stats** button, off by default for each panel instance. Enable it to display the same metrics in the panel's upper-right corner during Play, even without a HUD node or the UI brick. This editor option adds no scene objects, leaves game input available through the overlay, and stops collecting when disabled unless an authored HUD is active. Pause and stopped previews hide the overlay and clear its samples.

Capture Bistro measurements without opening a window:

```sh
dotnet run --project Turian/Editor/CLI -- playmode path/to/example-02-bistro --frames 120 --stats /tmp/bistro-stats.json
```

Each frame advances exactly one fixed simulation step, so `--frames 120` runs 120 ticks on any machine and two runs of the same scene are comparable. Add `--realtime` to advance each frame by its wall-clock time instead, as the Studio does; a slow machine then catches up with several ticks per frame. Play mode in the Studio, `playmode` and an exported game run the same game-loop phases.

`--stats` enables offscreen rendering even when `--out` is omitted. Add `--out /tmp/bistro.png` to save the final image. Use an already imported project; asset import/compilation and device creation are outside the measured scene load. The JSON report includes scene read/deserialization/prefab expansion/awake time, cold model and texture decode/upload attempt counts and accumulated times, each frame's actual tick-and-render wall time, managed allocations and render preparation/submission scopes. The first frame can include material and texture loading; inspect the samples and median alongside the mean. Fixed simulation delta time is never used to calculate headless performance FPS.

Render CPU and submission elapsed times include the offscreen GPU completion wait and image staging transfer. Pixel copying and PNG encoding are excluded. Draw calls and triangle counts cover the standard geometry pass; editor gizmos and UI are excluded. With GPU occlusion enabled these are submitted indirect commands and candidate triangles, not the number ultimately executed by the GPU. HUD FPS includes the editor's frame rate cap, other panels and preview cameras.

Texture payload bytes are the existing process-wide cached texture data total, including mip levels; they are not an allocator residency or total GPU memory measurement. GPU timestamps and allocator buffer/texture/render-target totals are unavailable and explicitly `null` in JSON. GPU timestamp queries remain deferred to the graphics boundary and profiler work: Vulkan requires queue-family timestamp support, query pool ownership/reset, valid-bit handling and conversion by `timestampPeriod`. See the [Khronos timestamp sample](https://docs.vulkan.org/samples/latest/samples/api/timestamp_queries/README.html). CPU stopwatch scopes cannot isolate GPU execution.
