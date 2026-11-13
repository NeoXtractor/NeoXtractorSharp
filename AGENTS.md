# NeoXtractorNet — AI Engineering and Documentation Standards

> This file defines repository-wide constraints for AI coding agents.
> Read and follow it before modifying any source file. These rules
> describe the current repository and its intended incremental
> evolution. They do not authorize a one-time rewrite or large-scale
> code migration.

## 0. Non-Negotiable Principles

1.  **Understand before changing.** Before editing a file, inspect the
    target code, its direct callers, related data models, configuration,
    and existing validation entry points and documented reproduction steps.
2.  **Preserve behavior and compatibility.** Parsing results, exported
    files, path recovery, decryption/decompression behavior, CLI
    arguments, exit codes, and GUI workflows are compatibility
    contracts.
3.  **Default to no comments.** Add a comment only when it communicates
    information that cannot be clearly expressed by the code itself.
4.  **Refactor incrementally.** Keep each change focused on one
    responsibility or problem. Do not move, rename, or rewrite unrelated
    files under the pretext of architectural cleanup.
5.  **Use evidence, not assumptions.** Never invent file-format details,
    algorithms, thread-safety guarantees, performance claims, or
    compatibility behavior based only on names or guesses.
6.  **Protect generated data and third-party licenses.** Maintain
    generated files, lookup tables, and license notices according to
    their sources.
7.  **A scan finding is not permission to edit.** When code appears
    unused, duplicated, or suspicious, report the evidence and risk
    before deciding whether to change it.

------------------------------------------------------------------------

## 1. Repository Baseline

### 1.1 Projects

The current solution is `NeoXtractor.slnx` and contains three projects:

| Project                | Responsibility                                                                                                     | Dependency direction          |
|------------------------|--------------------------------------------------------------------------------------------------------------------|-------------------------------|
| `src/NeoXtractor.Core` | Archive access, format parsing, decryption/decompression, resource conversion, indexing, and shared infrastructure | Must not depend on GUI or CLI |
| `src/NeoXtractor.Cli`  | Command-line entry point, argument handling, command dispatch, and batch workflows                                 | `CLI -> Core`                 |
| `src/NeoXtractor.Gui`  | Avalonia desktop UI, viewers, settings, themes, and user interaction                                               | `GUI -> Core`                 |

The current projects use `net11.0`, `LangVersion=latest`, Nullable
Reference Types, and Implicit Usings. The GUI uses Avalonia and includes
desktop/media dependencies such as OpenGL and LibVLC. Core uses
libraries for texture decoding, LZ4, Pfim, Zstandard, and hashing.

Before changing the target framework, language version, or core
dependency versions, verify compatibility, deployment environments, and
user requirements. Do not perform unrelated upgrades.

### 1.2 Existing Core Domains

The following table describes the current directory responsibilities.
Prefer the matching domain when adding code. Do not create vague
directories such as `Common`, `Misc`, or `Helpers2`.

| Directory         | Responsibility                                                                     |
|-------------------|------------------------------------------------------------------------------------|
| `Archives/`       | Cross-format archive abstractions, archive factory, and open options               |
| `Npk/`            | NXPK/NPK/EXPK structures, indexes, reading, detection, and decryption              |
| `Wpk/`            | IDX/WPK reading, path resolution, payload handling, and decryption                 |
| `Audio/Wwise/`    | WEM/BNK reading and audio data conversion                                          |
| `Images/`         | Texture data, block decoding, and image encoding                                   |
| `Mesh/`           | Shared mesh model, mesh parsing, and format import/export                          |
| `Cocos/`          | CSB/FlatBuffer parsing, resource parsing, and runtime data                         |
| `Bindict/`        | Bindict/PYC structure parsing                                                      |
| `XmlConverter/`   | Conversion between custom binary structures and XML                                |
| `Video/NewBasis/` | NBS, IVF, MKV, and related processing                                              |
| `Id5Mapping/`     | Path-hash indexes, path recovery, and Wwise event indexes                          |
| `Formats/`        | Special-format processor registration, processing pipeline, and plugin loading     |
| `Hashing/`        | Hash algorithm implementations                                                     |
| `Infrastructure/` | Cross-domain infrastructure such as binary readers, logging, and build information |

Root-level files such as `Config.cs` and `Utils.cs` should contain only
genuinely cross-domain functionality with clear responsibilities. Put
new feature code in its specific domain directory whenever possible.

