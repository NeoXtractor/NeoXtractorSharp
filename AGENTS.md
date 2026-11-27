# NeoXtractorSharp agent guide

This guide covers the C# solution. Inspect the affected implementation, callers, sample inputs, and
compatibility contract before editing. Keep changes focused and use code, verified samples, or
established references for claims about formats and behavior.

## Build and project boundaries

[NeoXtractor.slnx](NeoXtractor.slnx) contains 12 projects. The solution targets `net11.0` and uses
the .NET 11 SDK, nullable reference types, and implicit usings. The desktop host uses Avalonia.

| Project or group | Responsibility and compile-time dependencies |
| --- | --- |
| `NeoXtractor.Core` | Archive readers, decoders, resource conversion, configuration models, and game plugin and mapping contracts. Keep it independent of the hosts and Avalonia. |
| `NeoXtractor.Cli` | Command parsing, dispatch, and batch workflows. References Core. |
| `NeoXtractor.Gui` | Desktop startup, archive sessions, settings, and viewers. References Core and `NeoXtractor.Gui.Abstractions`. |
| `NeoXtractor.Gui.Abstractions` | `IGameUiExtension` and its desktop-facing contract. References Core and Avalonia. |
| `NeoXtractor.Plugin/{Generic,Hpma,IdentityV,InflaNew,OmyOmrc,Smc,Wj}` | Seven game plugins. Inherit their Core reference and build settings from [plugin Directory.Build.props](src/NeoXtractor.Plugin/Directory.Build.props). |
| `NeoXtractor.Plugin/IdentityV.Ui` | Identity V path-mapping dialog and GUI extension. References IdentityV and Gui.Abstractions, with Core inherited from the plugin props. |

`Cli` and `Gui` also have build-order project references with `ReferenceOutputAssembly=false`. Their
MSBuild targets copy the plugin DLLs, dependency manifests, private dependencies, and declared
content into `plugins/<Game>/` for build and publish. [Plugin
Directory.Build.targets](src/NeoXtractor.Plugin/Directory.Build.targets) describes the outputs and
preserves shared type identity by excluding the host's Core, GUI contract, and Avalonia assemblies
from the plugin copies. The CLI excludes `.Ui` projects from its build and copy lists. Check the
published layout as well as the build layout when changing these targets.

### Where changes belong

| Area | Entry points and ownership |
| --- | --- |
| `Core/Archives/`, `Core/Npk/`, `Core/Wpk/` | `ArchiveFactory` and `IArchiveReader` provide the host-facing boundary. Container-specific indexes, offsets, decoding, and package resolution live in the corresponding reader domain. |
| `Core/Plugins/`, `Core/Mapping/`, `Core/Config.cs` | Game discovery and configuration contracts, path and Wwise mapping interfaces, and shared config models. |
| `Core/Formats/` | Content processor registration, selection, and external processor loading. |
| `Core/Audio/Wwise/`, `Core/Video/NewBasis/`, `Core/Images/` | WEM and BNK, NBS and its container exports, and texture conversion. |
| `Core/Mesh/`, `Core/Cocos/`, `Core/Bindict/`, `Core/XmlConverter/` | Resource parsers and their models and converters. Keep shared mesh exporters on the canonical mesh model. |
| `Core/Hashing/`, `Core/Infrastructure/` | Reusable hashing, IO helpers, logging, asset paths, and cross-format export helpers. Keep game-specific handling in its plugin or reader domain. |
| `Plugin/IdentityV/Id5Mapping/` | Identity V path indexes, path recovery, Wwise event and bank mapping, and associated tooling and data. Core accesses these features through mapping contracts. |
| `Gui/Settings/`, `Gui/Theme/`, `Gui/Filter/`, `Gui/Models/`, `Gui/Views/`, `Gui/Viewers/` | Desktop presentation, settings and configuration migration, filtering, and rendering. |

Keep binary parsing, decoding, and conversion out of UI controls and CLI argument code. Keep
engine-specific behavior at the narrowest existing boundary. Introduce a new project or extract a
service only when a concrete responsibility and its ownership are clear. Stale or apparently unused
code requires caller verification before removal.

## Plugin and host startup

- [GamePlugins](src/NeoXtractor.Core/Plugins/GamePlugins.cs) discovers `NeoXtractor.Plugin.*.dll`
  from the application directory and its `plugins/` tree and caches the discovered game plugins. A
  `GamePlugin` supplies a stable `GameId`, config, and optional initialization, `IGameCommand`
  commands, and `IGameSelfTest` vectors. Keep game-specific CLI commands and mapping services in the
  plugin. The Identity V plugin owns `pathindex` and `wwiseindex`.
