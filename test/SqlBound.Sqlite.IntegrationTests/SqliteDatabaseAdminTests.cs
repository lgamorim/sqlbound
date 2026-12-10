using Microsoft.Data.Sqlite;

namespace SqlBound.Sqlite.IntegrationTests;

/// <summary>
/// Exercises <see cref="SqliteDatabaseAdmin"/>: for SQLite, creating a database materializes its
/// file and dropping it deletes the file. Some tests read or set process-wide state (the driver's
/// connection pools, the <c>DataDirectory</c> setting), so the class runs apart from the others.
/// </summary>
[Collection(nameof(SqliteDatabaseAdminTests))]
public sealed class SqliteDatabaseAdminTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"sqlbound-admin-{Guid.NewGuid():N}.db");
    private readonly string _otherPath = Path.Combine(Path.GetTempPath(), $"sqlbound-admin-other-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var path in new[] { _path, $"{_path}-journal", $"{_path}-wal", $"{_path}-shm", _otherPath })
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public async Task Should_CreateDatabaseFile_When_Create()
    {
        await new SqliteDatabaseAdmin().CreateAsync(ConnectionString, Token);

        Assert.True(File.Exists(_path));
    }

    [Fact]
    public async Task Should_DeleteDatabaseFile_When_Drop()
    {
        await new SqliteDatabaseAdmin().CreateAsync(ConnectionString, Token);

        await new SqliteDatabaseAdmin().DropAsync(ConnectionString, Token);

        Assert.False(File.Exists(_path));
    }

    [Fact]
    public async Task Should_DeleteWalAndShmSidecarFiles_When_Drop()
    {
        // A crashed process can leave the WAL sidecars behind even after every connection is
        // gone; a drop that keeps them would poison the next database created at the same path.
        await new SqliteDatabaseAdmin().CreateAsync(ConnectionString, Token);
        File.WriteAllText($"{_path}-wal", "");
        File.WriteAllText($"{_path}-shm", "");

        await new SqliteDatabaseAdmin().DropAsync(ConnectionString, Token);

        Assert.False(File.Exists($"{_path}-wal"));
        Assert.False(File.Exists($"{_path}-shm"));
    }

    [Fact]
    public async Task Should_DeleteRollbackJournal_When_Drop()
    {
        // The default journal mode (DELETE) leaves a hot -journal behind after a crash, and SQLite
        // would roll it into the next database created at the same path.
        await new SqliteDatabaseAdmin().CreateAsync(ConnectionString, Token);
        File.WriteAllText($"{_path}-journal", "");

        await new SqliteDatabaseAdmin().DropAsync(ConnectionString, Token);

        Assert.False(File.Exists($"{_path}-journal"));
    }

    [Theory]
    [InlineData("{ \"Logging\": {} }")]
    [InlineData("SQLite format 2 is not a database")]
    public async Task Should_RefuseAndKeepTheFile_When_DroppingAFileThatIsNotASqliteDatabase(string content)
    {
        File.WriteAllText(_path, content);

        var exception = await Assert.ThrowsAsync<ArgumentException>(
            () => new SqliteDatabaseAdmin().DropAsync(ConnectionString, Token));

        Assert.True(File.Exists(_path));
        Assert.Equal(content, File.ReadAllText(_path));
        Assert.Contains("not a SQLite database", exception.Message);
    }

    [Fact]
    public async Task Should_Refuse_When_CreatingOverAFileThatIsNotASqliteDatabase()
    {
        File.WriteAllText(_path, "{ \"Logging\": {} }");

        var exception = await Assert.ThrowsAsync<ArgumentException>(
            () => new SqliteDatabaseAdmin().CreateAsync(ConnectionString, Token));

        Assert.Contains("not a SQLite database", exception.Message);
    }

    [Fact]
    public async Task Should_DeleteTheFileTheDriverOpens_When_DataSourceIsAFileUri()
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = new Uri(_path).AbsoluteUri,
        }.ConnectionString;
        await new SqliteDatabaseAdmin().CreateAsync(connectionString, Token);
        Assert.True(File.Exists(_path));

        await new SqliteDatabaseAdmin().DropAsync(connectionString, Token);

        Assert.False(File.Exists(_path));
    }

    [Fact]
    public async Task Should_DeleteTheFileTheDriverOpens_When_DataSourceUsesDataDirectory()
    {
        AppDomain.CurrentDomain.SetData("DataDirectory", Path.GetDirectoryName(_path));
        try
        {
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = $"|DataDirectory|{Path.GetFileName(_path)}",
            }.ConnectionString;
            await new SqliteDatabaseAdmin().CreateAsync(connectionString, Token);
            Assert.True(File.Exists(_path));

            await new SqliteDatabaseAdmin().DropAsync(connectionString, Token);

            Assert.False(File.Exists(_path));
        }
        finally
        {
            AppDomain.CurrentDomain.SetData("DataDirectory", null);
        }
    }

    [Theory]
    [InlineData("Data Source=:memory:")]
    [InlineData("Data Source=shared;Mode=Memory")]
    [InlineData("Data Source=file::memory:")]
    [InlineData("Data Source=file:shared?mode=memory")]
    [InlineData("Data Source=file:shared?cache=shared&mode=memory")]
    [InlineData("Data Source=file:shared?mode=%6Demory")]
    [InlineData("Data Source=file:shared?mode=memor%79")]
    [InlineData("Data Source=file:shared?%6Dode=memory")]
    [InlineData("Data Source=file:shared?mode=memory#fragment")]
    [InlineData("Data Source=file:shared?mode=memory%00")]
    [InlineData("Data Source=file:shared?mode=memory%00x")]
    public async Task Should_ThrowArgumentException_When_TargetIsInMemory(string connectionString)
    {
        // A real database sits on disk under the in-memory name, so a target wrongly taken for a
        // file would delete it.
        var shared = Path.Combine(Directory.GetCurrentDirectory(), "shared");
        await using (var connection = new SqliteConnection($"Data Source={shared};Pooling=False"))
        {
            await connection.OpenAsync(Token);
            await using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE kept (id INTEGER);";
            await command.ExecuteNonQueryAsync(Token);
        }

        try
        {
            var drop = await Assert.ThrowsAsync<ArgumentException>(
                () => new SqliteDatabaseAdmin().DropAsync(connectionString, Token));
            var create = await Assert.ThrowsAsync<ArgumentException>(
                () => new SqliteDatabaseAdmin().CreateAsync(connectionString, Token));
            Assert.Contains("in-memory", drop.Message);
            Assert.Contains("in-memory", create.Message);
            Assert.True(File.Exists(shared));
        }
        finally
        {
            File.Delete(shared);
        }
    }

    [Fact]
    public async Task Should_KeepTheFile_When_DropIsCancelled()
    {
        await new SqliteDatabaseAdmin().CreateAsync(ConnectionString, Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new SqliteDatabaseAdmin().DropAsync(ConnectionString, new CancellationToken(canceled: true)));

        Assert.True(File.Exists(_path));
    }

    [Fact]
    public async Task Should_LeaveNoFile_When_DropOfAMissingDatabaseIsCancelledMidway()
    {
        // A file: URI that may create is opened as given, which creates a missing file; a cancel
        // that lands after that open must not leave the new empty file behind.
        var connectionString = new SqliteConnectionStringBuilder { DataSource = new Uri(_path).AbsoluteUri }.ConnectionString;
        var random = new Random(32);

        for (var attempt = 0; attempt < 500; attempt++)
        {
            using var cancellation = new CancellationTokenSource();
            var drop = Task.Run(() => new SqliteDatabaseAdmin().DropAsync(connectionString, cancellation.Token));
            Thread.SpinWait(random.Next(0, 20_000));
            await cancellation.CancelAsync();
            try
            {
                await drop;
            }
            catch (OperationCanceledException)
            {
            }

            Assert.False(File.Exists(_path), $"A cancelled drop left an empty file (attempt {attempt}).");
        }
    }

    [Theory]
    [InlineData("Data Source=FILE:shared")]
    [InlineData("Data Source=FILE:shared?mode=memory")]
    [InlineData("Data Source=File:shared")]
    public async Task Should_TreatTheDataSourceAsAPlainPath_When_TheSchemeIsNotLowerCaseFile(string connectionString)
    {
        // SQLite reads only a lower-case "file:" as a URI, so anything else is a plain path,
        // opened without creating.
        var shared = Path.Combine(Directory.GetCurrentDirectory(), "shared");
        var scheme = Path.Combine(Directory.GetCurrentDirectory(), connectionString["Data Source=".Length..].Split(':')[0]);
        await using (var connection = new SqliteConnection($"Data Source={shared};Pooling=False"))
        {
            await connection.OpenAsync(Token);
            await using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE kept (id INTEGER);";
            await command.ExecuteNonQueryAsync(Token);
        }

        try
        {
            await new SqliteDatabaseAdmin().DropAsync(connectionString, Token);

            Assert.True(File.Exists(shared));
            Assert.False(File.Exists(scheme));
        }
        finally
        {
            File.Delete(shared);
            File.Delete(scheme);
        }
    }

    [Fact]
    public async Task Should_KeepOtherDatabasesPooledConnections_When_Drop()
    {
        // An idle pooled connection keeps its file open, and Windows refuses to delete an open
        // file, so a delete that fails shows the other database's pool survived the drop.
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows refuses to delete an open file.");
        var other = new SqliteConnectionStringBuilder { DataSource = _otherPath }.ConnectionString;
        await using (var connection = new SqliteConnection(other))
        {
            await connection.OpenAsync(Token);
        }

        await new SqliteDatabaseAdmin().CreateAsync(ConnectionString, Token);
        await new SqliteDatabaseAdmin().DropAsync(ConnectionString, Token);

        Assert.Throws<IOException>(() => File.Delete(_otherPath));
    }

    [Fact]
    public async Task Should_DeleteADamagedDatabase_When_ItsHeaderIsIntact()
    {
        // A database with a valid header but a corrupt body is still a database to drop.
        await CreateWithDataAsync();
        await using (var file = new FileStream(_path, FileMode.Open, FileAccess.Write))
        {
            file.Position = 100;
            await file.WriteAsync(Enumerable.Repeat((byte)0xFF, 4000).ToArray(), Token);
        }

        await new SqliteDatabaseAdmin().DropAsync(ConnectionString, Token);

        Assert.False(File.Exists(_path));
    }

    [Fact]
    public async Task Should_DeleteATruncatedDatabase_When_ItsHeaderIsIntact()
    {
        await CreateWithDataAsync();
        await using (var file = new FileStream(_path, FileMode.Open, FileAccess.Write))
        {
            file.SetLength(700);
        }

        await new SqliteDatabaseAdmin().DropAsync(ConnectionString, Token);

        Assert.False(File.Exists(_path));
    }

    [Fact]
    public async Task Should_DeleteLeftoverSidecars_When_TheDatabaseFileIsAlreadyGone()
    {
        // A drop that deleted the file but failed on a locked sidecar is retried; the retry must
        // still clear the sidecars before a new database is created at the same path.
        File.WriteAllText($"{_path}-journal", "");
        File.WriteAllText($"{_path}-wal", "");
        File.WriteAllText($"{_path}-shm", "");

        await new SqliteDatabaseAdmin().DropAsync(ConnectionString, Token);

        Assert.False(File.Exists($"{_path}-journal"));
        Assert.False(File.Exists($"{_path}-wal"));
        Assert.False(File.Exists($"{_path}-shm"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Should_Throw_When_ThePathExistsButCannotBeOpened(bool asFileUri)
    {
        // A directory stands in for any file SQLite cannot open (permissions, a sharing lock):
        // drop must not report it dropped.
        Directory.CreateDirectory(_path);
        try
        {
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = asFileUri ? new Uri(_path).AbsoluteUri : _path,
            }.ConnectionString;

            await Assert.ThrowsAsync<SqliteException>(
                () => new SqliteDatabaseAdmin().DropAsync(connectionString, Token));

            Assert.True(Directory.Exists(_path));
        }
        finally
        {
            Directory.Delete(_path);
        }
    }

    [Theory]
    [InlineData("?mode=rwc")]
    [InlineData("?mode=rw")]
    [InlineData("?mode=ro")]
    [InlineData("?cache=shared&mode=rwc")]
    [InlineData("?mode=rwc#fragment")]
    [InlineData("?%6Dode=rw%63")]
    public async Task Should_DropTheFile_When_TheFileUriNamesItsOwnAccessMode(string query)
    {
        // Drop opens a file: URI as given, so its own mode= decides how, existing file or not.
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = new Uri(_path).AbsoluteUri + query,
        }.ConnectionString;
        await CreateWithDataAsync();

        await new SqliteDatabaseAdmin().DropAsync(connectionString, Token);
        await new SqliteDatabaseAdmin().DropAsync(connectionString, Token);

        Assert.False(File.Exists(_path));
    }

    [Fact]
    public async Task Should_NotThrow_When_DropCalledForAMissingFileUri()
    {
        var connectionString = new SqliteConnectionStringBuilder { DataSource = new Uri(_path).AbsoluteUri }.ConnectionString;

        await new SqliteDatabaseAdmin().DropAsync(connectionString, Token);
    }

    [Fact]
    public async Task Should_NotThrow_When_DropCalledForMissingFile()
    {
        await new SqliteDatabaseAdmin().DropAsync(ConnectionString, Token);
    }

    [Fact]
    public async Task Should_ThrowArgumentException_When_ConnectionStringNamesNoDataSource()
    {
        await Assert.ThrowsAsync<ArgumentException>(
            () => new SqliteDatabaseAdmin().CreateAsync(new SqliteConnectionStringBuilder().ConnectionString, Token));
    }

    private async Task CreateWithDataAsync()
    {
        await using var connection = new SqliteConnection($"{ConnectionString};Pooling=False");
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "CREATE TABLE items (id INTEGER PRIMARY KEY, name TEXT); "
            + "WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 500) "
            + "INSERT INTO items (name) SELECT printf('item %d', i) FROM n;";
        await command.ExecuteNonQueryAsync(Token);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string ConnectionString => new SqliteConnectionStringBuilder { DataSource = _path }.ConnectionString;
}

/// <summary>Runs <see cref="SqliteDatabaseAdminTests"/> with no other test class alongside it.</summary>
[CollectionDefinition(nameof(SqliteDatabaseAdminTests), DisableParallelization = true)]
public sealed class SqliteDatabaseAdminTestsCollection;
