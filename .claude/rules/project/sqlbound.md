# SqlBound — project-specific rules

Rules that apply only to this repository, on top of the shared set: the
modules of the `library-team` profile plus the
`workflow-agent-review-team` overlay. Shared modules under `core/`,
`archetype/`, and `overlays/` are copied verbatim from the `claude-rules`
repo and must stay identical to their source so `tools/sync.ps1 -Check`
audits cleanly — never edit them here. The set is a composition, so no
profile manifest is copied; `.claude/rules/.sync-source` records it.
Re-sync with `-Profile library-team -Add workflow-agent-review-team`: the
flags describe the whole set, and a sync that leaves `-Add` out deletes
the overlay. Sqlbound-specific conventions land in this file; corrections
to a shared rule go upstream to `claude-rules` first and are then
re-synced.

## Design constraints

Deliberate decisions, not suggestions.

- Dapper coexistence is a hard requirement: both libraries coexist cleanly in
  the same project, on the same `DbConnection` and `DbTransaction`, with zero
  conflict. Concretely:
  - Build on `System.Data.Common` primitives; never own or wrap connections.
  - Define no extension method on `IDbConnection`/`DbConnection` named
    `Query*`, `Execute*`, or `ExecuteScalar*` — those are Dapper's and cause
    ambiguity errors when both namespaces are imported. Use generated static
    partial methods (the primary API), or distinct verbs (`RunAsync`,
    `FetchScalarAsync`) on the instance-based `SqlSession` for the dynamic
    surface.
  - No global static configuration state (Dapper's `SqlMapper` pattern):
    conversions are resolved at compile time by the generator.
  - SqlBound targets static, build-time-known queries; Dapper remains the tool
    for runtime-composed SQL. Do not add features that chase Dapper's niche.
- Code the source generator emits is straight-line `DbDataReader` code
  (`GetInt32`, `IsDBNull`, …): no reflection and no IL emit, so it stays
  Native AOT and trimming compatible.
- Database round-trips (prepare/describe against `SQLBOUND_DATABASE_URL`)
  happen only in the prepare step — never inside the Roslyn analyzer, which
  validates only against the committed JSON snapshots in `.sqlbound/`.
  `docs/adr/0001-verification-split.md` records this split.
- Diagnostic IDs use the `SQLB###` prefix.
- `SqlBound`, the runtime core, is dependency-free.
- `SqlBound.Generators` is never a runtime dependency.

## Workflow — milestones, phases, versioning

- For each milestone, draft a plan first and present it to the user; execution
  starts only after the user approves the plan.
- Milestones (M1–M16) are used to track the progress of the project. All
  milestone work happens on a `feature/M<number>-<desc>`-prefixed branch.
- Versioning follows semantic versioning: each phase gets its own version line
  (Phase 1 → `0.1.x`, Phase 2 → `0.2.x`, …; Phase 6 ships `1.0.0`).
- Tag the default branch with an annotated tag (e.g.,
  `git tag -a v0.1.0 -m "..."`) when a phase completes and for each release
  candidate cut along the way, then push the tag to GitHub for reference.
- `PackageVersion` in `Directory.Build.props` carries a prerelease suffix
  while a phase is in flight: `X.Y.Z-preview.N` during development, and
  `X.Y.Z-rc.N` once the phase is tracking a stable release. Closing the phase
  drops the suffix to the clean `X.Y.Z` in the same commit that gets tagged.
  Every tag — release candidates included — is cut on a commit whose
  `PackageVersion` matches the tag name minus the leading `v`, so a tag always
  names its package version exactly. The next phase opens at the version the
  roadmap assigns it, not at a mechanical bump of the previous minor.
- A release candidate does not close its phase: `PackageVersion` moves to
  `X.Y.Z-rc.N`, `CHANGELOG.md` gets its own `## [X.Y.Z-rc.N]` entry, and the
  candidate is published to nuget.org as a prerelease so it can be validated
  by real consumers (NuGet offers prereleases only to those who opt in).
  Further candidates bump `N`; the clean `X.Y.Z` and its `vX.Y.Z` tag at GA
  are what close the phase and its milestone.
- Each phase has one matching GitHub milestone (titled
  `Phase N — <Name> (<major>.<minor>.x)`), not one per M-number; every PR
  merged while the phase is in flight — M-number work and chores alike — is
  associated with the phase's milestone on creation (retroactively if one
  slips through), so the milestone reads as the complete record of what the
  phase ships. The milestone is closed when the phase's final PR merges. The
  milestone's description lists each composing M-number with its own
  description as a bullet, so the phase-level summary and the per-milestone
  detail both stay visible in one place.

## Testing

- Generator output is snapshot-tested with the Roslyn testing SDK.
- Benchmarks compare against Dapper and raw ADO.NET (the `bench/` layout and
  CI policy come from the shared benchmarks overlay).
- No project under `test/` sets a target framework of its own: each inherits
  `TargetFrameworks` from the root `Directory.Build.props`, so unit tests,
  integration tests, and `SqlBound.AotSmokeTest` all run against the build
  for every claimed TFM and follow the claims when the maintainer changes
  them. CI installs the runtime of each claimed TFM beside the `global.json`
  SDK, and its `aot-smoke-test` job publishes and runs once per claimed TFM.
- The `netstandard2.0` build of `SqlBound.Generators` names no runtime. The
  maintainer names `net8.0` and `net10.0` as its test TFMs: the generator
  package claims neither, and a test project's reference to it resolves to
  the `netstandard2.0` build under both. They coincide with the TFMs the
  other packages claim today, so the inherited `TargetFrameworks` covers
  them; a change to those claims asks the maintainer which test TFMs the
  generator keeps.
- `SqlBound.Cli` claims `net8.0` alone: a dotnet tool ships one TFM and
  relies on `RollForward=Major`. Its test projects target `net10.0` besides,
  so the rolled-forward tool stays tested on the newer runtime.

## Architecture

- The shared "one solution file (`.slnx`) per repo, at its root" rule extends
  here to "per repo or example": a self-contained example project gets its own
  `.slnx` at its own root.
