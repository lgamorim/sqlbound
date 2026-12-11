using System.CommandLine;
using SqlBound.Cli;

var projectOption = new Option<string>("--project")
{
    Description = "The .csproj to prepare, or the directory holding it (default: the current directory, which must hold exactly one .csproj).",
};
var connectionOption = new Option<string?>("--connection")
{
    Description = $"Connection string, sqlserver:// URL, sqlite:// URL, postgresql:// URL, or mysql:// URL (default: the {DatabaseUrl.EnvironmentVariable} environment variable).",
};
var configurationOption = new Option<string?>("--configuration", "-c")
{
    Description = "The build configuration whose #if symbols and references prepare reads, as for dotnet build (default: the project's, normally Debug).",
};
var checkOption = new Option<bool>("--check")
{
    Description = "Verify the committed snapshots instead of writing: exit 2 if any are stale.",
};

var prepareCommand = new Command(
    "prepare",
    "Describe every [SqlQuery]/[SqlExecute] statement against the database and write .sqlbound/ snapshots.")
{
    projectOption,
    connectionOption,
    configurationOption,
    checkOption,
};
prepareCommand.SetAction(async (parseResult, cancellationToken) =>
{
    var databaseValue = parseResult.GetValue(connectionOption)
        ?? Environment.GetEnvironmentVariable(DatabaseUrl.EnvironmentVariable);
    if (string.IsNullOrWhiteSpace(databaseValue))
    {
        Console.Error.WriteLine($"error: set {DatabaseUrl.EnvironmentVariable} or pass --connection.");
        return 1;
    }

    string projectFile;
    try
    {
        projectFile = ProjectFile.Resolve(parseResult.GetValue(projectOption), Directory.GetCurrentDirectory());
    }
    catch (ArgumentException exception)
    {
        Console.Error.WriteLine($"error: {exception.Message}");
        return 1;
    }

    return await PrepareRunner.RunAsync(
        projectFile,
        databaseValue,
        parseResult.GetValue(checkOption),
        parseResult.GetValue(configurationOption),
        Console.Out,
        cancellationToken);
});

var root = new RootCommand("SqlBound: compile-time verified SQL for .NET.")
{
    prepareCommand,
    MigrateCommand.Build(),
    DatabaseCommand.Build(),
};
return await root.Parse(args).InvokeAsync();
