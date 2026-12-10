using System.CommandLine;
using SqlBound.Migrations;

namespace SqlBound.Cli;

/// <summary>
/// Builds the <c>database</c> command tree: <c>create</c> and <c>drop</c> for the target database
/// named by the connection string, dispatched to the resolved provider's
/// <see cref="IDatabaseAdmin"/>.
/// </summary>
internal static class DatabaseCommand
{
    public static Command Build()
    {
        var connectionOption = new Option<string?>("--connection")
        {
            Description =
                $"Connection string or provider URL (default: the {DatabaseUrl.EnvironmentVariable} environment variable).",
        };

        var createCommand = new Command("create", "Create the target database if it does not already exist.")
        {
            connectionOption,
        };
        createCommand.SetAction((parseResult, cancellationToken) =>
            RunAsync(parseResult, connectionOption, value => DatabaseRunner.CreateAsync(
                value, Console.Out, Console.Error, cancellationToken)));

        var yesOption = new Option<bool>("--yes", "-y")
        {
            Description = "Drop without asking for confirmation. Required when input is not interactive.",
        };
        var dropCommand = new Command("drop", "Drop the target database if it exists, after asking for confirmation.")
        {
            connectionOption,
            yesOption,
        };
        dropCommand.SetAction((parseResult, cancellationToken) =>
            RunAsync(parseResult, connectionOption, value => DatabaseRunner.DropAsync(
                value,
                parseResult.GetValue(yesOption),
                Console.In,
                inputIsInteractive: !Console.IsInputRedirected,
                Console.Out,
                Console.Error,
                cancellationToken)));

        return new Command("database", "Create or drop the target database.")
        {
            createCommand,
            dropCommand,
        };
    }

    private static Task<int> RunAsync(
        ParseResult parseResult, Option<string?> connectionOption, Func<string, Task<int>> run)
    {
        var databaseValue = parseResult.GetValue(connectionOption)
            ?? Environment.GetEnvironmentVariable(DatabaseUrl.EnvironmentVariable);
        if (string.IsNullOrWhiteSpace(databaseValue))
        {
            Console.Error.WriteLine($"error: set {DatabaseUrl.EnvironmentVariable} or pass --connection.");
            return Task.FromResult(1);
        }

        return run(databaseValue);
    }
}
