# Archetype — Library (shipped, reusable package)

For code consumed by other projects (NuGet packages, shared libraries).
Compose with the five core rules.

Structure (deltas from `core/architecture.md`)
- Unit tests under `test/<ProjectName>.UnitTests/`; integration tests that need
  a real dependency under `test/<ProjectName>.IntegrationTests/`.

Packaging & compatibility
- `dotnet pack` runs in CI from day one so packaging bugs surface early.
- The package **claims** a target framework (TFM) or an operating system
  when its maintainer has said the package supports it. "Supported" is
  always that claim, never Microsoft's support for a .NET release. Each
  packed project's `TargetFrameworks` lists exactly the claimed TFMs
  (e.g. `net10.0;net11.0`), and the CI job that runs the tests lists
  exactly the claimed operating systems.
- A TFM or an operating system is added to the claims or removed from
  them on the maintainer's instruction alone. Removing a TFM is a
  breaking change under the semantic-versioning rule below.
- CI runs the tests on every OS the package claims, against the build
  for each claimed TFM. Each test project targets every claimed TFM that
  names a runtime — every one but a `netstandard` TFM — so `dotnet test`
  runs that TFM's build on its own runtime.
- A `netstandard` TFM names no runtime, so its build is tested on a
  **test TFM**: one the maintainer names for it, which each test project
  targets besides. A test TFM meets two conditions. The package does not
  claim it. And for it the test project's reference to the packed
  project resolves to that `netstandard` build, with no
  `SetTargetFramework` on the reference: under the test TFM, the test
  project's `obj/project.assets.json` then gives that .NET Standard
  version as the packed project's `framework`. A reference resolves to
  the nearest compatible build: a package claiming
  `netstandard2.1;net11.0` gives a `net10.0` test project its
  `netstandard2.1` build, and one claiming `netstandard2.1;net10.0`
  gives a `net11.0` test project its `net10.0` build. A change that
  adds or removes a claimed TFM asks the maintainer first when it would
  leave a claimed `netstandard` TFM with no test TFM named for it, or
  with a named one that fails a condition.
- A .NET Framework TFM (`net48`) or a TFM with an operating-system
  suffix (`net10.0-windows`) is the exception to testing on every
  claimed OS, whether it is a claimed TFM or a test TFM: CI runs the
  tests that target it on the claimed operating systems the maintainer
  names for it, and on no other. A change that would make such a TFM a
  claimed TFM or a test TFM, or would add or remove an operating
  system while the package has such a TFM, first asks the maintainer
  which those are.
- A claimed TFM stays when its .NET release goes out of support, and so
  does a test TFM. When the SDK, a package, or a tool reports, as an
  error or a warning, that such a TFM is out of support, or that it
  does not support that TFM or is not compatible with it, the change
  asks the maintainer what to do. On its own it never removes the TFM
  from a project, turns the diagnostic off, or changes the version of
  the package or the tool.
- Core abstracts time behind `TimeProvider`, which `net8.0` and every
  later `net` TFM include and no other TFM does. A packed project that
  uses it and claims `netstandard2.0` or `netstandard2.1` references the
  `Microsoft.Bcl.TimeProvider` package in an `ItemGroup` conditioned on
  those TFMs, and on no other. Where it claims any other TFM without
  `TimeProvider`, a change that would use `TimeProvider` in that TFM's
  build first asks the maintainer where the build gets it.
- The public API is a contract: follow semantic versioning, keep XML docs
  complete (they ship in the package), and treat any breaking change as a
  deliberate, documented major bump.

Testing
- Cover the public surface directly; internal helpers are tested through it,
  not around it.
