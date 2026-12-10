using Microsoft.Data.SqlClient;

namespace SqlBound.SqlServer.IntegrationTests;

/// <summary>
/// Exercises <see cref="SqlServerDatabaseAdmin"/> against the shared container. Each test targets a
/// uniquely named database so the create/drop lifecycle does not collide with any other test.
/// </summary>
public sealed class SqlServerDatabaseAdminTests(SqlServerFixture fixture)
{
    [Fact]
    public async Task Should_CreateThenDropDatabase_When_TargetNamed()
    {
        var name = UniqueDatabaseName();
        var connectionString = ConnectionStringFor(name);
        var admin = new SqlServerDatabaseAdmin();

        await admin.CreateAsync(connectionString, TestContext.Current.CancellationToken);
        Assert.True(await DatabaseExistsAsync(name));

        await admin.DropAsync(connectionString, TestContext.Current.CancellationToken);
        Assert.False(await DatabaseExistsAsync(name));
    }

    [Fact]
    public async Task Should_NotThrow_When_CreateCalledForExistingDatabase()
    {
        var name = UniqueDatabaseName();
        var connectionString = ConnectionStringFor(name);
        var admin = new SqlServerDatabaseAdmin();

        try
        {
            await admin.CreateAsync(connectionString, TestContext.Current.CancellationToken);
            await admin.CreateAsync(connectionString, TestContext.Current.CancellationToken);
            Assert.True(await DatabaseExistsAsync(name));
        }
        finally
        {
            await admin.DropAsync(connectionString, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task Should_NotThrow_When_DropCalledForMissingDatabase()
    {
        var connectionString = ConnectionStringFor(UniqueDatabaseName());

        await new SqlServerDatabaseAdmin().DropAsync(connectionString, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(129)]
    [InlineData(130)]
    public async Task Should_ThrowArgumentException_When_NameIsLongerThan128Characters(int length)
    {
        // QUOTENAME returns NULL for input over 128 characters, and EXEC(NULL) succeeds doing
        // nothing, so without a guard create reported success and created nothing.
        var name = UniqueDatabaseName().PadRight(length, 'x');
        var connectionString = ConnectionStringFor(name);

        await Assert.ThrowsAsync<ArgumentException>(
            () => new SqlServerDatabaseAdmin().CreateAsync(connectionString, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(
            () => new SqlServerDatabaseAdmin().DropAsync(connectionString, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(124)]
    [InlineData(128)]
    public async Task Should_RefuseToCreate_When_NameIsTooLongForTheDerivedLogFileName(int length)
    {
        var connectionString = ConnectionStringFor(UniqueDatabaseName().PadRight(length, 'x'));

        var exception = await Assert.ThrowsAsync<ArgumentException>(
            () => new SqlServerDatabaseAdmin().CreateAsync(connectionString, TestContext.Current.CancellationToken));

        Assert.Contains("123", exception.Message);
    }

    [Fact]
    public async Task Should_NotThrow_When_DroppingAMissingDatabaseWithA128CharacterName()
    {
        var connectionString = ConnectionStringFor(UniqueDatabaseName().PadRight(128, 'x'));

        await new SqlServerDatabaseAdmin().DropAsync(connectionString, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Should_CreateDatabase_When_NameIsExactly123Characters()
    {
        var name = UniqueDatabaseName().PadRight(123, 'x');
        var connectionString = ConnectionStringFor(name);
        var admin = new SqlServerDatabaseAdmin();

        try
        {
            await admin.CreateAsync(connectionString, TestContext.Current.CancellationToken);
            Assert.True(await DatabaseExistsAsync(name));
        }
        finally
        {
            await admin.DropAsync(connectionString, TestContext.Current.CancellationToken);
        }

        Assert.False(await DatabaseExistsAsync(name));
    }

    [Fact]
    public async Task Should_LeaveDatabaseMultiUser_When_DropFails()
    {
        // A database snapshot makes DROP DATABASE fail after SINGLE_USER has been set, the same
        // position as an application taking the single connection slot in between.
        var name = UniqueDatabaseName();
        var snapshot = $"{name}_snapshot";
        var connectionString = ConnectionStringFor(name);
        var admin = new SqlServerDatabaseAdmin();
        await admin.CreateAsync(connectionString, TestContext.Current.CancellationToken);
        await ExecuteAsync(
            $"""
            DECLARE @data nvarchar(260), @logical sysname;
            SELECT @data = physical_name, @logical = name
            FROM sys.master_files WHERE database_id = DB_ID(N'{name}') AND type = 0;
            DECLARE @file nvarchar(260) = LEFT(@data, LEN(@data) - CHARINDEX(N'/', REVERSE(@data)) + 1) + N'{snapshot}.ss';
            DECLARE @sql nvarchar(max) = N'CREATE DATABASE {snapshot} ON (NAME = ' + QUOTENAME(@logical)
                + N', FILENAME = ' + QUOTENAME(@file, N'''') + N') AS SNAPSHOT OF {name};';
            EXEC(@sql);
            """);

        try
        {
            await Assert.ThrowsAsync<SqlException>(
                () => admin.DropAsync(connectionString, TestContext.Current.CancellationToken));

            Assert.Equal(
                "MULTI_USER",
                await ScalarAsync($"SELECT user_access_desc FROM sys.databases WHERE name = N'{name}';"));
        }
        finally
        {
            await ExecuteAsync($"DROP DATABASE {snapshot};");
            await admin.DropAsync(connectionString, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task Should_NotThrow_When_CreatesRunConcurrently()
    {
        // Callers released together all pass the DB_ID check; the losers' CREATE DATABASE fails,
        // mostly with a broken connection ("A severe error occurred") and sometimes with 1801.
        const int callers = 8;
        for (var round = 0; round < 30; round++)
        {
            var name = UniqueDatabaseName();
            var connectionString = ConnectionStringFor(name);
            var admin = new SqlServerDatabaseAdmin();
            using var start = new Barrier(callers);

            try
            {
                await Task.WhenAll(Enumerable.Range(0, callers).Select(_ => Task.Run(async () =>
                {
                    start.SignalAndWait(TestContext.Current.CancellationToken);
                    await admin.CreateAsync(connectionString, TestContext.Current.CancellationToken);
                })));

                Assert.True(await DatabaseExistsAsync(name));
            }
            finally
            {
                SqlConnection.ClearAllPools();
                await admin.DropAsync(connectionString, TestContext.Current.CancellationToken);
            }
        }
    }

    [Fact]
    public async Task Should_Succeed_When_CreateFindsTheDatabaseAlreadyCreatedByAnotherSession()
    {
        // A login without VIEW ANY DATABASE gets NULL from DB_ID for a database it does not own,
        // so its CREATE DATABASE meets an existing database (error 1801): the same position as a
        // concurrent create that won the race between the DB_ID check and the CREATE.
        var name = UniqueDatabaseName();
        var login = $"sqlbound_creator_{Guid.NewGuid():N}";
        const string password = "Cr3ate-0nly!Pass";
        var admin = new SqlServerDatabaseAdmin();
        await admin.CreateAsync(ConnectionStringFor(name), TestContext.Current.CancellationToken);
        await ExecuteAsync(
            $"""
            CREATE LOGIN {login} WITH PASSWORD = N'{password}', CHECK_POLICY = OFF;
            GRANT CREATE ANY DATABASE TO {login};
            DENY VIEW ANY DATABASE TO {login};
            """);
        var restricted = new SqlConnectionStringBuilder(ConnectionStringFor(name))
        {
            UserID = login,
            Password = password,
        }.ConnectionString;

        try
        {
            await admin.CreateAsync(restricted, TestContext.Current.CancellationToken);

            Assert.True(await DatabaseExistsAsync(name));
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await ExecuteAsync($"DROP LOGIN {login};");
            await admin.DropAsync(ConnectionStringFor(name), TestContext.Current.CancellationToken);
        }
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private async Task<object?> ScalarAsync(string sql)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
    }

    private static string UniqueDatabaseName() => $"sqlbound_admin_{Guid.NewGuid():N}";

    private string ConnectionStringFor(string database) =>
        new SqlConnectionStringBuilder(fixture.GetConnectionString()) { InitialCatalog = database }.ConnectionString;

    private async Task<bool> DatabaseExistsAsync(string name)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT DB_ID(@name);";
        command.Parameters.AddWithValue("@name", name);
        return await command.ExecuteScalarAsync(TestContext.Current.CancellationToken) is not (null or DBNull);
    }
}
