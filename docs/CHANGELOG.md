# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

- Added: skeletal animation, GPU skinning, cross-fades and humanoid retargeting #49
- Added: look-at, two-bone IK, foot placement #178
- Added: animation preview inspector #49
- Added: motion vectors and the Motion debug view #511
- Fixed: metas of files removed while Studio was closed
- Fixed: NativeAOT export with script classes split over several files #292

## [5.16.0] - 2026-12-26

- Added: global illumination, reflection probes, ambient occlusion, screen-space reflections, HDR skies, tone mapping, bloom and temporal antialiasing #51
- Added: shadows #39
- Fixed: assets panel redundant search

## [5.15.0] - 2026-12-25

- Fixed: in-game text input and clipboard #505
- Added: `playmode --input` and `--safe-area`
- Added: `deploy --no-follow`
- Fixed: cameras are sized by `PlayerFrames` before each tick
- Fixed: Studio ui hardening
- Added: tabs navigation
- Added: links, colors, selection and a toolbar in the Gaya tasks panel #465
- Added: Gaya command palette #465
- Added: Gaya Agent panel #465
- Added: Gaya terminal #465
- Added: Gaya search and replace #465
- Added: Git integration and panels #465
- Added: Gaya tasks panel and task commands #465
- Added: Gaya debugger support #465
- Added: Gaya open any file/folder/solution #465
- Added: Gaya text editor services #465
- Added: standalone Gaya solution and test project #465

## [5.14.0] - 2026-12-19

- Added: `AssetDropRule`
- Added: drag models into the Scene view

## [5.13.0] - 2026-12-18

- Added: inspector attributes #21 #22 #23 #24 #25 #26
- Added: saved private members and `FormerlySerializedAs` #20

## [5.12.0] - 2026-12-17

- Added: material alpha modes opaque, mask and blend #4

## [5.11.0] - 2026-12-13

- Changed: new icon set
- Added: game view resolution and options #176
- Changed: new icon set
- Changed: shaders converted from GLSL to Slang #60

## [5.10.0] - 2026-12-12

- Added: Japanese and Chinese translations
- Added: Int and Short versions for Vector2 and Vector3
- Added: Studio survives crashing scripts
- Changed: Studio Play runs the game in its own process
- Changed: external MASS4.Localization #302 #464
- Changed: several small Studio QoL

## [5.9.0] - 2026-12-04

- Added: playmode --out-every frame sequence
- Changed: several code style optimizations
- Changed: Settings scopes: Global, Workspace and Personal Workspace
- Fixed: brick NuGet restore tolerates package version skew
- Fixed: Studio startup in published desktop packages and recovery from invalid brick settings.
- Fixed: headless playmode camera aspect

## [5.8.0] - 2026-12-03

- Added: Scene Tree search #69
- Added: Asset Browser details view #461
- Added: Output panel with modern widgets #307
- Fixed: Game viewport owns the keyboard.
- Fixed: reopening a project reuses the cache #469
- Fixed: each FBX loads once #469
- Fixed: several fixes #454 #408 #452 #445 #458 #410

## [5.7.0] - 2026-12-02

- Added: brick presentation metadata #390
- Added: model import timing #463
- Fixed: settings scope menu entries clipped #401
- Fixed: `brick pack --precast` builds project-based bricks.

## [5.6.0] - 2026-12-01

- Added: Scene view toggle for the screen overlay layer #422
- Changed: shared document undo history #421 #448

## [5.5.0] - 2026-11-28

- Added: editor brick panels #70
- Added: per-document-type layouts
- Added: asset reimport signal on the asset database #422
- Added: workspace documents #420
- Fixed: open read-only assets from the asset browser #449
- Fixed: save work before component tests #448

## [5.4.0] - 2026-11-24

- Added: CPU and GPU profiler #85
- Changed: Guinevere 7.0.0

## [5.3.0] - 2026-11-21

- Added: studio and personal settings #401.
- Added: external code editor #396 #398 #403 #404.
- Added: DataAsset validation on save, variant override editing, and the `validate` CLI command #148.
- Added: scoped headless project services for CLI brick commands #161.
- Changed: Project Settings menu.

## [5.2.0] - 2026-11-17

- Added: component test runner #66.
- Added: Output icons, multi-select copy and links.
- Added: Output icons, multi-select copy and links.
- Added: status bar enhanced with frame time, memory and latest message.
- Changed: Color fields.

## [5.1.0] - 2026-11-16

- Added: platform toolchain doctor command #267.
- Changed: brick panel improvements.
- Fixed: Android build profiles #265 #367
- Fixed: less export CLI verbosity.

