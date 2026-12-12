# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this project is

SqlBound is a planned .NET/C# library providing SQLx-equivalent functionality (Rust's SQLx): **compile-time verified SQL queries** checked against a real database schema, reflection-free row materialization via Roslyn source generators, and SQL-file migrations. It will be published to NuGet.

The design constraints (Dapper coexistence, reflection-free generated code, no database access in the analyzer, and the rest) are rules: they live in the "Design constraints" section of `.claude/rules/project/sqlbound.md`, imported under Conventions.

## Architecture

**Verification architecture (the SQLx `query!` equivalent):**

- `[SqlQuery("...")]` attributes on `static partial` methods; an incremental source generator emits the `DbDataReader` code that materializes each row.
- The `prepare` step describes each query against `SQLBOUND_DATABASE_URL` and writes the result as JSON snapshots to `.sqlbound/`, which is committed (SQLx's offline `.sqlx` directory equivalent); the in-IDE analyzer validates against those snapshots. This split is the load-bearing DX decision.
- SQL Server is the pilot provider; then SQLite, Postgres, MySQL.

**Package layout (planned):**

- `SqlBound` — runtime core, `net8.0`+.
- `SqlBound.Generators` — generator + analyzer, `netstandard2.0` (Roslyn requirement), packed into `analyzers/dotnet/cs`.
- `SqlBound.SqlServer` / `.Sqlite` / `.Npgsql` / `.MySql` — per-provider introspection and type mapping.
- `SqlBound.Cli` — dotnet tool: `prepare` (`prepare --check` verifies the committed snapshots), `migrate add/run/revert`, `database create/drop`.

## Roadmap

Work proceeds milestone by milestone (M1–M16) across six phases: Bedrock (skeleton/CI, execution core, Dapper-coexistence sample), Codegen (materialization, query shapes, AOT + benchmarks), Verification (SQL Server introspection, diagnostics, offline snapshots), Providers, Migrations & CLI, and Ship (API freeze, NuGet 1.0). The Dapper-coexistence sample project (M3) doubles as a permanent CI regression test. Codegen precedes verification because the generator defines the shapes the verifier checks.

## Conventions

Shared rules come from the `claude-rules` repo: the modules of its
`library-team` profile plus the `workflow-agent-review-team` overlay, copied in
with its `tools/sync.ps1` (audit drift with `-Check`). The added overlay makes
the set a composition no profile describes, so the modules are imported
directly; sqlbound-only conventions live in the project file.

@.claude/rules/core/coding-standards.md
@.claude/rules/core/design-principles.md
@.claude/rules/core/architecture.md
@.claude/rules/core/testing-philosophy.md
@.claude/rules/core/workflow-core.md
@.claude/rules/overlays/workflow-team.md
@.claude/rules/archetype/library.md
@.claude/rules/overlays/benchmarks.md
@.claude/rules/overlays/workflow-agent-review-team.md
@.claude/rules/project/sqlbound.md