### 1.3 Important Existing Boundaries

- `Archives/IArchiveReader` is the common archive-reading boundary used
  by GUI and CLI.
- `ArchiveFactory` selects NPK/EXPK or IDX/WPK implementations based on
  archive identification.
- `NpkFile` and `IdxWpkFile` are concrete archive implementations.
  Callers should prefer `IArchiveReader` instead of spreading
  format-specific checks.
- `Formats/FormatProcessor` and `FormatPluginLoader` define the
  special-format processing and plugin-loading boundary.
- GUI `ViewerBase` and `ViewerRegistry` manage file viewers.
- CLI already has separate command classes: `BindictCommand`,
  `MeshCommand`, `PathIndexCommand`, and `WwiseIndexCommand`. New
  commands should follow this pattern.

### 1.4 Static Scan Observations

The following observations come from the source snapshot provided for
review. They are not runtime verification results:

- The snapshot contains 3 projects, 136 C# files, approximately 42,317
  lines of C# source, and approximately 1,070 lines of XML documentation
  comments.
- `NeoXtractor.Cli/Program.cs` is approximately 1,103 lines and still
  contains substantial command implementation and self-test logic.
- `NeoXtractor.Gui/MainWindow.axaml.cs` is approximately 1,201 lines and
  handles several responsibilities, including window events, archive
  operations, filtering, exporting, viewer lifecycle, and progress
  coordination.
- No external references to `NeoXtractor.Gui/MainWindowViewModel.cs`
  were found in the C# and XAML files in this snapshot. It may be an
  unused implementation or migration remnant. **Do not delete, merge, or
  treat it as the active main-window architecture without confirming its
  intended role.**
- No standalone test project, repository-level `.editorconfig`,
  `Directory.Build.props`, `README.md`, or `docs/` directory was found
  in the supplied archive.
- The CLI `selftest` command is an existing built-in
  reference-vector/conversion validation command. Preserve its current
  behavior and continue using it during refactoring. Do not add new test
  cases to it unless explicitly requested.
- `WemCodebooksAoTuV.cs` and `Npk/Generated/EggPartyTables.g.cs` contain
  generated data or generated-code markers. Maintain them through their
  generation sources.
- `WemVorbis.cs` contains `// HACK: don't know what to do here`. Treat
  this as an unresolved implementation note that needs investigation; do
  not silently rewrite it as a confirmed technical explanation.

The architectural recommendations in this document describe a target
direction. The scan does not prove that every internal implementation
already conforms to these boundaries.

------------------------------------------------------------------------

## 2. Target Architecture and Dependency Rules

### 2.1 Prefer an Incrementally Modular Monolith

The current three-project structure is a reasonable starting point.
**Keep the three projects by default. Do not immediately split the
solution into many class libraries merely to make the architecture look
more layered.**

Required dependency direction:

``` text
                  ┌─────────────────────┐
                  │   NeoXtractor.Gui   │
                  │ Avalonia / Viewers  │
                  └──────────┬──────────┘
                             │
                             ▼
┌─────────────────────┐  ┌─────────────────────┐
│  NeoXtractor.Cli    │─▶│   NeoXtractor.Core  │
│ Commands / Console  │  │ Parsing / Decoding  │
└─────────────────────┘  │ Archive / Indexing  │
                         └─────────────────────┘
```

Rules:

- `Core` must never reference `Gui` or `Cli`.
- `Core` must not reference Avalonia, window controls, command-line UI,
  or desktop lifecycle types.
- `Gui` and `Cli` may depend on `Core`, but Core must not depend on
  either host.
- Do not pass GUI state, control instances, dialogs, file pickers, or UI
  dispatchers into Core.
- Core must expose host-independent models, interfaces, results, and
  exceptions.
- Do not introduce circular or cross-layer dependencies merely to reuse
  a small helper.

Consider adding `NeoXtractor.Application` only if CLI and GUI develop
substantial duplicated use-case orchestration, or if Core starts
accumulating host-level workflows. Do not create this project before
there is a concrete need.

### 2.2 Core Internal Module Rules

- Keep archive-format details in their domain directories, such as
  `Npk/` and `Wpk/`.
- `Archives/` should contain cross-format abstractions, factories, and
  open options. Do not move all parsing implementations into it.