## [5.0.0] - 2026-11-14

- Changed (breaking): Editor Core link no renderer or GUI.
- Changed (breaking): the game loop runs named phases that subsystems join with `IGameLoopSubsystem`.
- Changed: `BricksSettings` moved to the editor.
- Changed: dependencies bumped
- Removed: object pools moved to the `org.mass4.turian.pooling` #90.

## [4.1.2] - 2026-11-13

- Fixed: compile skips validators of bricks that cannot load

## [4.1.1] - 2026-11-13

- Added: things can live per session #358.

## [4.1.0] - 2026-11-12

- Added: Object pool #90.
- Added: application, session and scene lifetimes #358.
- Changed: CI package jobs run in parallel #370.
- Fixed: brick refresh race #330.

## [4.0.0] - 2026-11-11

- Added (breaking): dotnet 11
- Added: android `org.mass4.turian.android brick` #254 #255 #257 #258 #259 #260 #261 #269 #271 #272 #274 #275 #343
- Fixed: Studio's file dialog no longer hangs on Linux mounts
- Fixed: Vulkan semaphores are per swapchain image

## [3.11.0] - 2026-11-09

- Added: audio playback #61 #95.
- Fixed: Windows cleanup of brick dependency-version tests #61.

## [3.10.0] - 2026-11-05

- Added: brick CLI plugins #340.
- Changed: reuse compiled test outputs.
- Removed: UI document preview contract from the Vulkan renderer.

## [3.9.0] - 2026-11-04

- Changed: built-in type aliases through MASS4.StableIdentity #331.
- Fixed: internals working on Windows and Linux #75.
- Fixed: allow disable impossible to reach bricks.
- Fixed: Windows artifacts are now built and tested on Windows CI runners.
- Fixed: Windows fails when two brick downloads.

## [3.8.0] - 2026-10-31

- Changed: built-in type aliases resolve through the shared MASS4.StableIdentity rename map #331.

## [3.7.0] - 2026-10-30

- Added: DataAsset-Driven Design #55.
- Added: generated startup metadata for NativeAOT server exports #292.
- Added: line and trail renderers with world-space SDF text #110.
- Added: typed source-test dependencies for brick workflows #337.
- Added: bricks pinned store, git and archive sources #338.
- Changed: shared MASS4.Localization library and the localization brick #344.
- Fixed: baking, packing or publishing a studio-only brick.
- Fixed: Studio brick changes report when plugin activation requires a restart.

## [3.6.0] - 2026-10-27

- Fixed: brick CI template uses the current CLI and workflow names.
- Added: rag dolls #64 #111;

## [3.5.0] - 2026-10-26

- Added: standalone physics bricks #64;
- Added: build and simulation settings diagnostics #324.
- Added: cached camera traversal and draw preparation.
- Changed: engine-managed node children and components.
- Fixed: Scene view component gizmos during play and pause #48.
- Fixed: brick-resolution errors stay actionable.

## [3.4.1] - 2026-10-25

- Fixed: cached brick bakes honor host compatibility.
- Fixed: malformed store answers name their endpoint #322.

## [3.4.0] - 2026-10-24

- Changed: bake twins are store variants.

## [3.3.2] - 2026-10-24

- Changed: publish NuGet packages.

## [3.3.1] - 2026-10-23

- Fixed: publish Gaya and Turian NuGet packages on release tags.

## [3.3.0] - 2026-10-23

- Added: asset store integration.
- Added: pluggable versioned saving system #89.
- Added: nuget support inside bricks #313.
- Changed: cameras, in-game UI, OBJ import, saves, GPU occlusion culling and the Windows looks moved to their own brick repositorie.
- Changed: major change in code style.
- Fixed: built-in studio bricks failing to load at startup
- Fixed: studio-only bricks failing to pack
- Fixed: and hidden folders such as `.github` being imported as assets.

## [3.2.0] - 2026-10-14

- Added: async scheduler foundation #88.
- Added: GPU instancing: identical mesh and material draws batch automatically #104
- Added: Gaya test project #77
- Fixed: `ktx validate` test in CICD #31

## [3.1.0] - 2026-10-14

