# Verification workflow

SqlBound's compile-time verification (the SQLx `query!` equivalent) is a two-stage pipeline
(ADR 0001): an explicit, I/O-bound **prepare** step describes every query against a real
database and commits the result as snapshots; the fast, offline **analyzer** compares each
`[SqlQuery]`/`[SqlExecute]` method against those snapshots on every build and in the IDE.
Verification is opt-in by snapshot presence (ADR 0003): projects that never run prepare are
never nagged.

## Preparing snapshots

```bash
export SQLBOUND_DATABASE_URL="sqlserver://sa:password@localhost:1433/mydb?TrustServerCertificate=true"
dotnet sqlbound prepare --project src/MyApp
```

- `SQLBOUND_DATABASE_URL` accepts a `sqlserver://user:pass@host:port/database?Option=value` URL,
  a `sqlite://<path>` URL, a `postgresql://user:pass@host:port/database?Option=value` URL
  (`postgres://` also works), a `mysql://user:pass@host:port/database?Option=value` URL, or a raw
  ADO.NET connection string (treated as SQL Server, for backward compatibility with the
  single-provider convention M7 introduced); `--connection` overrides the environment variable.
  See [introspection.md](introspection.md) for what each provider can and cannot describe.
- `--project` names the `.csproj` to prepare, or the directory holding it; it defaults to the
  current directory, which must then hold exactly one `.csproj`. Snapshots land in `.sqlbound/`
  beside that file, where the build reads them, so a project must not share its folder with
  another `.csproj`: prepare refuses one that does.
- `--configuration` (`-c`) picks the build configuration whose `#if` symbols and references
  prepare reads, as for `dotnet build`; it defaults to the project's own, normally Debug. Run
  `prepare -c Release --check` in a CI job that builds Release.
- Prepare restores the project and compiles it the way the build would (ADR 0009): for each
  target framework it asks MSBuild for the compile files, `#if` symbols, language version,
  code page and references, then reads every `[SqlQuery]`/`[SqlExecute]` that binds to
  SqlBound's attributes. The command text is the compiler's constant value, so a literal, a
  `const` (in another project too, `internal` ones through `InternalsVisibleTo` included),
  `nameof` and a constant interpolated string all work, and a query under `#if` is prepared
  when any target framework compiles it. The project itself is not built, but the projects it
  references are, as `dotnet build` would build them, so their constants are current. This needs
  the .NET 8 SDK or later.
- Prepare runs no source generators, so a command text taken from a constant that a generator
  emits cannot be read; such a query stops the run with an error.
- Prepare reads the `Compile` items the project declares, not ones a build target adds while
  it runs (an `<ItemGroup>` inside a `<Target>`). It cannot see a query in such a file, and
  would prune that query's snapshot without an error, so keep queries out of files a target
  adds to the build. A file a target writes but the project file declares is read, once a build
  has written it.
- Prepare describes each distinct command text and reconciles `.sqlbound/`: one
  `query-<sha256>.json` per query, keyed by the hash of the command text with CRLF line endings
  turned into LF (so Windows and Linux checkouts agree), with orphaned files pruned.
  **Commit the `.sqlbound/` directory.**
- A run that cannot read a query (an attribute that does not resolve, a command text that is
  not a constant prepare can read, a file that does not parse, or a compile item a build has not
  generated yet) or cannot describe one exits 1 and writes nothing, so a broken query can never
  prune or overwrite the last good snapshots.
- Each project needs its own `.sqlbound/` folder. A run whose folder already holds snapshots
  prepared for another provider exits 1 and writes nothing, since it would prune them.

## Consuming snapshots

`PackageReference` consumers of `SqlBound.Generators` get the wiring automatically — the package
ships a props file adding `.sqlbound/*.json` to `AdditionalFiles`. The analyzer then reports
SQLB101–111 (see [diagnostics.md](diagnostics.md)): a query without a snapshot, a stale or
unreadable snapshot, and column/parameter mismatches against the described metadata.

After changing a query's SQL or the database schema, re-run `prepare`; the IDE flags the
affected methods (SQLB101/SQLB102) until the committed snapshots catch up.

## Keeping CI honest

```yaml
- name: Verify snapshots are current
  run: dotnet sqlbound prepare --project src/MyApp --check
  env:
    SQLBOUND_DATABASE_URL: ${{ secrets.SQLBOUND_DATABASE_URL }}
```

`prepare --check` regenerates the snapshots in memory and compares: exit 0 when everything
matches, exit 2 listing each missing, stale, or orphaned file — without touching the working
tree. This is the drift gate ADR 0001 required; builds themselves stay database-free.

## Exit codes

| Code | Meaning |
|------|---------|
| 0 | Success (or `--check` found no drift) |
| 1 | Project, discovery, connection, or describe failure, or another provider's snapshots in `.sqlbound/` — nothing written |
| 2 | `--check` found stale snapshots |
