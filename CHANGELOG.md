# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [1.0.0-rc.2] - 2026-12-14

Second release candidate for 1.0 (Phase 6). It lands what a retroactive
review of the project's first 23 pull requests found must be fixed before a
candidate has real consumers:

- The verification analyzer reports in real builds, and `prepare` and the
  analyzer agree on which queries exist and on their snapshot keys.
- `prepare` against MySQL no longer runs the statements it describes.
- `database create` and `drop` act only on what they name, and `drop` asks
  first.
- `FetchScalarAsync<T>` converts by fixed rules, and NULL binary parameters
  are typed.
- The migration engine:
  - locks against concurrent runs, with no command timeout unless asked;
  - lets a script opt out of its transaction;
  - keeps a read-only, UTC ledger bounded by its schema;
  - gives migration files one unambiguous version.

Some changes break code, builds or files that worked with `1.0.0-rc.1`:

- The entries under Changed.
- Under Fixed:
  - the analyzer now reports `SQLB101`–`SQLB111`, and the error-severity ones
    fail a build that used to pass;
  - snapshots prepared from CRLF text need `prepare` re-run once;
  - `prepare` now stops with exit 1 on a query it cannot read, or on a
    snapshot folder prepared for another provider, where it used to succeed;
  - `SqlParameters.Items` can no longer be cast back to an array or list;
  - `migrate status` and `migrate revert` on SQLite fail to connect when the
    database file does not exist, where they used to create an empty one;
  - `database create` and `drop` refuse an in-memory database, a non-empty
    file that is not a SQLite database, and a SQL Server or PostgreSQL name
    longer than the server can create;
  - `MySqlQueryDescriber.DescribeAsync` throws `InvalidOperationException` on
    a connection with a transaction in progress, and reports a describe error
    for `IgnorePrepare=true` and for a `SELECT` that would write.
- Under Added: a migration script whose first line names `sqlbound` and a
  colon but is not the `-- sqlbound:no-transaction` header stops the
  directory loading.

The one entry under Removed, the macOS claim, changes nothing in the
packages.

### Added

- `MigrationState.OutOfOrder`: `migrate status` reports a migration that is
  not applied but older than one that is as `out of order`, since `migrate
  run` refuses to apply it. It used to show as `pending`.
- `migrate run --command-timeout <seconds>` and `migrate revert
  --command-timeout <seconds>`, and `MigrationRunner.RunAsync` and
  `RevertAsync` overloads taking a `TimeSpan commandTimeout`, fail a
  migration whose script runs longer than that.