- Added: camera background color controls the Game view and exported game's clear color.
- Added(android): the renderer survives surface loss and restore #246
- Added: KTX2 format #247
- Added: brick manifest platform allow-list and per-platform NuGet #248
- Added: application identifier sanitizer (for Java-package) #250
- Added: dotnet locator #251
- Changed: KTX2 replaces .amtex as the cooked texture container #31
- Changed: OAP and content discovery contracts #242 #243 #244
- Changed: platform-specific export steps #236 #252
- Changed: Vulkan renderer enhancements #237 #239 #245
- Changed: the MSAA sample count is a graphics setting #240
- Changed: UI brick resolves controller types from loaded assemblies #249
- Changed: OAP 1.1 packages (Zstandard, streamable chunked blobs, tombstones, aligned blobs) #133
- Changed: KTX2 and OAP libraries live in their own repositories and are referenced through local paths #133
- Removed: last .ammesh leftovers (catalog repair check, benchmark baseline)
- Fixed: asset loads reliably retry after failed metadata reads without retaining completed tasks.
- Fixed: mesh and task shader stages only when the device enables mesh shading #238
- Fixed: a KeyUp without a matching KeyDown no longer throws #241
- Fixed: `oap pack --store` stores assets instead of compressing them #133
- Fixed: install glslc in release-check
- Fixed: windowed and headless players quit on Ctrl+C or SIGTERM; a second interrupt terminates a hung game.

## [3.0.0] - 2026-10-11

- Changed (breaking): `.pss` color themes with hot reload #213
- Changed (breaking): Guinevere fluent effects.
- Changed (breaking): Gaya settings use class-level attributes as their sole configuration
- Changed (breaking): Wavefront OBJ import is an optional editor-only brick #47
- Changed (breaking): glTF 2.0 / GLB is now the internal mesh format
- Changed (breaking): Vulkan renderer moved out of core into a brick #62 #35
- Added: build profiles and platforms; headless dedicated server builds
- Added: `Assets/Project.dataasset` registers settings and build profiles and records the engine version
- Added: Asset browser revamp #68
- Added: Theme bricks from the command line #215
- Added: Bricks panel moved to Gaya with studio/project scopes #214
- Added: scene Frame Statistics HUD #59
- Added: temporary scenes
- Added: Icon sets (Mono, Color) #217
- Added: Material 3 as default theme; classic OS themes as bricks #212
- Added: in-game UI supports GPU rendering on Vulkan.
- Added: the `test` build target also emits a TRX report
- Added: Build Profiles window
- Improved: Panels API delegate tab-strip area.
- Improved: Studio renders on demand
- Improved: "Build & Run" and "export" skip the redundant NuGet restore already done during setup.
- Changed: Guinevere controls now use style sheets #218
- Changed: project solution generator revamped
- Fixed: local builds report the engine version from the csproj `Version`
- Fixed: shaders compile to SPIR-V 1.5, which Vulkan 1.2 devices load

## [2.3.1] - 2026-10-07

- Improved: improved asset caching for startup and "Build & Run".
- Recent projects use menu rows and configured titles with a fitted current-project control; native windows use Gaya or project-specific Turian titles and icons, and
- Added: Scene and Game views share their configured empty sky.
- Changed: Output filter for internal Studio messages.
- Changed: Disabled hierarchy branches appear dimmed.
- Fixed: release builds run again: the `release` job runners install glslc.

## [2.3.0] - 2026-10-06

- Added: multi-selection and multi-object editing #82

## [2.2.0] - 2026-10-06

- Added: tags and layers #91

## [2.1.0] - 2026-10-04

- Added: frustum culling CPU #8 GPU/HZB draft #52
- Added: multiplayer foundation #155
- Fixed: scene gizmos

## [2.0.0] - 2026-10-03

- Added: collapsable main menu and windowless
- Added: identity, content overlay and runtime save contracts #63 #197
- Added: BRICKS plugin system #79
- Added: dependency injection and DataAsset services #44
- Changed: struct Transform and allocation-free scene traversal #32 #132 #58
- Changed: send form generator to Guinevere: Autoformer #194
- Changed: chore(release): 2.0.0

## [1.2.0] - 2026-09-29

- Added: inspector property drawers and metadata #28 #29
- Fixed: Rider/Qodana warnings

## [1.1.0] - 2026-09-28

- Added: undo/redo with per-document history #81
- Added: nested prefabs, variants, override tracking, and themed controls #84 #185
- Fixed: start the asset importer when a project opens
- Changed: split CRAP hotspots and cover them with tests

## [1.0.1] - 2026-09-25

- Fixed: publish successful platform artifacts even when one build fails

## [1.0.0] - 2026-09-25

- First commit!

