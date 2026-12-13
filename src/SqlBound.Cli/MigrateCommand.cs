using System.CommandLine;
using System.Globalization;
using SqlBound.Migrations;

namespace SqlBound.Cli;

/// <summary>
/// Builds the <c>migrate</c> command tree: <c>add</c> scaffolds a migration, <c>run</c> applies the
/// pending ones, <c>revert</c> rolls back the latest, and <c>status</c> reports each one's state.
/// </summary>
internal static class MigrateCommand
{
    public static Command Build() =>
        new("migrate", "Author and apply SQL-file migrations.")
        {
            BuildAdd(),
            BuildRun(),
            BuildRevert(),
            BuildStatus(),
        };

    private static Command BuildAdd()
    {
        var nameArgument = new Argument<string>("name")
        {
            Description = "A short description of the migration, e.g. \"create items\".",
        };
        var migrationsOption = MigrationsOption();
        var irreversibleOption = new Option<bool>("--irreversible")
        {
            Description = "Scaffold only the up script; the migration cannot be reverted.",
        };

        var addCommand = new Command(
            "add",
            "Scaffold a new timestamped migration: an up script and, unless --irreversible, a down script.")
        {
            nameArgument,
            migrationsOption,
            irreversibleOption,
        };
        addCommand.SetAction(parseResult =>
        {
            try
            {
                var created = MigrationScaffolder.Create(
                    ResolveDirectory(parseResult.GetValue(migrationsOption)),
                    parseResult.GetValue(nameArgument)!,
                    reversible: !parseResult.GetValue(irreversibleOption),
                    TimeProvider.System);
                foreach (var path in created)
                {
                    Console.Out.WriteLine($"created {path}");
                }

                return 0;
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            {
                Console.Error.WriteLine($"error: {exception.Message}");
                return 1;
            }
        });

        return addCommand;
    }

    private static Command BuildRun()
    {
        var migrationsOption = MigrationsOption();
        var connectionOption = ConnectionOption();
        var commandTimeoutOption = CommandTimeoutOption();

        var runCommand = new Command(
            "run",
            "Apply all pending migrations, each in its own transaction where the provider and the script allow one.")
        {
            migrationsOption,
            connectionOption,
            commandTimeoutOption,
        };
        runCommand.SetAction((parseResult, cancellationToken) => MigrationCli.ExecuteAsync(
            parseResult.GetValue(connectionOption),
            ResolveDirectory(parseResult.GetValue(migrationsOption)),
            createDatabase: true,
            async (connection, ledger, migrations) =>
            {
                var applied = await (parseResult.GetValue(commandTimeoutOption) is { } seconds
                        ? MigrationRunner.RunAsync(
                            connection, ledger, migrations, TimeProvider.System, TimeSpan.FromSeconds(seconds), cancellationToken)
                        : MigrationRunner.RunAsync(connection, ledger, migrations, TimeProvider.System, cancellationToken))
                    .ConfigureAwait(false);
                if (applied.Count == 0)
                {
                    Console.Out.WriteLine("already up to date; no migrations to apply.");
                    return 0;
                }

                foreach (var migration in applied)
                {
                    Console.Out.WriteLine($"applied {migration.Version}_{migration.Name} ({migration.ExecutionMs} ms)");
                }

                Console.Out.WriteLine($"applied {applied.Count} migration(s).");
                return 0;
            },
            cancellationToken));

        return runCommand;
    }

    private static Command BuildRevert()
    {
        var migrationsOption = MigrationsOption();
        var connectionOption = ConnectionOption();
        var commandTimeoutOption = CommandTimeoutOption();

        var revertCommand = new Command("revert", "Revert the most recently applied migration.")
        {
            migrationsOption,
            connectionOption,
            commandTimeoutOption,
        };
        revertCommand.SetAction((parseResult, cancellationToken) => MigrationCli.ExecuteAsync(
            parseResult.GetValue(connectionOption),
            ResolveDirectory(parseResult.GetValue(migrationsOption)),
            createDatabase: false,
            async (connection, ledger, migrations) =>
            {
                var reverted = await (parseResult.GetValue(commandTimeoutOption) is { } seconds
                        ? MigrationRunner.RevertAsync(connection, ledger, migrations, TimeSpan.FromSeconds(seconds), cancellationToken)
                        : MigrationRunner.RevertAsync(connection, ledger, migrations, cancellationToken))
                    .ConfigureAwait(false);
                Console.Out.WriteLine(reverted is null
                    ? "nothing to revert."
                    : $"reverted {reverted.Version}_{reverted.Name}.");
                return 0;
            },
            cancellationToken));

        return revertCommand;
    }

    private static Command BuildStatus()
    {
        var migrationsOption = MigrationsOption();
        var connectionOption = ConnectionOption();

        var statusCommand = new Command("status", "Show each migration's state: applied, pending, out of order, drifted, or missing.")
        {
            migrationsOption,
            connectionOption,
        };
        statusCommand.SetAction((parseResult, cancellationToken) => MigrationCli.ExecuteAsync(
            parseResult.GetValue(connectionOption),
            ResolveDirectory(parseResult.GetValue(migrationsOption)),
            createDatabase: false,
            async (connection, ledger, migrations) =>
            {
                var report = await MigrationRunner
                    .StatusAsync(connection, ledger, migrations, cancellationToken)
                    .ConfigureAwait(false);
                if (report.Count == 0)
                {
                    Console.Out.WriteLine("no migrations.");
                    return 0;
                }

                foreach (var status in report)
                {
                    var appliedOn = status.AppliedOnUtc is { } when
                        ? $"  {when:yyyy-MM-dd HH:mm:ss}Z"
                        : string.Empty;
                    Console.Out.WriteLine(
                        $"{status.Version}_{status.Name}  {StateLabel(status.State)}{appliedOn}");
                }

                return 0;
            },
            cancellationToken));

        return statusCommand;
    }

    /// <summary>The word <c>status</c> prints for a state.</summary>
    internal static string StateLabel(MigrationState state) => state switch
    {
        MigrationState.OutOfOrder => "out of order",
        _ => state.ToString().ToLowerInvariant(),
    };

    private static Option<string?> MigrationsOption() =>
        new("--migrations") { Description = "The migrations directory (default: ./migrations)." };

    private static Option<string?> ConnectionOption() =>
        new("--connection")
        {
            Description =
                $"Connection string or provider URL (default: the {DatabaseUrl.EnvironmentVariable} environment variable).",
        };

    private static Option<int?> CommandTimeoutOption()
    {
        var option = new Option<int?>("--command-timeout")
        {
            Description = "Seconds each migration script may run before it fails (default: no limit).",
        };
        option.Validators.Add(result =>
        {
            // Read from the token: a value that is not a number already has the parser's own error,
            // and asking the result for it would throw.
            if (result.Tokens is [var token]
                && int.TryParse(token.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
                && seconds <= 0)
            {
                result.AddError("--command-timeout must be a positive number of seconds.");
            }
        });
        return option;
    }

    private static string ResolveDirectory(string? migrationsDirectory) =>
        string.IsNullOrWhiteSpace(migrationsDirectory)
            ? Path.Combine(Directory.GetCurrentDirectory(), "migrations")
            : migrationsDirectory;
}