- A script whose first line is `-- sqlbound:no-transaction` runs outside a
  transaction, for statements that refuse one: PostgreSQL's `CREATE INDEX
  CONCURRENTLY`, SQLite's `VACUUM`, SQL Server's `ALTER DATABASE`. If it
  fails partway, the statements that ran stay and no ledger row is written,
  as on MySQL. Such a script should hold one statement: PostgreSQL runs
  several as one implicit transaction, and SQL Server runs those after a
  failing one unless `XACT_ABORT` is on. A first line that names `sqlbound`
  and a colon but is not the header is rejected when the directory loads.
  ADR 0006 records the header.
- `MigrationLockException`, thrown when the migration lock cannot be taken,
  for example on a MySQL connection that selects no database; the CLI
  reports it as an error.
- `Migration.MaxNameLength` (`200`), the longest migration name, which
  `migrate add` and the migration loader share.
- `SqlParameters.NullBinary` is a NULL that `SqlSession` binds as unbounded
  binary (`DbType.Binary`, size `-1`). SQL Server sends an untyped NULL as
  `nvarchar`, which a `varbinary` column rejects, so
  `new SqlParameters(("data", SqlParameters.NullBinary))` stores a NULL where
  `("data", (byte[]?)null)` fails. Any other NULL binds as a plain `null`,
  as before: untyped, it converts to the column's type, where a typed NULL
  without a scale or size would change what `ISNULL(@p, Col)` computes.

### Changed

- `IMigrationLedger` has two new members, so a custom implementation must
  add them. `AcquireLockAsync` takes a database-wide migration lock
  (`sp_getapplock`, `pg_advisory_lock`, `GET_LOCK`; none on SQLite), which
  `MigrationRunner.RunAsync` and `RevertAsync` hold for their whole run.
  `CommandTimeoutLimitsExecution` says whether a command timeout limits how
  long a script runs, `false` only for SQLite.
- Migration scripts run with no command timeout by default, instead of the
  provider's (30 seconds on SQL Server), so a long migration is no longer
  cut off and rolled back on every run. A connection string's `Command
  Timeout` no longer applies to them; use `--command-timeout`. SQLite keeps
  the connection's timeout, which there bounds only the wait for another
  connection's lock: a migration in a transaction waits for its
  `Default Timeout` when the transaction begins, and `--command-timeout`
  sets only the wait of a script outside a transaction.
- `migrate revert` refuses to revert a migration whose up-script was edited
  since it was applied, as `migrate run` refuses to continue past one: its
  down-script may not undo what ran. The down-script itself can still be
  edited.
- `SqlSession.FetchScalarAsync<T>` converts a scalar of another type by fixed
  rules, the same on every provider, in every culture and in every time
  zone, instead of `Convert.ChangeType`:
  - A number converts to any numeric type that holds it exactly. `2.5` read
    as an `int`, an overflow, or a `long` too large for a `double` now throws
    instead of rounding or wrapping. To or from `decimal`, a `double` or
    `float` counts as the shortest digits that print it: `0.1f` reads as
    `0.1m`, and SQLite's `AVG` of 1, 2 and 2 as `1.6666666666666667m`.
  - A whole number converts to an enum, and `0` or `1` to `bool`, whatever
    its numeric type: Postgres and MySQL return `SUM` as a `decimal`.
  - Text converts, with the invariant culture, to `decimal` when no digit is
    lost, `Guid`, `TimeOnly`, and `TimeSpan` in the constant (`"c"`) format
    SQLite writes, `[-][d.]hh:mm[:ss[.fffffff]]`. SQLite's `"1.5"` reads as
    `1.5m` under `de-DE` too. Text no longer converts to other numeric types.
  - Date text converts only in the ISO 8601 forms providers write, so neither
    the clock nor the machine's time zone plays a part: `yyyy-MM-dd` to
    `DateOnly`; that date, optionally followed by a space or `T`, a time, a
    fraction, and `Z` or an offset, to `DateTime`, as UTC when it has an
    offset, and, when it has an offset, to `DateTimeOffset`. An offset may be
    `+01:00`, `+0100` or `+01`, and `+01:00` or `+0100` may also follow a
    space, which covers Postgres `timestamptz` text and SQL Server
    `datetimeoffset` text. Text read as `DateTime` that used to convert now
    throws when it is not in those forms: text such as `Dec 11` or
    `12/11/2026`, which took a year or an order from the clock or the
    culture, SQL Server's default `datetime` text (`Dec 11 2026  1:45PM`),
    leading or trailing spaces (including the padding of a `char` column), a
    lower-case `t` or `z`, a one-digit month, day or hour of the time, more
    than seven fraction digits, and a date with an offset but no time
    (`2026-12-11Z`). A one-digit offset hour, as in `+2:00`, still converts.
  - 16 bytes convert to `Guid`, a midnight `DateTime` to `DateOnly`, a
    `TimeSpan` within a day to `TimeOnly`, and a UTC `DateTime` to
    `DateTimeOffset`.
  - Nothing else converts: anything-to-`string` and `bool`-to-number now
    throw.

  Every failure is an `InvalidOperationException` naming both types.
- Generated `[SqlQuery]` and `[SqlExecute]` methods bind a null `byte[]?`
  argument as unbounded binary, so it reaches SQL Server as `varbinary(max)`
  instead of `nvarchar`. Every other argument, null or not, is bound as
  before, leaving the type to the provider.
- `SqlParameters` rejects two names that differ only in case or in a leading
  `@`, `:`, `$` or `?` marker, such as `id` and `@id`, or `id` and `ID`, which
  used to pass construction and then fail at execution. A name that is only a
  marker is rejected too.

- `sqlbound database drop` now asks before dropping: it names the database
  and its server (never the password) and drops only on `y` or `yes`. It
  used to drop whatever `SQLBOUND_DATABASE_URL` named at once, the same
  variable `prepare` reads, so a stray value could drop a shared database.
  `--yes` (`-y`) drops without asking. **Scripts that call `database drop`
  must now pass `--yes`**: without it, `drop` refuses and exits 1 when input
  is not interactive.
- `sqlbound prepare` now compiles the project the way the build does
  instead of reading its `.cs` files as plain text. `--project` takes a
  `.csproj`, or a directory holding exactly one (the current directory by
  default); a directory with none or several is an error, where it used to
  write a `.sqlbound/` that no build reads, and so is a project that shares
  its folder with another `.csproj`, since both builds read the one
  `.sqlbound/` there. A new `--configuration` (`-c`) option picks the build
  configuration, as for `dotnet build`. Prepare restores the project, builds
  the projects it references and asks MSBuild for its inputs, so it needs a
  restorable project and the .NET 8 SDK or later, and it takes a second or
  two per target framework. A command text from a constant that a source
  generator emits cannot be read, and a query in a file that a build target
  adds to the compile items while it runs is not seen. See ADR 0009.

- A migration name is 1 to 200 characters of `[A-Za-z0-9_]`: the
  characters ADR 0006 specifies, and the length of the MySQL and SQL Server
  ledgers' name column. Loading the migrations directory rejects a file whose
  name is longer or has any other character, naming the rule, and the
  `Migration` record throws `ArgumentException` for such a name
  (`ArgumentNullException` for a null one). Before,
  `migrate run` failed on MySQL and SQL Server only when it inserted the
  ledger row, after the script had run. A directory with such a file, which
  `migrate add` never wrote, no longer loads: rename the file and keep its
  version, since the ledger matches applied migrations by version and
  checksum. `migrate add` cuts a longer slug to 200 characters.
- A migration version is exactly 14 digits, the `yyyyMMddHHmmss` ADR 0006
  specifies. Loading the migrations directory rejects any other length,
  naming the rule: a leading zero, as in `020260712143000_x.down.sql`, used to
  pair that file silently with `20260712143000_x.up.sql`. A directory with a
  version of any other length, which `migrate add` never wrote, no longer
  loads. The ledger matches applied migrations by the version's number:
  - A shorter version keeps its number when padded with leading zeros to 14
    digits (`1_init.up.sql` becomes `00000000000001_init.up.sql`).
  - A longer version keeps its number only when its extra digits are leading
    zeros, which can be dropped (`020260712143000` becomes `20260712143000`).
    Any other longer version must be renamed to a new 14-digit one. If the
    migration is already applied, set the `version` of its row in
    `_sqlbound_migrations` to the new number; otherwise `migrate status`
    reports the old version as missing and the renamed one as out of order,
    and `migrate run` refuses to apply it.
- A down script holding only comments and whitespace, as `migrate add` writes
  it, makes the migration irreversible (`Migration.IsReversible` is `false`),
  so `migrate revert` refuses it, saying it has no SQL. Before, revert ran the
  comment, removed the ledger row and left the schema as it was, so the next
  `migrate run` failed.
- An `IMigrationLedger` implementation's `GetAppliedAsync` must return empty
  when its table does not exist: `MigrationRunner.StatusAsync` and
  `RevertAsync` no longer call `EnsureCreatedAsync` first.
- `AppliedMigration.AppliedOnUtc` is always of `DateTimeKind.Utc`: a local
  time is converted to UTC and a time of unspecified kind is taken as UTC,
  including one set with a `with` expression.

### Removed

- macOS is no longer a claimed operating system: CI stopped running the
  tests there, because GitHub's hosted macOS runners kept failing to pick the
  job up. Nothing in the packages changed, but their behaviour on macOS is no
  longer verified. Linux and Windows remain claimed and tested.

### Fixed

- The README inside every package named the CLI package `sqlbound`; it is
  `SqlBound.Cli`, whose command is `sqlbound`.
- Two `migrate add`s in the same second no longer give two migrations one
  version, after which the directory would not load. A new migration's
  version is the current second, or the second after the newest migration in
  the directory when that one is as new or newer. When no timestamp can follow
  the newest version (`99991231235959`, or 14 digits that are not a time),
  `migrate add` fails, naming that file.
- `migrate status` and `migrate revert` on SQLite no longer create an empty
  database file when the file does not exist; they fail to connect, as on the
  other providers, and so does a `file:` URI. Only a URI that sets its own
  `mode=` is opened as written, so that mode decides.
- Two concurrent `migrate run`s no longer apply the same migration twice:
  the second waits for the first, then applies only what is still pending.
  Before, on SQL Server, PostgreSQL and MySQL, both planned the same
  migrations, and one failed partway or, for a migration that can run twice,
  applied it twice.
- A migration whose error ends the session (a terminated PostgreSQL backend,
  a severity-20 SQL Server error) is reported as `MigrationExecutionException`
  with that error; the failed rollback that followed replaced it with an
  `ObjectDisposedException` on PostgreSQL.
- A migration whose transaction cannot begin, as when another SQLite
  connection holds the write lock past the `Default Timeout`, is reported as
  `MigrationExecutionException` naming the migration, like any other failure
  of its script, instead of as the provider's bare exception.
- The XML docs of `MigrationRunner`, `IMigrationLedger` and
  `MigrationExecutionException`, and `docs/migrations.md`, no longer say
  every migration is rolled back on failure, which is false on MySQL. The
  docs also say that a MySQL `database drop` waits while another connection
  has an open transaction on the database.
- `migrate status` and `migrate revert` (`MigrationRunner.StatusAsync` and
  `RevertAsync`) no longer create the `_sqlbound_migrations` table, so
  `status` works with a login that can only read. The four ledgers'
  `GetAppliedAsync` returns empty when the table does not exist instead of
  throwing, and still fails when the login cannot read it or, on MySQL, when
  no database is selected.
- The migration ledgers read `applied_on_utc` back as UTC; SQL Server, MySQL
  and SQLite returned it with an unspecified kind, and MySQL with
  `DateTimeKind=Local` tagged it local.
- The MySQL ledger records a migration on a connection with
  `DateTimeKind=Local`; MySqlConnector rejected the UTC time, after the
  migration's script had already run.
- The SQL Server ledger stores `applied_on_utc` as `datetime2`; untyped, the
  parameter was sent as `datetime`, which rounds to about 3 ms.
- The PostgreSQL ledger no longer rejects a local `AppliedOnUtc`, and no
  ledger stores one as if it were UTC: it is converted first.
- A NULL parameter through `SqlSession` or a generated method no longer fails
  against a SQL Server `varbinary` column with "Implicit conversion from data
  type nvarchar to varbinary(max) is not allowed" (use
  `SqlParameters.NullBinary` with `SqlSession`; generated methods need no
  change).
- `SqlParameters.Items` returns a read-only view; casting it back to an array
  or list can no longer change a set documented as immutable.
- `SqlSession` accepts a connection whose state is `Open` together with
  another flag, such as `Fetching`.
- `SqlSession` no longer resumes on the caller's `SynchronizationContext`
  after disposing a command, so a sync-over-async caller cannot deadlock
  there.
- `database drop` and `database create` no longer act on the wrong thing or
  report success without acting:
  - SQLite drop deleted any file `Data Source` named, `appsettings.json`
    included. It now deletes only a file that is empty or starts with the
    SQLite header, so a damaged database can still be dropped, and refuses
    anything else, leaving it unchanged; create refuses such a file too. It
    also deletes a leftover rollback `-journal` beside the file, which SQLite
    would otherwise roll into the next database created there, and reports
    an error when the file exists but cannot be opened.
  - SQLite resolves `|DataDirectory|` and `file:` URIs the way the driver
    does, where drop used to delete nothing and still report "dropped". Both
    commands refuse an in-memory database, and drop clears only that
    database's pooled connections instead of every pool in the process.
  - SQL Server create with a name over 128 characters did nothing and
    reported success, because `QUOTENAME` returns `NULL` past that length.
    Names longer than SQL Server can create (123 characters) are now refused,
    as are names over 128 for drop. A `DROP` that fails with an error after
    `SINGLE_USER` now sets `MULTI_USER` back instead of leaving the database
    stuck (a timeout or cancellation during the `DROP` can still leave it
    `SINGLE_USER`), and Azure SQL Database, which has no `SINGLE_USER`,
    drops directly.
  - PostgreSQL silently truncates names to 63 bytes, so a longer name created
    or dropped a different database; such names are now refused. Two
    concurrent creates of one database no longer fail the slower one, on SQL
    Server or PostgreSQL. The docs now say drop needs PostgreSQL 13 or later
    (`WITH (FORCE)`).

- `sqlbound prepare` against MySQL no longer runs the statements it describes.
  MySqlConnector reports column metadata only by executing a prepared
  statement, so describing `[SqlExecute("DELETE FROM sessions")]` used to
  empty the table, and an `INSERT` with parameters failed on `NOT NULL`
  columns. `MySqlQueryDescriber` now validates every statement by preparing
  it, and executes at most one: the first that can return rows (`SELECT`,
  `WITH … SELECT`, `TABLE`, `VALUES`, `CALL`, `SHOW`, `DESCRIBE`, `EXPLAIN`),
  on its own, inside a read-only transaction that is always rolled back.
  Every other statement, and `SELECT … INTO`, is described as producing no
  result set without running. A `SELECT` that would write (through a
  function) now fails to describe with an error that says so. A called
  procedure that ends the transaction itself (`COMMIT`, `ROLLBACK`,
  `START TRANSACTION`, or a statement that commits implicitly, such as DDL)
  can still run its later writes. `DescribeAsync` now
  throws `InvalidOperationException` on a connection with a transaction in
  progress, including one begun with SQL, and reports a describe error
  (an `error:` line from `prepare`) when the connection string sets
  `IgnorePrepare=true` or the text holds no statement.

- The verification analyzer now reports in real builds. It previously ran
  over the compilation after the generator had added each method's
  implementation, took that implementation for a usage error, and skipped
  every method, so no `SQLB1xx` diagnostic ever fired in a build. Projects
  with committed `.sqlbound/` snapshots will now see `SQLB101`–`SQLB111` for
  queries whose snapshots are missing, stale, or disagree with the
  declaration, including error-severity ones such as `SQLB106` that fail the
  build; re-run `sqlbound prepare` and fix the reported declarations. A
  hand-written implementation of a `[SqlQuery]` method still gets only
  `SQLB001`.

- `sqlbound prepare` and the analyzer now agree on which queries exist and
  what each one's snapshot is, where they disagreed in ways that left a
  `SQLB101` that re-running `prepare` never cleared:
  - The snapshot key, and the analyzer's comparison with a snapshot, turn
    CRLF into LF first, so a multi-line query prepared on a Windows checkout
    matches on a Linux one. Snapshots of single-line queries, and any
    prepared from LF text, keep their keys; re-run `prepare` once if
    snapshots were prepared from CRLF text.
  - A command text held in a `const` (in a referenced project too, `internal`
    ones through `InternalsVisibleTo` included), built with `nameof`, or
    written as a constant interpolated string is prepared, instead of
    skipped with a warning. A query under `#if` is prepared when any target framework
    compiles it, where it was dropped without a word. Only attributes that
    bind to SqlBound's own are read, so a using alias works and another
    library's `SqlQuery` is ignored. Files are decoded as the compiler
    decodes them, so a code page 1252 file without a byte order mark gives
    the same text as the compiler on that machine.
  - A query prepare cannot read now stops the run with exit 1 before
    anything is written. It used to be skipped, its snapshot pruned as
    orphaned, and the run reported success.
  - A `.sqlbound/` folder holding snapshots prepared for another provider
    (two projects sharing one folder) now stops the run with exit 1 instead
    of pruning them.
  - The analyzer recognises the snapshot folder in any letter case, so a
    `.SqlBound` folder on Windows no longer turns verification off.