- `Infrastructure/` is for genuinely cross-domain infrastructure. Do not
  place business algorithms, format parsers, or resource converters
  there.
- `Hashing/` contains reusable hash algorithms; it does not own
  path-recovery workflows.
- `Id5Mapping/` owns hash/index-based mapping and recovery workflows and
  must not depend on GUI.
- `Formats/` owns format-processor contracts, registration, and plugin
  loading. Concrete format parsing belongs in the appropriate domain.
- `Mesh/` parsers should produce a shared mesh data model. Exporters
  should consume that model rather than independently re-parsing source
  formats.
- `Images/`, `Audio/`, and `Video/` own their respective media
  processing and must not depend on viewers.
- For new cross-module interactions, prefer explicit interfaces and data
  contracts over hidden dependencies through global static state.

### 2.3 GUI Target Responsibilities

Evolve the GUI incrementally toward a
`View / ViewModel / GUI Services / Viewers` organization:

| Area                                | Responsibility                                                                       |
|-------------------------------------|--------------------------------------------------------------------------------------|
| `Views/` and `*.axaml`              | Layout, control presentation, and minimal UI event forwarding                        |
| `ViewModels/` (introduce gradually) | UI state, commands, bindable properties, and presentation-state transitions          |
| `Services/` (introduce gradually)   | GUI-side use-case coordination, file selection, dialogs, and viewer-window lifecycle |
| `Viewers/`                          | Visualization and interaction for individual resource types                          |
| `Settings/` and `Theme/`            | Settings persistence, configuration management, and themes                           |

`MainWindow.axaml.cs` is currently large. Responsibilities that may be
extracted incrementally include:

- Archive session and lifecycle coordination;
- Export workflows and progress reporting;
- Viewer creation, reuse, and closing;
- Wwise index/path-mapping UI coordination;
- Filtering and list presentation state.

Before extracting a responsibility, define state ownership, thread
boundaries, and resource-disposal responsibilities. Do not split classes
mechanically just to reduce line counts.

No external references to `MainWindowViewModel.cs` were found in the
supplied snapshot. Confirm whether it is planned for use, left over from
a migration, or safe to remove before modifying it. Do not assume it
currently owns the main window.

### 2.4 CLI Target Responsibilities

- `Program.cs` owns application startup, global argument/logging setup,
  top-level exception handling, and command dispatch.
- Put concrete command implementations in separate command classes,
  following the existing `*Command.cs` pattern.
- Command classes own argument validation, Core use-case invocation, and
  CLI output.
- File-format parsing, decryption, and resource conversion must remain
  in Core; do not duplicate these implementations in CLI.
- Do not change existing command names, options, exit codes, or output
  semantics unless the task explicitly requires it.

### 2.5 Archive and Large-File Processing Boundaries

This project handles large archives and resource files. Treat the
following as important architectural constraints:

- Distinguish index metadata, raw payloads, decoded results, and
  exported results.
- Define ownership and disposal timing for every `Stream`, archive
  reader, cache entry, and large array.
- Prefer on-demand loading, streaming, and bounded caches. Do not copy
  an entire archive or retain all entries in memory without a clear
  reason.
- When `byte[]` is necessary, check size limits, integer overflow,
  repeated allocations, and large-object-heap pressure.
- Every cache must have an explicit lifetime, invalidation policy, and
  concurrency strategy.
- Do not perform long-running file reads, decryption, decompression, or
  model conversion on the UI thread.
- Long-running operations should consider cancellation, progress
  reporting, exception propagation, and UI-thread switching.
- Do not release data while a viewer or export operation may still be
  using it.
- Validate file paths, index offsets, data lengths, compressed lengths,
  and decompression limits.

### 2.6 Format Parsing and Compatibility

When working with NPK/EXPK, IDX/WPK, WEM/BNK, CSB, Mesh, textures, NBS,
and other formats:

- Base implementation decisions on actual byte layouts, verified
  samples, reference implementations, or verified reference samples.
- Make endianness, field width, signedness, offset base, alignment, and
  length units explicit.
- Validate input lengths, offset arithmetic, and allocation sizes.
  Prevent integer overflow and out-of-range reads.
- Mark unknown fields as unknown. Never document a guess as a confirmed
  fact.
- For unknown versions or unsupported variants, return a clear error or
  use a conservative fallback. Never silently corrupt input data.
