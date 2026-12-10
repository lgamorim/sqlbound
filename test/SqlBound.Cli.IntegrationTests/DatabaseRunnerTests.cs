using Microsoft.Data.Sqlite;

namespace SqlBound.Cli.IntegrationTests;

/// <summary>
/// Exercises <see cref="DatabaseRunner"/> end to end against a real SQLite file: <c>drop</c> asks
/// before it destroys anything, refuses to run unattended without <c>--yes</c>, and <c>create</c>
/// never asks. SQLite is embedded, so these need no Docker.
/// </summary>
public sealed class DatabaseRunnerTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("sqlbound-database-runner-tests-");
    private readonly string _databasePath;

    public DatabaseRunnerTests()
    {
        _databasePath = Path.Combine(_directory.FullName, "app.db");
        // Unpooled: drop clears only its own connection string's pool, and a pooled handle opened
        // under another string would keep the file locked on Windows.
        using var connection = new SqliteConnection($"Data Source={_databasePath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE items (id INTEGER NOT NULL PRIMARY KEY);";
        command.ExecuteNonQuery();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _directory.Delete(recursive: true);
    }

    [Fact]
    public async Task Should_DropWithoutPrompting_When_YesIsPassed()
    {
        await using var output = new StringWriter();
        await using var error = new StringWriter();

        var exitCode = await DatabaseRunner.DropAsync(
            Url, yes: true, TextReader.Null, inputIsInteractive: false, output, error, Token);

        Assert.Equal(0, exitCode);
        Assert.False(File.Exists(_databasePath));
        Assert.DoesNotContain("[y/N]", output.ToString());
        Assert.Contains("is dropped", output.ToString());
    }

    [Fact]
    public async Task Should_RefuseAndKeepTheDatabase_When_InputIsNotInteractiveAndYesIsAbsent()
    {
        await using var output = new StringWriter();
        await using var error = new StringWriter();

        var exitCode = await DatabaseRunner.DropAsync(
            Url, yes: false, new StringReader("y\n"), inputIsInteractive: false, output, error, Token);

        Assert.Equal(1, exitCode);
        Assert.True(File.Exists(_databasePath));
        Assert.Contains("--yes", error.ToString());
        Assert.Contains(_databasePath, error.ToString());
    }

    [Theory]
    [InlineData("y\n")]
    [InlineData("Y\n")]
    [InlineData("yes\n")]
    [InlineData("  Yes  \n")]
    public async Task Should_Drop_When_TheUserConfirms(string answer)
    {
        await using var output = new StringWriter();
        await using var error = new StringWriter();

        var exitCode = await DatabaseRunner.DropAsync(
            Url, yes: false, new StringReader(answer), inputIsInteractive: true, output, error, Token);

        // The prompt goes to stderr, so it stays visible when stdout is redirected to a file.
        Assert.Equal(0, exitCode);
        Assert.False(File.Exists(_databasePath));
        Assert.Contains($"Drop sqlite database file '{_databasePath}'?", error.ToString());
        Assert.Contains("[y/N]", error.ToString());
        Assert.DoesNotContain("[y/N]", output.ToString());
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("n\n")]
    [InlineData("no\n")]
    [InlineData("yep\n")]
    [InlineData("")]
    public async Task Should_KeepTheDatabase_When_TheUserDoesNotConfirm(string answer)
    {
        await using var output = new StringWriter();
        await using var error = new StringWriter();

        var exitCode = await DatabaseRunner.DropAsync(
            Url, yes: false, new StringReader(answer), inputIsInteractive: true, output, error, Token);

        Assert.Equal(1, exitCode);
        Assert.True(File.Exists(_databasePath));
        Assert.Contains("cancelled", error.ToString());
    }

    [Fact]
    public async Task Should_CreateWithoutPrompting_When_InputIsNotInteractive()
    {
        var path = Path.Combine(_directory.FullName, "new.db");
        await using var output = new StringWriter();
        await using var error = new StringWriter();

        var exitCode = await DatabaseRunner.CreateAsync(
            $"sqlite://{path.Replace('\\', '/')}", output, error, Token);

        Assert.Equal(0, exitCode);
        Assert.True(File.Exists(path));
        Assert.Contains("is ready", output.ToString());
    }

    [Theory]
    [InlineData("sqlite://", true)]
    [InlineData("sqlite://", false)]
    [InlineData("sqlite://  ", true)]
    [InlineData("sqlite://  ", false)]
    public async Task Should_ReportAnError_When_TheUrlIsInvalid(string url, bool yes)
    {
        await using var output = new StringWriter();
        await using var error = new StringWriter();

        var exitCode = await DatabaseRunner.DropAsync(
            url, yes, new StringReader("y\n"), inputIsInteractive: true, output, error, Token);

        Assert.Equal(1, exitCode);
        Assert.StartsWith("error:", error.ToString());
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Url => $"sqlite://{_databasePath.Replace('\\', '/')}";
}