- The README shipped in every package no longer lists a `verify` command for
  the `sqlbound` tool. The tool has none: `sqlbound prepare --check` is what
  verifies the committed snapshots.
- The XML docs of `IQueryDescriber` and the four provider describers no
  longer say the describe round-trip may run in an opt-in MSBuild task. No
  such task ships: the round-trip runs only in `sqlbound prepare`.

### Security

- `SqlBound.SqlServer` now depends on `Microsoft.Data.SqlClient` 7.0.4 (was
  7.0.2), which moves the transitive `System.Security.Cryptography.Pkcs` to
  its first patched versions — 8.0.2 on `net8.0`, 9.0.21 on `net10.0` —
  clearing GHSA-846f-f764-76mx (high) and GHSA-2fmv-rv2c-59x7 (moderate). The
  `sqlbound` tool, which bundles its dependencies, picks up the patched
  assembly as well.

## [1.0.0-rc.1] - 2026-07-12

First release candidate for 1.0 (Phase 6 — Ship, M16). Freezes the public API
and finalizes packaging ahead of the stable 1.0.0 release, and was published
to nuget.org as a prerelease. Besides packaging, it changes behaviour from
`0.5.0`: the MySQL parameter scanner fixes, the exception
`SqlSession.FetchScalarAsync<T>` throws for a failed conversion, and
`database drop` for SQLite, all under Fixed below; and three migration types
made `internal`, a breaking change, under Changed.

