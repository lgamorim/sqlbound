using Microsoft.Data.Sqlite;
using SqlBound.Migrations;

namespace SqlBound.Cli.IntegrationTests;

public sealed class MigrationCliTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("sqlbound-cli-").FullName;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task Should_ReportAnError_When_TheMigrationLockCannotBeTaken()
    {
        var database = Path.Combine(_directory, "app.db");

        var exitCode = await MigrationCli.ExecuteAsync(
            $"sqlite://{database}",
            _directory,
            createDatabase: true,
            (_, _, _) => throw new MigrationLockException("Could not take the migration lock."),
            TestContext.Current.CancellationToken);

        Assert.Equal(1, exitCode);
    }

    [Fact]
    public async Task Should_FailWithoutCreatingTheDatabase_When_StatusTargetsAMissingSqliteFile()
    {
        var database = Path.Combine(_directory, "missing.db");

        var exitCode = await MigrateCommand.Build()
            .Parse(["status", "--connection", $"sqlite://{database}", "--migrations", _directory])
            .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(1, exitCode);
        Assert.False(File.Exists(database));
    }

    [Fact]
    public async Task Should_FailWithoutCreatingTheDatabase_When_RevertTargetsAMissingSqliteFile()
    {
        var database = Path.Combine(_directory, "missing.db");

        var exitCode = await MigrateCommand.Build()
            .Parse(["revert", "--connection", $"sqlite://{database}", "--migrations", _directory])
            .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(1, exitCode);
        Assert.False(File.Exists(database));
    }

    [Theory]
    [InlineData("status")]
    [InlineData("revert")]
    public async Task Should_FailWithoutCreatingTheDatabase_When_AFileUriWithNoModeNamesAMissingFile(string command)
    {
        var database = Path.Combine(_directory, "missing.db");
        var uri = $"file:{database.Replace('\\', '/')}";

        var exitCode = await MigrateCommand.Build()
            .Parse([command, "--connection", $"sqlite://{uri}", "--migrations", _directory])
            .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(1, exitCode);
        Assert.False(File.Exists(database));
    }

    [Fact]
    public async Task Should_ReportStatus_When_StatusTargetsAFileUriThatMayCreateTheDatabase()
    {
        var database = Path.Combine(_directory, "app.db");
        await using (var connection = new SqliteConnection($"Data Source={database}"))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
        }

        // A URI's own mode= is opened as written: forcing read-write under mode=rwc fails to open.
        var uri = $"file:{database.Replace('\\', '/')}?mode=rwc";
        var exitCode = await MigrateCommand.Build()
            .Parse(["status", "--connection", $"sqlite://{uri}", "--migrations", _directory])
            .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(0, exitCode);
    }

    [Fact]
    public async Task Should_ReportStatus_When_StatusTargetsAnExistingSqliteFile()
    {
        var database = Path.Combine(_directory, "app.db");
        await using (var connection = new SqliteConnection($"Data Source={database}"))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
        }

        var exitCode = await MigrateCommand.Build()
            .Parse(["status", "--connection", $"sqlite://{database}", "--migrations", _directory])
            .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(0, exitCode);
    }
}