- Document the trigger and reason for compatibility branches. When
  verified samples are available, describe a reproducible manual
  regression check. Do not add committed test code or fixtures.
- Do not remove apparently duplicated compatibility branches as cleanup
  unless there is evidence that they are no longer needed.

------------------------------------------------------------------------

## 3. C# Coding Conventions

### 3.1 General Style

- Use `PascalCase` for types, methods, properties, events, and public
  constants.
- Use `camelCase` for local variables and parameters.
- Use `_camelCase` for private fields.
- End asynchronous methods with `Async`, except where a framework
  requires an event-handler signature.
- Prefer clear, descriptive names over ambiguous abbreviations.
- Keep Nullable Reference Types enabled. Do not hide nullability
  problems by overusing the null-forgiving operator (`!`).
- Prefer explicit constructor injection for dependencies. Do not
  introduce a new dependency-injection framework for a trivial service.
- Dispose resources through `using`, `await using`, or an explicit
  ownership contract.
- Do not swallow exceptions. Catch exceptions only when recovery,
  skipping, or graceful degradation is genuinely possible, and preserve
  useful context.
- Never log secrets, tokens, or sensitive configuration values.

### 3.2 API Visibility

- Prefer the least permissive visibility: use `private` where possible
  and `internal` rather than expanding an API to `public`.
- Treat public Core types and members as potential external contracts.
  Before changing signatures, inspect CLI, GUI, plugin, and other
  callers.
- Do not expand visibility merely to make tests access implementation
  details. Prefer testing public behavior; consider `InternalsVisibleTo`
  only when justified.
- Public models must not depend on Avalonia or CLI-specific types.

### 3.3 Concurrency and UI

- Make the read/write threads and synchronization strategy for shared
  state explicit.
- Do not assume `List<T>`, `Dictionary<TKey,TValue>`, or ordinary arrays
  are safe for concurrent writes.
- Do not perform long-running I/O, callbacks, or UI operations while
  holding locks.
- Avoid unnecessary `Task.Run`. Schedule CPU-bound work or blocking I/O
  according to the actual workload.
- Use `async void` only for framework-required UI event handlers. Other
  asynchronous APIs should return `Task` or `Task<T>`.
- Access UI controls only from the UI thread.
- Use Avalonia's dispatcher/scheduling mechanism when background tasks
  update the UI.
- Long-running operations should support cancellation or clearly
  document why cancellation is not possible.

------------------------------------------------------------------------

## 4. Comment and Documentation Standards

### 4.1 Default Rule: Do Not Add Comments

A comment must provide information that the code itself does not clearly
express. A comment is worth keeping when it answers at least one of
these questions:

- **WHY:** Why must this be implemented this way?
- **CONTRACT:** What must callers provide, and what does the method
  guarantee?
- **INVARIANT:** What state, ordering, or range must always remain
  valid?
- **FORMAT:** What does a binary-format field, offset, bit, or special
  layout mean?
- **COMPATIBILITY:** Which verified version or variant requires this
  special handling?
- **CONCURRENCY:** What are the thread-safety boundaries, lock scope, or
  memory-visibility requirements?
- **OWNERSHIP:** Who must dispose a stream, handle, cache, or buffer?
- **TRADE-OFF:** What limitation or compromise is introduced by a
  performance optimization?

If a comment merely translates the next line of code into natural
language, remove it.

### 4.2 Prohibited Low-Value Comments

Do not add comments like these:

``` csharp
// Get the number of files.
var count = files.Count;

// Iterate over all entries.
foreach (var entry in entries)
{
    // Process the entry.
    Process(entry);
}

// Initialize the list.
var items = new List<string>();

// Call the read method.
var data = ReadFile(path);
```

Also prohibited:

- A comment for every line of code;
- XML summaries that only repeat the member name or restate it without
  adding information;
- Vague statements such as "process here", "perform related logic", or
  "optimize performance";
- Unsupported claims about algorithms, complexity, performance
  improvements, or thread safety;
- Decorative section headers or separators added merely to increase
  comment volume;
- Comments that describe behavior that is no longer implemented;
- Commented-out legacy code. Git history is responsible for preserving
  old code;
- TODO/FIXME/HACK/XXX markers without a concrete reason.