- The [desktop App](src/NeoXtractor.Gui/App.axaml.cs) sets `GamePlugins.SharedTypes` before
  discovery, shares the GUI contract and Avalonia type identity, then merges plugin configs with
  saved settings. [GameUiExtensions](src/NeoXtractor.Gui/Plugins/GameUiExtensions.cs) separately
  discovers `.Ui.dll` companions for the desktop host and resolves them by `GameId`. The Identity V
  UI companion is packaged next to its headless plugin.
- `PathMapping` resolves `IGameMappingSupport` by game ID, with the first registered mapping as the
  fallback. Preserve the fallback and register game-specific implementations from plugin
  initialization.
- [FormatPluginLoader](src/NeoXtractor.Core/Formats/PluginLoader.cs) handles external
  `FormatProcessor` DLLs separately from game definitions and UI extensions. Its search includes
  `NEOXTRACTOR_PLUGIN_DIR` and `plugins/format_processors`. Processors may run on several decode
  workers after discovery. Keep processor instance state safe for concurrent calls and verify
  third-party processors before assuming parallel safety.
- [CLI Program](src/NeoXtractor.Cli/Program.cs) owns startup, arguments, error reporting, and
  dispatch. `BindictCommand` and `MeshCommand` handle those shared commands. `--game` selects plugin
  read options, `--config` can replace them, and explicit `--xor-key` and `--info-size` overrides
  apply last. Preserve existing arguments, output, exit codes, and dispatch semantics.

## Archive lifecycle and concurrency

[ArchiveFactory.cs](src/NeoXtractor.Core/Archives/ArchiveFactory.cs) defines `IArchiveReader` and
selects `NpkFile` for NXPK and EXPK, or `IdxWpkFile` for SKPW IDX with associated stores and
standalone FKPW WPK. IDX and standalone WPK use different indexing paths. `WpkOpenOptions` controls
counterpart merging, path restoration, and the game ID. `WpkStandalone.ScanIndices` currently reads
the whole file into memory to scan for embedded entries. Include a standalone WPK when measuring
open time or designing changes to archive memory use.

- Treat the index, decoded entry, cached metadata, and exported file as distinct stages. `LoadEntry`
  decodes and publishes into the reader cache. `DecodeEntry` produces an entry for `PublishEntry`.
  `ReleaseEntryData` frees byte arrays while preserving entry metadata. Check `DataReleased` when
  deciding whether to reload a payload. Dispose the reader when its session ends and finish using
  viewer and export buffers before releasing them.
- [ParallelEntryLoader](src/NeoXtractor.Core/Archives/ParallelEntryLoader.cs) uses a bounded queue
  and a single publisher. Workers decode entries. The calling thread publishes, invokes the progress
  callback, and releases data when `retainData` is false. Parallel completion order may differ from
  index order. Preserve one writer for cached entries and do not parallelize arbitrary calls to
  `LoadEntry`, which can seek a shared stream and mutate the cache.
- Respect `CanDecodeConcurrently`. NPK `HashMode == 3` uses a stateful ARC4 stream and disables
  parallel decoding. Keep those requests in index order. Keep cancellation and resource disposal
  coordinated with active workers. Validate synchronization for shared collections, handles, and
  decoders. Keep long IO, UI work, and callbacks outside shared locks.
- Use `SharedFile` for archive opens so sharing and retry behavior stays consistent. Validate
  package selection, offsets, size calculations, short reads, allocation bounds, and decompression
  limits. Preserve the distinction between missing and unreadable entries. A returned `NpkEntry` can
  carry an error flag or WPK `load_error` metadata, so a returned entry or nonzero byte count alone
  is an incomplete success check.
- Content processors can set `SourceData` and replace `Data`, for example when converting BXML.
  `GetExportData` and `GetExportFilename` own the export choice. The raw option selects the source
  preceding the format processor when available. Verify this stage before comparing results across
  implementations or claiming byte-for-byte parity.

### Desktop and CLI workflows

- `App` creates `MainWindow`. [MainWindow.axaml.cs](src/NeoXtractor.Gui/MainWindow.axaml.cs)
  currently coordinates the archive session, row state, selection, export, and unload.
  `MainWindowViewModel` has no observed startup or XAML binding in this tree. Verify its callers
  before changing its role. `PreviewPanel`, `ViewerBase`, and `ViewerRegistry` own viewer selection,
  presentation, and lifetime.