[Unreleased]: https://github.com/MASS4ORG/Turian/compare/v5.16.0...HEAD
[5.16.0]: https://github.com/MASS4ORG/Turian/compare/v5.15.0...v5.16.0
[5.15.0]: https://github.com/MASS4ORG/Turian/compare/v5.14.0...v5.15.0
[5.14.0]: https://github.com/MASS4ORG/Turian/compare/v5.13.0...v5.14.0
[5.13.0]: https://github.com/MASS4ORG/Turian/compare/v5.12.0...v5.13.0
[5.12.0]: https://github.com/MASS4ORG/Turian/compare/v5.11.0...v5.12.0
[5.11.0]: https://github.com/MASS4ORG/Turian/compare/v5.10.0...v5.11.0
[5.10.0]: https://github.com/MASS4ORG/Turian/compare/v5.9.0...v5.10.0
[5.9.0]: https://github.com/MASS4ORG/Turian/compare/v5.8.0...v5.9.0
[5.8.0]: https://github.com/MASS4ORG/Turian/compare/v5.7.0...v5.8.0
[5.7.0]: https://github.com/MASS4ORG/Turian/compare/v5.6.0...v5.7.0
[5.6.0]: https://github.com/MASS4ORG/Turian/compare/v5.5.0...v5.6.0
[5.5.0]: https://github.com/MASS4ORG/Turian/compare/v5.4.0...v5.5.0
[5.4.0]: https://github.com/MASS4ORG/Turian/compare/v5.3.0...v5.4.0
[5.3.0]: https://github.com/MASS4ORG/Turian/compare/v5.2.0...v5.3.0
[5.2.0]: https://github.com/MASS4ORG/Turian/compare/v5.1.0...v5.2.0
[5.1.0]: https://github.com/MASS4ORG/Turian/compare/v5.0.0...v5.1.0
[5.0.0]: https://github.com/MASS4ORG/Turian/compare/v4.1.2...v5.0.0
[4.1.2]: https://github.com/MASS4ORG/Turian/compare/v4.1.1...v4.1.2
[4.1.1]: https://github.com/MASS4ORG/Turian/compare/v4.1.0...v4.1.1
[4.1.0]: https://github.com/MASS4ORG/Turian/compare/v4.0.0...v4.1.0
[4.0.0]: https://github.com/MASS4ORG/Turian/compare/v3.11.0...v4.0.0
[3.11.0]: https://github.com/MASS4ORG/Turian/compare/v3.10.0...v3.11.0
[3.10.0]: https://github.com/MASS4ORG/Turian/compare/v3.9.0...v3.10.0
[3.9.0]: https://github.com/MASS4ORG/Turian/compare/v3.8.0...v3.9.0
[3.8.0]: https://github.com/MASS4ORG/Turian/compare/v3.7.0...v3.8.0
[3.7.0]: https://github.com/MASS4ORG/Turian/compare/v3.6.0...v3.7.0
[3.6.0]: https://github.com/MASS4ORG/Turian/compare/v3.5.0...v3.6.0
[3.5.0]: https://github.com/MASS4ORG/Turian/compare/v3.4.1...v3.5.0
[3.4.1]: https://github.com/MASS4ORG/Turian/compare/v3.4.0...v3.4.1
[3.4.0]: https://github.com/MASS4ORG/Turian/compare/v3.3.2...v3.4.0
[3.3.2]: https://github.com/MASS4ORG/Turian/compare/v3.3.1...v3.3.2
[3.3.0]: https://github.com/MASS4ORG/Turian/compare/v3.2.0...v3.3.0
[3.2.0]: https://github.com/MASS4ORG/Turian/compare/v3.1.0...v3.2.0
[3.1.0]: https://github.com/MASS4ORG/Turian/compare/v3.0.0...v3.1.0
[3.0.0]: https://github.com/MASS4ORG/Turian/compare/v2.3.1...v3.0.0
[2.3.1]: https://github.com/MASS4ORG/Turian/compare/v2.3.0...v2.3.1
[2.3.0]: https://github.com/MASS4ORG/Turian/compare/v2.2.0...v2.3.0
[2.2.0]: https://github.com/MASS4ORG/Turian/compare/v2.1.0...v2.2.0
[2.1.0]: https://github.com/MASS4ORG/Turian/compare/v2.0.0...v2.1.0
[2.0.0]: https://github.com/MASS4ORG/Turian/compare/v1.2.0...v2.0.0
[1.2.0]: https://github.com/MASS4ORG/Turian/compare/v1.1.0...v1.2.0
[1.1.0]: https://github.com/MASS4ORG/Turian/compare/v1.0.1...v1.1.0
[1.0.1]: https://github.com/MASS4ORG/Turian/compare/v1.0.0...v1.0.1
[1.0.0]: https://github.com/MASS4ORG/Turian/releases/tag/v1.0.0