**Do not automatically delete every short comment.** In complex parsers,
concise comments that identify protocol phases, explain field layouts,
or mark important state transitions may be valuable.

### 4.3 Examples of Useful Comments

``` csharp
// The index stores offsets relative to the payload section, not the file start.
// Keep this base offset when resolving each entry.
var absoluteOffset = payloadStart + entry.RelativeOffset;
```

``` csharp
// Release decoded payloads after indexing. Viewers reload them on demand;
// retaining all payloads can keep multi-gigabyte archives in memory.
archive.ReleaseEntryData(index);
```

``` csharp
/// <summary>
/// Opens an archive and returns a format-independent reader.
/// </summary>
/// <remarks>
/// The caller owns the returned reader and must dispose it.
/// </remarks>
public static IArchiveReader Open(string path)
{
    // ...
}
```

These examples demonstrate the expected style only. Actual comments must
be supported by the implementation and verified facts.

### 4.4 XML Documentation Rules

Use C# XML Documentation for public APIs in Core that are intended for
host or plugin use:

- Public types: use `<summary>`.
- Public methods and constructors: use `<summary>`; document meaningful
  parameters with `<param>`; document non-`void` results with
  `<returns>`.
- Document public exception contracts with `<exception>` when useful.
- Use `<remarks>` for thread safety, ownership, lifecycle, side effects,
  limitations, and important compatibility behavior.
- When an interface or base class already fully documents the contract,
  implementations may use `/// <inheritdoc />` to avoid duplication.
- Document properties and enum members when their business meaning is
  not obvious. Public members that are easy to misuse must be explained.
- Do not force XML documentation onto trivial private methods.
- A summary must not merely repeat an identifier or turn a method name
  into an empty sentence.
- Documentation must describe current behavior, not planned behavior.

Example:

``` csharp
/// <summary>
/// Opens an entry from the archive.
/// </summary>
/// <param name="index">Zero-based entry index.</param>
/// <returns>
/// The decoded entry. The returned data remains owned by the archive reader.
/// </returns>
/// <exception cref="ArgumentOutOfRangeException">
/// The index is outside the archive entry range.
/// </exception>
public NpkEntry LoadEntry(int index)
{
    // ...
}
```

Do not mechanically write "the path" or "the index" for every parameter.
Documentation should add meaningful constraints such as path format,
index range, or ownership when the type and name are not sufficient.

### 4.5 Inline Comments and Format Notes

- Place comments next to the code they explain.
- Use concise, complete, technically accurate English sentences,
  consistent with the source's English-first comment style.
- Use English for source-code comments and XML documentation.
  Developer-facing Markdown documents may use another language, but keep
  each document internally consistent.
- When explaining bit fields, offsets, and constants, include units,
  bases, or sources whenever possible.
- Algorithm notes should state important preconditions. Include
  time/space complexity only when meaningful and supported.
- Explain non-obvious branches, not obvious control flow.
- Use phase comments only when they genuinely help navigate a long
  parsing pipeline. Do not turn every statement into a section heading.

### 4.6 TODO / FIXME / HACK Management

Prefer tracking work in the issue tracker. Keep source comments only
when local context is necessary.

Recommended format:

``` csharp
// TODO(#123): Add support for the verified version-2 header layout.
// FIXME(#156): Prevent concurrent mutation of the shared index.
// HACK(#178): Keep the legacy fallback until old archive fixtures are retired.
```

Requirements:

- State the concrete missing behavior, defect, or temporary reason.
- Link an issue number when one exists.
- A `HACK` must explain why the current workaround is necessary and what
  condition allows it to be removed.
- Do not add vague markers such as `TODO: optimize later` or
  `FIXME: this is broken`.
- When modifying code, check whether nearby TODO/FIXME comments are
  still valid.
- Do not silently remove unresolved markers. Verify that the issue is
  fixed and mention the resolution in the change summary.

### 4.7 Generated Files and Third-Party Code

- `Npk/Generated/EggPartyTables.g.cs`: follow the generation
  instructions in the file header. Do not manually edit generated
  tables.
- `Audio/Wwise/WemCodebooksAoTuV.cs`: contains generated codebook data
  and third-party license information. Do not casually reorder, rewrite,
  or remove its license notice.
- Apply the same source-protection rules to other files marked
  `<auto-generated>`, generator output, or third-party content.
- When generated output must change, update the generator/source first
  and regenerate the file.