### Added

- Strong-named assemblies across the whole library set, sharing one committed
  key so strong-named consumers can reference SqlBound.
- Public-API baselines (`PublicAPI.Shipped.txt` / `PublicAPI.Unshipped.txt`)
  on every shipping library, enforced at build time by
  `Microsoft.CodeAnalysis.PublicApiAnalyzers`, so post-1.0 surface changes are
  caught mechanically.
- A package-oriented NuGet README embedded in every package, plus per-package
  `PackageTags`.
- `ContinuousIntegrationBuild` for deterministic, path-normalized CI output;
  SourceLink (SDK-provided) verified to map symbols to the committed sources.
- Guide: "Using SqlBound alongside Dapper" (`docs/dapper-coexistence.md`).
- ADR 0008: public-API stability policy, package-signing rationale, and the
  documentation-site decision.
- A DocFX documentation site published to GitHub Pages.
- A tag-triggered NuGet release workflow. A tag push only packs; publishing to
  nuget.org takes a manual run with `publish` set, guarded by a required
  `expected-version` input that must match the packed output. This candidate
  was published that way, as a prerelease (the `v1.0.0-rc.1` tag message,
  written before, says it was not).

### Fixed

- The MySQL parameter scanner no longer mistakes `@@` system variables (e.g.
  `@@sql_mode`, `@@session.sql_mode`) for parameter placeholders, which made
  `prepare` declare a bogus parameter and verification demand a method
  parameter that should not exist.
