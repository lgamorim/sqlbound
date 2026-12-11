# 9. Prepare discovers queries from a compilation of the project

## Status

Accepted

## Context

`prepare` and the analyzer must agree on which queries exist and on each one's command text,
or the analyzer reports SQLB101 for a query `prepare` never describes, and `prepare` prunes a
snapshot the analyzer still needs. The analyzer reads the compiler's view: the attribute bound
to SqlBound's type, and the constant value of its argument, in a compilation that has the
build's `#if` symbols and decodes files the way the compiler does.

`prepare` used to walk the project's `.cs` files as plain syntax, with no project and no
compilation. It disagreed with the analyzer in several ways: a command text held in a `const`
was skipped with a warning, a method under `#if` was dropped silently, any attribute named
`SqlQuery` was taken for SqlBound's, and a file saved in code page 1252 decoded differently. A
skipped query was then treated as gone, so its snapshot was pruned and `prepare` still exited 0.

Three ways to give `prepare` the compiler's view were weighed:

- **Syntax plus fail loudly:** keep reading files alone, fold constants within them, and fail
  on anything unreadable. Smallest, but a query under `#if` can only make `prepare` fail, and a
  `const` from another project stays out of reach.
- **MSBuildWorkspace:** load the project in process with Roslyn's workspace. Accurate, but adds
  `Microsoft.CodeAnalysis.Workspaces.MSBuild` and `Microsoft.Build.Locator`, and loads the SDK's
  MSBuild into the tool's own process, which is fragile across SDK versions.
- **A compilation from MSBuild's inputs:** ask MSBuild, out of process, for what it would hand
  the compiler, and build the compilation in the tool.

## Decision

`prepare` takes a project file (`--project` names a `.csproj`, or a directory holding exactly
one, and the project may not share its folder, and so its `.sqlbound/`, with another) and a
build configuration (`--configuration`, the project's own by default). For each target
framework it runs `dotnet msbuild` with `-getProperty`/`-getItem` (SDK 8 or later) to read the
`Compile` items, `DefineConstants`, `LangVersion`, `CodePage`, `AssemblyName`, signing key and
resolved references, after a restore and with the SDK's generated global usings. It builds a
Roslyn compilation from those, named and signed like the project so `InternalsVisibleTo` grants
it access, decodes each file as the compiler does, and reads every `[SqlQuery]`/`[SqlExecute]`
that binds to SqlBound's attributes, taking the command text from the attribute argument's
constant value. A query compiled for any target framework is prepared.

The project itself is not built, but resolving its references builds the projects it
references, as `dotnet build` would, so a constant declared in one is read as it now stands
rather than from an old assembly. Source generators do not run, so a constant a generator emits
cannot be read. A query discovery cannot read is an error that stops the run before anything is
written, never a skip.

Both sides turn CRLF into LF before keying a command text and comparing it with a snapshot, as
migration checksums already do (ADR 0006), so a Windows checkout and a Linux one share a
snapshot. Text with LF line endings keys exactly as before.

## Consequences

**Positive**

- `prepare` sees the same queries and command texts as the analyzer, `#if` and constants
  included, so a query the analyzer verifies always has a snapshot after `prepare`.
- No new package dependencies and no MSBuild inside the tool's process: the project's own SDK,
  picked by its `global.json`, does the evaluation.

**Negative / trade-offs**

- `prepare` needs a restorable project and the .NET 8 SDK or later, and costs a second or two
  of MSBuild evaluation per target framework, plus a build of any referenced project that is out
  of date, where reading files needed nothing.
- A command text from a constant that a source generator emits cannot be read; `prepare` stops
  with an error for such a query. Running the project's generators would lift this, at the cost
  of loading its analyzer assemblies into the tool.
- A `Compile` item that a build target adds while it runs is not among the items MSBuild
  reports, so a query in that file goes unseen and its snapshot is pruned without an error.
  Seeing it would mean running the project's build targets, close to building the project.
- A query under a configuration-specific `#if` (such as `#if !DEBUG`) is prepared only by a run
  with that configuration.
- The CLI's Roslyn package must track a current compiler so new C# syntax parses; unlike the
  generator, the tool is not loaded by an IDE and is free to.