- Never remove, shorten, or rewrite copyright notices or license text.

### 4.8 Comment Review Checklist

After each code change, review only comments in the changed code and
directly affected areas:

1.  Does this comment provide additional information?
2.  Can the same information be read directly from the code?
3.  Is the statement supported by source code, a specification, a test
    vector, or a verified sample?
4.  Does the modified implementation still satisfy the comment?
5.  Are ownership, boundary conditions, or compatibility changes
    missing?
6.  Would this information belong in XML documentation, an ADR, or a
    format document instead?
7.  Can the comment be removed without making the code harder to
    understand?

Do not bulk-edit unrelated comments or use repository-wide comment count
as a quality metric.

------------------------------------------------------------------------

## 5. Mandatory AI Change Workflow

### Before Editing

1.  Read this file and relevant documentation in the target directory.
2.  Inspect the target class, direct callers, related data models, and
    configuration.
3.  Search for interface implementations, call sites, and affected
    public APIs.
4.  Identify generated files, third-party code, and license constraints.
5.  Define the behavior boundary and compatibility risks of the proposed
    change.
6.  If the intent of the existing implementation is unclear, report the
    uncertainty instead of rewriting it based on a guess.

### While Editing

1.  Preserve the existing project layers and dependency direction.
2.  Reuse existing abstractions. Do not duplicate parsing, decryption,
    caching, or path-recovery logic.
3.  Decide whether a comment is necessary before adding it.
4.  Update affected documentation and comments when behavior changes.
5.  Do not swallow exceptions or hide data corruption behind broad catch
    blocks.
6.  Do not make unrelated formatting, naming, comment, or file-layout
    changes.
7.  Do not put unverified assumptions into comments, XML documentation,
    or architecture documents.

### After Editing

1.  Review the complete diff, especially new comments and public APIs.
2.  Remove redundant, vague, outdated, or unsupported comments.
3.  Check resource disposal, cache lifetime, concurrent access, and
    UI-thread boundaries.
4.  Run builds, self-tests, and tests appropriate to the change.
5.  Report the commands actually executed and their results. Explicitly
    identify checks that were not run.
6.  Summarize behavior changes, compatibility risks, unresolved issues,
    and new TODOs.
7.  Never claim that code was validated unless the relevant build,
    existing validation command, or manual check was actually executed.

------------------------------------------------------------------------

## 6. Validation Policy — No Test Code in the Repository

**Do not add or commit test projects, unit tests, integration tests, test
cases, test fixtures, test-only scripts, or test-framework dependencies.**
The repository should remain focused on the application and production
codebase.

This is an explicit project constraint, not a temporary backlog item.
Do not propose creating a `tests/` directory or a dedicated test project
unless the repository owner explicitly changes this policy.

Validation must use the following approaches:

- Build the solution and relevant projects.
- Run existing application validation commands, including the current
  CLI `selftest` command where applicable. Preserve its existing behavior,
  but do not expand it with new test cases unless explicitly requested.
- Perform focused manual smoke checks for the changed workflow.
- Use existing real-world or user-provided sample files when available.
  Do not commit sample archives, fixtures, or expected-output files for
  testing.
- If temporary scripts or test harnesses are necessary during development,
  keep them outside the repository and do not include them in commits.
- For binary output, inspect relevant lengths, headers, offsets, hashes,
  or structural properties using temporary tools or manual verification.
- Document reproducible manual verification steps in the change summary
  when useful; do not turn them into committed test code.

Suggested validation commands:

```bash
dotnet build NeoXtractor.slnx -c Release
dotnet run --project src/NeoXtractor.Cli -- selftest
```

If a change affects GUI behavior, also perform a GUI build and manual
validation on the relevant platform. If a platform or workflow cannot be
validated, state that limitation explicitly.

Do not add test-framework packages or test-only project references.
Quality gates should focus on successful builds, existing validation
commands, static analysis, documentation checks, and review of the actual
diff. Consider introducing `.editorconfig`, `Directory.Build.props`,
Roslyn analyzers, and XML documentation warnings in stages. Define the
rules and existing-code baseline first. Do not enable a large set of
warnings all at once and mix the entire historical backlog into a feature
change.

------------------------------------------------------------------------

## 7. Recommended Documentation Layout

When adding documentation, prefer the following layout instead of
putting all design explanations into source comments:

