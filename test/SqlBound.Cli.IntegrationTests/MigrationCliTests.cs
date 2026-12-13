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
            (_, _, _) => throw new MigrationLockException("Could not take the migration lock."),
            TestContext.Current.CancellationToken);

        Assert.Equal(1, exitCode);
    }
}