- `LoadArchiveAsync` opens the archive and runs the scan on background tasks. The GUI's scan
  requests `Math.Clamp(Environment.ProcessorCount - 1, 1, 8)` workers. It releases scanned payloads
  and reloads them for previews and export. Keep progress updates on the Avalonia dispatcher and
  tied to the active load. Preserve cancellation checks at load-phase boundaries and close viewers
  before the reader on unload.
- When Wwise mapping is enabled, the `wwise` archive's bank indexing and synthetic media expansion
  happen after the scan. Rebuild rows when expansion changes the index and preserve synthetic
  payloads that cannot be reloaded from disk.
- GUI batch export and CLI `extract` currently iterate entries serially. CLI `list` reads index
  metadata. Distinguish these paths from the GUI's parallel decode and suffix scan when changing or
  reporting throughput. For changes to the export path, review naming, destination sanitization,
  failure reporting, and raw versus processed output.

## Coding and documentation conventions

- Use conventional C# naming, `_camelCase` for private fields, and `Async` for async methods except
  framework event handlers. Keep nullable annotations and use the smallest API visibility needed.
  Check host and plugin callers before changing public contracts.
- Keep changes incremental. Reuse existing contracts, factories, and parsers. Use explicit
  dependencies and ownership rather than a new framework or global state. Use `using` or a clear
  disposal contract. Catch exceptions where the caller can recover or report a meaningful failure.
  Keep secrets and sensitive configuration out of logs and commits.
- Write comments and XML documentation in English. Explain format layout, invariants, lifetimes,
  compatibility branches, and non-obvious decisions. Omit comments that repeat the code. Document
  public Core APIs intended for hosts or plugins with useful summaries, parameters, results, and
  exception or ownership remarks as applicable. Use `inheritdoc` where the interface already defines
  the contract.
- Keep `TODO`, `FIXME`, and `HACK` notes concrete. Include the issue when available and explain the
  reason for any workaround and its removal condition. Preserve unresolved notes unless the change
  demonstrably resolves them.
- Preserve generated files and third-party notices. This includes
  `Core/Npk/Generated/EggPartyTables.g.cs`, `Core/Audio/Wwise/WemCodebooksAoTuV.cs`, the Identity V
  mapping data, and `licenses/`. Use the relevant source or generator for changes. Separate facts
  verified against samples from format hypotheses.

## Verification and submission

Run the checks appropriate to the area changed. Start with the solution build and CLI checks below.

```bash
dotnet build NeoXtractor.slnx -c Release
dotnet run --project src/NeoXtractor.Cli -c Release --no-build -- --help
dotnet run --project src/NeoXtractor.Cli -c Release --no-build -- selftest --vectors "/path/to/vectors.json"
```

`selftest` searches parent directories for `tests/vectors.json` when `--vectors` is omitted. The
vectors are external to ordinary source snapshots, and plugin vectors are read from the same
directory when present. Report a missing fixture as an unrun check. Use real samples and temporary
harnesses for compatibility checks. This repository keeps test projects, test cases, fixtures,
test-only scripts, and test-framework dependencies out of commits. Preserve the existing `selftest`
contract and keep temporary scripts and outputs outside the repository.

- For archive changes, validate the affected container and variants. Open IDX with its actual WPK
  companions, and include a standalone WPK where applicable. Check entry counts, failure metadata,
  decoded bytes or hashes, names, and exported formats. Cover cancellation, repeated opens, and
  handle lifetime when changing archive IO.
- For performance changes, use the same inputs, entry coverage, and output stage. Record the
  platform, runtime, effective concurrency, open and decode times, and explicit entry failures.
  State whether the measurement includes disk writes, UI work, or plugin format conversion.
- For GUI changes, build the desktop host and smoke-test the affected workflow on a relevant
  platform. The GUI reads `settings.json` relative to the working directory. Use a temporary working
  directory when smoke-testing settings and archive workflows. When the optional configs and UI
  assets cannot be found, check `PythonAssetsDir` in the GUI project and record the asset warning.
  Game plugin configs are discovered separately.
- For plugin and packaging changes, check discovery from the built or published host, the contents
  of `plugins/<Game>/`, and CLI startup without UI companions. Test the applicable runtime
  identifier when changing native assets or publish behavior.
- Before preparing a commit, review the staged diff for scope, dependency direction, archive and
  buffer ownership, public behavior, generated data, and licenses. Record the checks actually run,
  their results, and any platform or fixture limitations.