``` text
docs/
├── architecture/
│   ├── overview.md
│   ├── module-boundaries.md
│   ├── archive-lifecycle.md
│   └── threading-and-memory.md
├── decisions/
│   ├── ADR-0001-archive-reader-boundary.md
│   └── ADR-0002-entry-cache-lifecycle.md
├── formats/
│   ├── npk-expk.md
│   ├── idx-wpk.md
│   ├── wwise-wem-bnk.md
│   └── mesh.md
└── development/
    ├── build-and-test.md
    └── coding-and-documentation.md
```

### Architecture Decision Records (ADRs)

Use ADRs for design decisions with cross-module or long-term impact.
Each ADR should record:

- **Context:** Background, problem, and constraints;
- **Decision:** The selected approach;
- **Alternatives:** Other approaches considered;
- **Consequences:** Benefits, costs, and risks;
- **Revisit conditions:** Conditions under which the decision should be
  reconsidered.

An ADR records why a design was selected. A source comment records a
non-obvious constraint in the current implementation. They are not
substitutes for each other.

Format-research documents must distinguish between:

- Verified facts;
- Information from public references or reference implementations;
- Hypotheses inferred from samples;
- Unresolved questions.

Never label an inference as a confirmed format specification.

------------------------------------------------------------------------

## 8. Suggested Refactoring Priorities

The following are potential future directions, not requirements to
complete everything at once.

### P0: Establish Safety Boundaries

- Preserve the `Core <- GUI/CLI` dependency direction.
- Confirm the purpose and status of `MainWindowViewModel.cs`.
- Define the lifecycle of archive readers, streams, entry caches, and
  large arrays.
- Document how to run the existing `selftest` reproducibly.

### P1: Reduce Host Entry-Point Complexity

- Gradually move remaining command implementations out of
  `CLI/Program.cs` into separate command classes.
- Gradually extract independently scoped coordination logic from
  `GUI/MainWindow.axaml.cs` into GUI services.
- Clarify the responsibilities of Views, ViewModels, and Viewers. Do not
  let GUI code take ownership of low-level format parsing.

### P2: Establish Lightweight Regression Verification

- Keep validation lightweight: use solution builds, the existing CLI
  `selftest`, and focused manual smoke checks.
- Do not create test projects, test classes, test fixtures, or test-only
  scripts in the repository.
- Keep any temporary validation harness outside the repository and
  exclude it from commits.
- Record important manual verification steps in the change summary when
  they help future maintainers.

### P3: Automate Quality Governance

- Introduce `.editorconfig` and shared build properties.
- Enable appropriate Roslyn and StyleCop rules.
- Gradually enable XML documentation checks for public Core APIs.
- In Pull Requests, focus on newly introduced issues instead of blocking
  development on the entire historical backlog.
- Use AI semantic review for added or modified comments, but never treat
  AI review as a replacement for compilation, tests, or human
  verification.

------------------------------------------------------------------------

## 9. Pull Request / Task Completion Checklist

Before submitting code, verify each applicable item:

- [ ] The change respects existing project layers and introduces no
  reverse dependency.
- [ ] No unnecessary project, abstraction, or large-scale file migration
  was introduced.
- [ ] Public API behavior, visibility, and compatibility were reviewed.
- [ ] Binary parsing includes boundary validation and avoids obvious
  offset/length overflow risks.
- [ ] Ownership and disposal responsibilities for streams, caches,
  handles, and large arrays are clear.
- [ ] Background work does not block the UI thread.
- [ ] New comments explain reasons, contracts, constraints, or formats
  rather than restating code.
- [ ] No vague TODO, FIXME, or HACK markers were added.
- [ ] Affected existing comments and documentation were updated.
- [ ] Generated files and third-party licenses were not modified
  incorrectly.
- [ ] Applicable builds, existing validation commands, and manual smoke
  checks were run; skipped checks are explicitly identified.
- [ ] No test projects, test cases, fixtures, or test-only scripts were
  added to the repository.
- [ ] The final summary lists changes, verification results, and
  unresolved risks.

**Final quality standard:** Code expresses behavior. Types and
interfaces express contracts. Comments explain implicit knowledge.
Architecture documents record cross-module design decisions. Do not use
comments as a substitute for clear code, and do not let AI use large
amounts of prose to conceal an unclear implementation.