- The MySQL parameter scanner now applies MySQL's actual line-comment rule:
  `--` starts a comment only when followed by whitespace or the end of the
  statement, so an expression like `1--@x` no longer swallows the rest of the
  line.
- `SqlSession.FetchScalarAsync<T>` reports a failed scalar conversion as an
  `InvalidOperationException` naming the actual and requested types (instead
  of leaking a bare `InvalidCastException`), and its no-value error message
  now acknowledges that the result may have been a database NULL.
- `sqlbound database drop` for SQLite also removes stale `-wal`/`-shm`
  sidecar files a crashed process may have left beside the database file.

### Changed

- Narrowed the `SqlBound.Migrations` public surface: `MigrationPlan`,
  `MigrationReverter`, and `MigrationStatusReport` are now `internal` (pure
  decision helpers composed by `MigrationRunner`; widening later is
  non-breaking, narrowing after 1.0 would not be).

## [0.5.0] - 2026-07-12

Phase 5 — Migrations & CLI (M13–M15).

### Added

- SQL-file migration model (paired `{version}_{name}.up.sql` / `.down.sql`,
  timestamp versions, SHA-256 checksums) and the `_sqlbound_migrations` ledger.
- Provider-neutral migration engine (`migrate add` / `run` / `revert` /
  `status`) with checksum-drift and out-of-order safety checks, plus per-migration
  transactions where the provider supports transactional DDL.
