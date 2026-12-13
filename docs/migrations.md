# Migrations

SqlBound applies schema changes as ordered SQL-file migrations, tracked in a database-side ledger.
This document covers the on-disk format, the ledger, and the CLI commands. The format decisions are
recorded in [ADR 0006](adr/0006-migration-file-format.md); the MySQL transactional caveat in
[ADR 0007](adr/0007-mysql-migrations-not-transactional.md).

The full command set — `migrate add`, `migrate run`, `migrate revert`, `migrate status`, and
`database create`/`database drop` — works against **SQL Server, SQLite, PostgreSQL, and MySQL**.
The provider is chosen from the connection URL's scheme (see [verification.md](verification.md)).

## File format

A migration is a pair of plain-SQL files in the migrations directory (default `./migrations`):

```
migrations/
  20260712143000_create_items.up.sql     -- forward script (required)
  20260712143000_create_items.down.sql   -- rollback script (optional)
```

- **Version** — the leading `yyyyMMddHHmmss` UTC timestamp: exactly 14 digits. Timestamps sort
  chronologically and, unlike sequential numbers, do not collide when two branches each add a
  migration, unless the directory holds one dated ahead of the clock (see [`migrate add`](#migrate-add)).
- **Name** — a `snake_case` slug describing the change: 1 to 200 characters of `[A-Za-z0-9_]`,
  which every provider's ledger can store.
- **Direction** — `.up.sql` is applied going forward; `.down.sql` reverses it.

The down script is optional *per migration*. A migration with only an up file is **irreversible**:
`migrate revert` will refuse to roll back past it rather than silently doing nothing. Author
one-way changes (data backfills, drops) this way with `migrate add --irreversible`. A down file
that holds only comments and whitespace, as `migrate add` writes it, counts as no down script
until SQL is written into it.

Each file is ordinary SQL — no in-file section markers — so you can run one directly in any
client. The one directive SqlBound reads is an optional first line, `-- sqlbound:no-transaction`
(see [Running outside a transaction](#running-outside-a-transaction)), which is itself a comment.
The directory is validated as a set when it is loaded: a malformed file
name (including a version that is not 14 digits, and a name over 200 characters or with any other
character), a duplicated version, an up/down pair whose names disagree, or a rollback with no
matching forward script is rejected.

## The ledger

Applied migrations are recorded in a table named `_sqlbound_migrations`, which `migrate run` creates
on first use. `migrate status` never creates it: with no table it reports every migration pending,
so it works with a login that can only read. `migrate revert` with no table reports nothing to
revert and creates nothing; with a migration to revert it runs the down script and deletes the
ledger row, which needs the permissions those take. A login that cannot read the ledger table is an
error, not an empty ledger.

| Column           | Meaning                                      |
| ---------------- | -------------------------------------------- |
| `version`        | The migration's timestamp version (primary key) |
| `name`           | The migration's name slug                    |
| `checksum`       | SHA-256 of the applied up-script             |
| `applied_on_utc` | When the migration was applied, in UTC       |
| `execution_ms`   | How long the up-script took                  |

The checksum covers the up-script only, with line endings normalized to `\n` first (so a CRLF
checkout does not invalidate it). It exists to detect edits to a migration that has already been
applied — the classic migration hazard — which a later `migrate run` will flag rather than silently
skip.

## Commands

### `migrate add`

Scaffolds a new migration file pair with the current UTC time as the version:

```bash
dotnet sqlbound migrate add "create items"
# created ./migrations/20260712143000_create_items.up.sql
# created ./migrations/20260712143000_create_items.down.sql

dotnet sqlbound migrate add "backfill emails" --irreversible
# created ./migrations/20260712150000_backfill_emails.up.sql
```

- The name is slugged to `snake_case`; `"create items"` becomes `create_items`. A slug longer than
  200 characters is cut to 200.
- The version is the current UTC second, unless a migration in the directory already has that
  version or a later one: then it is the second after the newest. So two migrations added in the
  same second get different versions, and a new migration always sorts after the existing ones.
  A migration dated ahead of the clock (a hand-named file in local time, say) therefore pulls
  every later `add` after it, and two branches made from such a directory both pick the same
  version: the merged directory then fails to load, naming the version, until one file is renamed.
  When no timestamp can follow the newest version, `add` fails and names that file.
- `--migrations <dir>` sets the directory (default `./migrations`); it is created if missing.
- `--irreversible` writes only the up script.

### `migrate run`

Applies every pending migration, in version order:

```bash
export SQLBOUND_DATABASE_URL="sqlserver://sa:password@localhost:1433/myapp?TrustServerCertificate=true"
dotnet sqlbound migrate run
# applied 20260712143000_create_items (18 ms)
# applied 1 migration(s).
```

- On SQL Server, PostgreSQL, and SQLite, each migration's up-script and its ledger row commit in
  **one transaction**: if a script fails, that migration is rolled back and the run stops, while
  every earlier migration stays applied. On **MySQL**, and for a script that
  [opts out](#running-outside-a-transaction), there is no such rollback: the statements that ran
  before the failure stay, and no ledger row is written — see the matrix below and
  [ADR 0007](adr/0007-mysql-migrations-not-transactional.md).
- Scripts run with **no command timeout**, so a long `CREATE INDEX` is never cut off.
  `--command-timeout <seconds>` fails a migration whose script runs longer; it is rolled back as
  any other failure. **SQLite** is the exception: its driver's timeout bounds only how long a
  command waits for another connection's lock, never how long it runs. A SQLite migration that runs
  in a transaction, as most do, waits for that lock when its transaction begins, for the
  connection's `Default Timeout` (30 seconds unless the connection string sets it). There
  `--command-timeout` changes nothing: it sets only the wait of a script that
  [opts out](#running-outside-a-transaction) of its transaction.
- Runs **take turns**: `run` and `revert` hold a database-wide lock for their whole duration
  (`sp_getapplock` on SQL Server, `pg_advisory_lock` on PostgreSQL, `GET_LOCK` on MySQL), so a
  second concurrent run waits, then reads the ledger and applies only what is still pending. The
  lock belongs to the session, so a run that crashes releases it. The wait is silent and has no
  limit: a run that seems stuck before its first migration may be waiting for another one. The
  lock needs a session of its own, so run migrations on a direct connection, not through a pooler
  that hands each transaction a different server connection (PgBouncer in `transaction` mode).
  SQLite has no such lock: each migration's transaction takes SQLite's write lock, so a concurrent
  run fails and rolls back rather than applying a migration twice, but a script that opts out of
  its transaction is not protected.
- `run` refuses to proceed on two inconsistencies: an already-applied migration whose up-script has
  been **edited** (checksum drift), and a **pending migration ordered before** one already applied
  (a late-merged branch). Fix the directory rather than the database.
- `--migrations <dir>` and `--connection` work as elsewhere.

#### Running outside a transaction

Some statements refuse to run inside a transaction: PostgreSQL's `CREATE INDEX CONCURRENTLY`,
SQLite's `VACUUM`, SQL Server's `ALTER DATABASE`, and SQLite's `PRAGMA foreign_keys`, which a
transaction silently ignores. A script whose **first line** is exactly this comment runs without
one:

```sql
-- sqlbound:no-transaction
CREATE INDEX CONCURRENTLY ix_items_name ON items (name);
```

The header applies to the file it heads, so an up-script and its down-script opt out separately.
Such a script behaves as every MySQL migration does: if it fails partway, what it changed before
the failure stays and no ledger row is written. Keep it to **one statement**, the one that needs
it, and put the rest of the change in a migration of its own, because the providers handle several
statements differently:

- **PostgreSQL** runs a script of several statements as one implicit transaction, so two
  `CREATE INDEX CONCURRENTLY` statements in one script still fail, as inside a transaction.
- **SQL Server** carries on past most failing statements: the ones after it run too, unless the
  script begins with `SET XACT_ABORT ON;`.

Changing the header changes the up-script's checksum, like any other edit. A first line that looks
like a misspelt directive, a comment naming `sqlbound` and a colon such as
`--sqlbound:no-transaction` or `-- sqlbound: notransaction`, is rejected when the directory loads,
rather than silently running the script in a transaction.

> **Batch separators.** Each script runs as a single command; SQL Server's `GO` separator is **not**
> supported, so a migration needing multiple batches (e.g. `CREATE PROCEDURE` followed by more SQL)
> must be split into separate migrations. This may be revisited in a later release.

#### Per-provider behaviour

| Provider | Migrations transactional? | `database create` / `drop` |
| --- | --- | --- |
| SQL Server | Yes | Connects to `master`; `QUOTENAME`-quoted; force-drops open connections with `SINGLE_USER` (restoring `MULTI_USER` if the `DROP` fails with an error, though a timeout or cancellation during the `DROP` can leave it `SINGLE_USER`; Azure SQL Database drops directly); names up to 123 characters for create, 128 for drop |
| PostgreSQL | Yes | Connects to `postgres`; drops with `WITH (FORCE)`, so drop needs **PostgreSQL 13 or later**; names up to 63 bytes |
| SQLite | Yes | The `Data Source` file *is* the database, resolved as the driver resolves it (`\|DataDirectory\|`, `file:` URIs): create materializes it, drop deletes it with its `-journal`/`-wal`/`-shm` files, but only when it is empty or starts with the SQLite header (so a damaged database can still be dropped, and any other file is refused); in-memory databases are refused |
| MySQL | **No** — DDL auto-commits, so a failed migration is not rolled back ([ADR 0007](adr/0007-mysql-migrations-not-transactional.md)) | `CREATE`/`DROP DATABASE IF (NOT) EXISTS` from a no-default-database connection; drop does not end other connections, so it waits while another connection has an open transaction on one of the database's tables |

### `migrate revert`

Rolls back the most recently applied migration by running its down-script:

```bash
dotnet sqlbound migrate revert
# reverted 20260712143000_create_items.
```

- The down-script and the ledger removal commit in one transaction, except on MySQL and for a
  down-script that [opts out](#running-outside-a-transaction): there a failure partway leaves the
  statements that ran, and the ledger row stays.
- `revert` refuses if the target migration is **irreversible** (no down script, or one with only
  comments), its files are
  **missing**, or its up-script was **edited** since it was applied (its down-script may then not
  undo what ran; the down-script itself can be edited freely); it is a no-op ("nothing to
  revert") when the ledger is empty. On SQLite it does not create a database file that does not
  exist: it fails to connect, as `status` does.
- `--command-timeout <seconds>` and the lock work as for `run`.
- Reverts one migration per invocation.

### `migrate status`

Reports each migration's state without changing anything, not even creating the ledger table. On
SQLite it does not create a database file that does not exist: it fails to connect, as on the
other providers, and so does a `file:` URI. Only a URI that sets its own `mode=` is opened as
written, so that mode decides.

```bash
dotnet sqlbound migrate status
# 20260712143000_create_items  applied  2026-07-12 14:30:07Z
# 20260712150000_backfill_emails  pending
```

- States: **applied**, **pending**, **out of order** (not applied, but older than a migration that
  is, so `run` refuses to apply it), **drifted** (up-script edited since it was applied), and
  **missing** (in the ledger, but the file is gone).

### `database create` / `database drop`

Create or drop the database named by the connection string, connecting to the provider's
maintenance database (or, for SQLite, acting on the file) to do so:

```bash
export SQLBOUND_DATABASE_URL="sqlserver://sa:password@localhost:1433/myapp?TrustServerCertificate=true"
dotnet sqlbound database create   # database 'myapp' is ready.
dotnet sqlbound database drop
# Drop sqlserver database 'myapp' on 'localhost,1433'? This cannot be undone. [y/N] y
# database 'myapp' is dropped.
```

- `--connection` overrides `SQLBOUND_DATABASE_URL`.
- `drop` names the database and its server (never the password) and asks before dropping it; any
  answer but `y` or `yes` cancels it, with exit code 1. `--yes` (`-y`) drops without asking. When
  input is not interactive (a script, CI) and `--yes` is absent, `drop` refuses and exits 1, so a
  stray `SQLBOUND_DATABASE_URL` cannot drop a shared database unattended.
- Both are idempotent: `create` does nothing if the database exists, `drop` does nothing if it does
  not. A `create` that races another `create` of the same database succeeds. The server providers
  force out open connections before dropping.
- Identifiers are quoted for the provider, so a database name can never be interpreted as SQL.
- All providers refuse a connection string that names no database or names a system database, and
  SQL Server and PostgreSQL refuse a name longer than the server keeps rather than act on a
  truncated one. The per-provider mechanics are in the matrix above.
- `create`/`drop` are administrative operations: the connection must have the privilege to create
  databases (e.g. a privileged/`root` user on the server providers).
