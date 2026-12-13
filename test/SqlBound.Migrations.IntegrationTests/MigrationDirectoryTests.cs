namespace SqlBound.Migrations.IntegrationTests;

/// <summary>
/// Exercises <see cref="MigrationDirectory.Load"/> against a real temp directory. These touch the
/// filesystem (hence integration, not unit), but need no Docker: the pairing and checksum logic is
/// unit-tested in isolation, so this only proves the I/O glue reads and orders files correctly.
/// </summary>
public sealed class MigrationDirectoryTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), $"sqlbound-migrations-{Guid.NewGuid():N}");

    public MigrationDirectoryTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Should_LoadReversibleMigration_When_UpAndDownPresent()
    {
        Write("20260712143000_create_items.up.sql", "CREATE TABLE items (id int);");
        Write("20260712143000_create_items.down.sql", "DROP TABLE items;");

        var migration = Assert.Single(MigrationDirectory.Load(_directory));

        Assert.Equal(20260712143000, migration.Version);
        Assert.Equal("create_items", migration.Name);
        Assert.Equal("CREATE TABLE items (id int);", migration.UpScript);
        Assert.Equal("DROP TABLE items;", migration.DownScript);
        Assert.True(migration.IsReversible);
        Assert.Equal(MigrationChecksum.Compute("CREATE TABLE items (id int);"), migration.Checksum);
    }

    [Fact]
    public void Should_LoadIrreversibleMigration_When_OnlyUpPresent()
    {
        Write("20260712143000_backfill.up.sql", "UPDATE items SET name = 'x';");

        var migration = Assert.Single(MigrationDirectory.Load(_directory));

        Assert.Null(migration.DownScript);
        Assert.False(migration.IsReversible);
    }

    [Fact]
    public void Should_OrderByVersion_When_MultipleMigrationsPresent()
    {
        Write("20260712150000_second.up.sql", "SELECT 2;");
        Write("20260712143000_first.up.sql", "SELECT 1;");

        var migrations = MigrationDirectory.Load(_directory);

        Assert.Equal([20260712143000, 20260712150000], migrations.Select(migration => migration.Version));
    }

    [Theory]
    [InlineData("create-items")]
    [InlineData("create items")]
    [InlineData("{0}")]
    public void Should_Throw_When_AMigrationNameIsNotASlugOfAtMostTwoHundredCharacters(string template)
    {
        var name = string.Format(System.Globalization.CultureInfo.InvariantCulture, template, new string('a', 201));
        Write($"20260712143000_{name}.up.sql", "SELECT 1;");

        var exception = Assert.Throws<MigrationFormatException>(() => MigrationDirectory.Load(_directory));

        Assert.Contains("[A-Za-z0-9_]", exception.Message);
    }

    [Theory]
    [InlineData("--sqlbound:no-transaction", "down")]
    [InlineData("-- SQLBOUND:no-transaction", "down")]
    [InlineData("-- sqlbound: no-transaction", "down")]
    [InlineData("-- sqlbound :no-transaction", "down")]
    [InlineData("-- sqlbound:notransaction", "down")]
    [InlineData("-- sqlbound:no-transactions", "down")]
    [InlineData("--sqlbound:no-transaction", "up")]
    [InlineData("-- sqlbound:notransaction", "up")]
    public void Should_Throw_When_AScriptStartsWithAnUnknownSqlboundDirective(string firstLine, string direction)
    {
        var upFirstLine = direction == "up" ? $"{firstLine}\n" : "";
        var downFirstLine = direction == "down" ? $"{firstLine}\n" : "";
        Write("20260712143000_create_items.up.sql", $"{upFirstLine}CREATE TABLE items (id int);");
        Write("20260712143000_create_items.down.sql", $"{downFirstLine}DROP TABLE items;");

        var exception = Assert.Throws<MigrationFormatException>(() => MigrationDirectory.Load(_directory));

        Assert.Contains($"20260712143000_create_items.{direction}.sql", exception.Message);
        Assert.Contains("-- sqlbound:no-transaction", exception.Message);
    }

    [Theory]
    [InlineData("-- sqlbound:no-transaction")]
    [InlineData("-- sqlbound is the migration tool")]
    [InlineData("-- created by sqlbound: see the docs")]
    public void Should_Load_When_TheFirstLineIsTheHeaderOrAPlainComment(string firstLine)
    {
        Write("20260712143000_create_items.up.sql", $"{firstLine}\nCREATE TABLE items (id int);");

        Assert.Single(MigrationDirectory.Load(_directory));
    }

    [Theory]
    [InlineData("020260712143000_create_items.down.sql")]
    [InlineData("1_create_items.down.sql")]
    [InlineData("202607121430000_create_items.down.sql")]
    public void Should_Throw_When_AVersionIsNotFourteenDigits(string downFileName)
    {
        Write("20260712143000_create_items.up.sql", "CREATE TABLE items (id int);");
        Write(downFileName, "DROP TABLE items;");

        var exception = Assert.Throws<MigrationFormatException>(() => MigrationDirectory.Load(_directory));

        Assert.Contains(downFileName, exception.Message);
        Assert.Contains("14-digit", exception.Message);
    }

    [Fact]
    public void Should_ReturnEmpty_When_DirectoryHasNoMigrations()
    {
        Write("README.md", "not a migration");

        Assert.Empty(MigrationDirectory.Load(_directory));
    }

    [Fact]
    public void Should_ThrowMigrationFormatException_When_DownHasNoMatchingUp()
    {
        Write("20260712143000_create_items.down.sql", "DROP TABLE items;");

        Assert.Throws<MigrationFormatException>(() => MigrationDirectory.Load(_directory));
    }

    [Fact]
    public void Should_ThrowDirectoryNotFoundException_When_DirectoryMissing()
    {
        Assert.Throws<DirectoryNotFoundException>(
            () => MigrationDirectory.Load(Path.Combine(_directory, "does-not-exist")));
    }

    private void Write(string fileName, string content) =>
        File.WriteAllText(Path.Combine(_directory, fileName), content);
}