- `database create` / `drop` CLI commands.
- Cross-provider support for migrations and database administration across SQL
  Server, SQLite, PostgreSQL, and MySQL.
- ADR 0006 (migration file format) and ADR 0007 (MySQL non-transactional DDL).

## [0.4.0] - 2026-07-12

Phase 4 — Providers (M10–M12).

### Added

- Introspection providers for SQLite, PostgreSQL, and MySQL alongside SQL
  Server, each with real type mapping and describe fidelity verified against a
  live database.
- The `SqlBound.Introspection` abstraction (`IQueryDescriber`) that all
  providers implement.

## [0.3.0] - 2026-07-11

Phase 3 — Verification (M7–M9).

### Added

- SQL Server schema introspection, `SQLB###` diagnostics, and committed offline
  JSON snapshots (`.sqlbound/`) so the in-IDE analyzer validates without a
  database connection.

## [0.2.0] - 2026-07-11

Phase 2 — Codegen (M4–M6).

### Added

- Reflection-free row materialization via an incremental source generator,
  query-shape support, Native AOT compatibility, and benchmarks versus Dapper
  and raw ADO.NET.

## [0.1.0] - 2026-07-11

Phase 1 — Bedrock (M1–M3).

### Added

- Solution skeleton and CI, the `System.Data.Common`-based execution core, and
  the Dapper-coexistence sample that doubles as a permanent CI regression test.

[Unreleased]: https://github.com/lgamorim/sqlbound/compare/v1.0.0-rc.2...HEAD
[1.0.0-rc.2]: https://github.com/lgamorim/sqlbound/compare/v1.0.0-rc.1...v1.0.0-rc.2
[1.0.0-rc.1]: https://github.com/lgamorim/sqlbound/compare/v0.5.0...v1.0.0-rc.1
[0.5.0]: https://github.com/lgamorim/sqlbound/compare/v0.4.0...v0.5.0
[0.4.0]: https://github.com/lgamorim/sqlbound/compare/v0.3.0...v0.4.0
[0.3.0]: https://github.com/lgamorim/sqlbound/compare/v0.2.0...v0.3.0
[0.2.0]: https://github.com/lgamorim/sqlbound/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/lgamorim/sqlbound/releases/tag/v0.1.0
