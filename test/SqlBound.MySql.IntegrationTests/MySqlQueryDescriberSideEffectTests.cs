using MySqlConnector;
using SqlBound.Introspection;

namespace SqlBound.MySql.IntegrationTests;

/// <summary>
/// Describing a statement must never run it: <c>prepare</c> describes every query in a project
/// against a real database, often a developer's own, so a describe that executed a
/// <c>DELETE</c> would destroy data.
/// </summary>
public sealed class MySqlQueryDescriberSideEffectTests(MySqlFixture fixture)
{
    [Theory]
    [InlineData("DELETE FROM {0}")]
    [InlineData("DELETE FROM {0} WHERE id = @id")]
    [InlineData("UPDATE {0} SET name = 'changed'")]
    [InlineData("UPDATE {0} SET name = @name WHERE id = @id")]
    [InlineData("INSERT INTO {0} (id, name) VALUES (3, 'three')")]
    [InlineData("REPLACE INTO {0} (id, name) VALUES (1, 'replaced')")]
    [InlineData("TRUNCATE TABLE {0}")]
    [InlineData("DROP TABLE {0}")]
    [InlineData("/* leading comment */ DELETE FROM {0}")]
    [InlineData("-- leading comment\nDELETE FROM {0}")]
    [InlineData("# leading comment\nDELETE FROM {0}")]
    [InlineData("/*!50000 DELETE FROM {0} */")]
    [InlineData("WITH doomed AS (SELECT id FROM {0}) DELETE FROM {0} WHERE id IN (SELECT id FROM doomed)")]
    [InlineData("DELETE FROM {0} WHERE name <> 'x; SELECT 1'")]
    [InlineData("DELETE FROM {0} /* ; SELECT id FROM {0} */")]
    public async Task Should_LeaveRowsUnchanged_When_DescribingDataChangingStatement(string template)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        var table = await CreateSeededTableAsync(connection);

        var description = await new MySqlQueryDescriber().DescribeAsync(
            connection, string.Format(template, table), TestContext.Current.CancellationToken);

        Assert.Empty(description.Columns);
        Assert.Equal(["1:one", "2:two"], await ReadRowsAsync(connection, table));
    }

    [Fact]
    public async Task Should_LeaveRowsUnchanged_When_CalledProcedureWritesToNonTransactionalTable()
    {
        await using var connection = await fixture.OpenConnectionAsync();
        var table = await CreateSeededTableAsync(connection, engine: "MyISAM");
        var procedure = await CreateProcedureAsync(connection, $"DELETE FROM {table}");

        var description = await new MySqlQueryDescriber().DescribeAsync(
            connection, $"CALL {procedure}()", TestContext.Current.CancellationToken);

        Assert.Empty(description.Columns);
        Assert.Equal(["1:one", "2:two"], await ReadRowsAsync(connection, table));
    }

    [Fact]
    public async Task Should_LeaveRowsUnchanged_When_CalledProcedureWrites()
    {
        await using var connection = await fixture.OpenConnectionAsync();
        var table = await CreateSeededTableAsync(connection);
        var procedure = await CreateProcedureAsync(connection, $"DELETE FROM {table}");

        var description = await new MySqlQueryDescriber().DescribeAsync(
            connection, $"CALL {procedure}()", TestContext.Current.CancellationToken);

        Assert.Empty(description.Columns);
        Assert.Equal(["1:one", "2:two"], await ReadRowsAsync(connection, table));
    }

    [Fact]
    public async Task Should_DescribeNoColumns_When_CalledProcedureWritesBeforeSelecting()
    {
        await using var connection = await fixture.OpenConnectionAsync();
        var table = await CreateSeededTableAsync(connection);
        var procedure = await CreateProcedureAsync(
            connection, $"BEGIN DELETE FROM {table}; SELECT id, name FROM {table}; END");

        var description = await new MySqlQueryDescriber().DescribeAsync(
            connection, $"CALL {procedure}()", TestContext.Current.CancellationToken);

        // MySQL rejects the write before any result set exists, so nothing can be described.
        Assert.Empty(description.Columns);
        Assert.Equal(["1:one", "2:two"], await ReadRowsAsync(connection, table));
    }

    [Fact]
    public async Task Should_DescribeColumns_When_CalledProcedureSelectsBeforeWriting()
    {
        await using var connection = await fixture.OpenConnectionAsync();
        var table = await CreateSeededTableAsync(connection);
        var procedure = await CreateProcedureAsync(
            connection, $"BEGIN SELECT id, name FROM {table}; DELETE FROM {table}; END");

        var description = await new MySqlQueryDescriber().DescribeAsync(
            connection, $"CALL {procedure}()", TestContext.Current.CancellationToken);

        Assert.Equal(["id", "name"], description.Columns.Select(column => column.Name));
        Assert.Equal(["1:one", "2:two"], await ReadRowsAsync(connection, table));
    }

    [Fact]
    public async Task Should_ThrowDescribeException_When_SelectCallsAWritingFunction()
    {
        await using var connection = await OpenRootConnectionAsync();
        var table = await CreateSeededTableAsync(connection);
        var function = $"side_effect_fn_{Guid.NewGuid():N}";
        await ExecuteAsync(
            connection,
            $"CREATE FUNCTION {function}() RETURNS INT DETERMINISTIC MODIFIES SQL DATA BEGIN DELETE FROM {table}; RETURN 1; END");

        var exception = await Assert.ThrowsAsync<SqlBoundDescribeException>(() => new MySqlQueryDescriber().DescribeAsync(
            connection, $"SELECT {function}() AS v", TestContext.Current.CancellationToken));

        Assert.Contains("writes", exception.Message);
        Assert.Equal(["1:one", "2:two"], await ReadRowsAsync(connection, table));
    }

    [Theory]
    [InlineData("SELECT id, name FROM {0}; TRUNCATE TABLE {0}")]
    [InlineData("SELECT id, name FROM {0}; DROP TABLE {0}")]
    [InlineData("SELECT id, name FROM {0}; DELETE FROM {0}")]
    [InlineData("SELECT id, name FROM {0}; CREATE TABLE {0}_extra (id INT); DELETE FROM {0};")]
    [InlineData("DELETE FROM {0}; SELECT id, name FROM {0}")]
    public async Task Should_DescribeFirstResultSetAndLeaveRowsUnchanged_When_TextHasSeveralStatements(string template)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        var table = await CreateSeededTableAsync(connection);

        var description = await new MySqlQueryDescriber().DescribeAsync(
            connection, string.Format(template, table), TestContext.Current.CancellationToken);

        Assert.Equal(["id", "name"], description.Columns.Select(column => column.Name));
        Assert.Equal(["1:one", "2:two"], await ReadRowsAsync(connection, table));
    }

    [Fact]
    public async Task Should_DescribeTrailingSelect_When_InsertIsFollowedByLastInsertId()
    {
        await using var connection = await fixture.OpenConnectionAsync();
        var table = await CreateSeededTableAsync(connection);

        var description = await new MySqlQueryDescriber().DescribeAsync(
            connection,
            $"INSERT INTO {table} (id, name) VALUES (@id, @name); SELECT LAST_INSERT_ID() AS id",
            TestContext.Current.CancellationToken);

        Assert.Equal(["id"], description.Columns.Select(column => column.Name));
        Assert.Equal(["id", "name"], description.Parameters.Select(parameter => parameter.Name));
        Assert.Equal(["1:one", "2:two"], await ReadRowsAsync(connection, table));
    }

    [Theory]
    [InlineData("SHOW TABLES")]
    [InlineData("SHOW DATABASES")]
    [InlineData("EXPLAIN SELECT id FROM {0}")]
    [InlineData("DESCRIBE SELECT id FROM {0}")]
    [InlineData("DESC SELECT id FROM {0}")]
    public async Task Should_DescribeColumns_When_StatementIsAnInformationalCommand(string template)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        var table = await CreateSeededTableAsync(connection);

        var description = await new MySqlQueryDescriber().DescribeAsync(
            connection, string.Format(template, table), TestContext.Current.CancellationToken);

        Assert.NotEmpty(description.Columns);
    }

    [Fact]
    public async Task Should_DescribeNoColumnsAndWriteNoFile_When_SelectWritesIntoOutfile()
    {
        // INTO OUTFILE needs the FILE privilege, which only root has in the test container.
        await using var connection = await OpenRootConnectionAsync();
        var table = await CreateSeededTableAsync(connection);
        var outfile = $"SELECT id FROM {table} INTO OUTFILE '/var/lib/mysql-files/{table}.txt'";

        var description = await new MySqlQueryDescriber().DescribeAsync(
            connection, outfile, TestContext.Current.CancellationToken);

        Assert.Empty(description.Columns);
        // INTO OUTFILE refuses to overwrite, so this only succeeds if the describe wrote nothing.
        await ExecuteAsync(connection, outfile);
    }

    [Theory]
    [InlineData("START TRANSACTION")]
    [InlineData("SET autocommit = 0")]
    public async Task Should_ThrowAndKeepCallerTransactionOpen_When_TransactionWasStartedWithSql(string begin)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        var table = await CreateSeededTableAsync(connection);
        await ExecuteAsync(connection, begin);
        await ExecuteAsync(connection, $"INSERT INTO {table} (id, name) VALUES (3, 'three')");

        await Assert.ThrowsAsync<InvalidOperationException>(() => new MySqlQueryDescriber().DescribeAsync(
            connection, $"SELECT id FROM {table}", TestContext.Current.CancellationToken));

        await ExecuteAsync(connection, "ROLLBACK");
        Assert.Equal(["1:one", "2:two"], await ReadRowsAsync(connection, table));
    }

    [Fact]
    public async Task Should_ThrowInvalidOperation_When_ConnectionHasATransactionAndStatementReturnsNoRows()
    {
        await using var connection = await fixture.OpenConnectionAsync();
        var table = await CreateSeededTableAsync(connection);
        await using var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(() => new MySqlQueryDescriber().DescribeAsync(
            connection, $"DELETE FROM {table}", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Should_KeepSessionIsolationLevel_When_Describing()
    {
        await using var connection = await fixture.OpenConnectionAsync();
        await ExecuteAsync(connection, "SET SESSION TRANSACTION ISOLATION LEVEL READ COMMITTED");

        await new MySqlQueryDescriber().DescribeAsync(connection, "SELECT 1 AS x", TestContext.Current.CancellationToken);

        Assert.Equal("READ-COMMITTED", await ScalarAsync(connection, "SELECT @@session.transaction_isolation"));
    }

    [Fact]
    public async Task Should_ThrowDescribeException_When_ConnectionIgnoresPrepare()
    {
        await using var connection = new MySqlConnection(fixture.GetConnectionString() + ";IgnorePrepare=true");
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        var exception = await Assert.ThrowsAsync<SqlBoundDescribeException>(() => new MySqlQueryDescriber().DescribeAsync(
            connection, "DELETE FROM no_such_table", TestContext.Current.CancellationToken));

        Assert.Contains("IgnorePrepare", exception.Message);
    }

    [Fact]
    public async Task Should_LeaveConnectionUsable_When_DescribingRepeatedlyOnOneConnection()
    {
        await using var connection = await fixture.OpenConnectionAsync();
        var table = await CreateSeededTableAsync(connection);
        var describer = new MySqlQueryDescriber();

        await describer.DescribeAsync(connection, $"SELECT id FROM {table}", TestContext.Current.CancellationToken);
        var second = await describer.DescribeAsync(
            connection, $"SELECT id, name FROM {table}", TestContext.Current.CancellationToken);
        await ExecuteAsync(connection, $"INSERT INTO {table} (id, name) VALUES (3, 'three')");

        Assert.Equal(["id", "name"], second.Columns.Select(column => column.Name));
        Assert.Equal(["1:one", "2:two", "3:three"], await ReadRowsAsync(connection, table));
    }

    [Theory]
    [InlineData(";")]
    [InlineData("-- todo")]
    [InlineData("/* nothing here */ ;")]
    [InlineData("123 +")]
    [InlineData("'just a literal'")]
    public async Task Should_ThrowDescribeException_When_TextHoldsNoValidStatement(string commandText)
    {
        await using var connection = await fixture.OpenConnectionAsync();

        await Assert.ThrowsAsync<SqlBoundDescribeException>(() => new MySqlQueryDescriber().DescribeAsync(
            connection, commandText, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("SELECT 'a;b' AS v")]
    [InlineData("SELECT 'INTO' AS v")]
    [InlineData("SELECT 'FOR UPDATE' AS v")]
    [InlineData("-- /*!50000 DELETE */\nSELECT name AS v FROM {0}")]
    [InlineData("# /*!50000 DELETE */\nSELECT name AS v FROM {0}")]
    [InlineData("SELECT `name` AS v FROM {0} -- INTO OUTFILE '/tmp/x'")]
    [InlineData("SELECT name AS v FROM {0} /* FOR UPDATE */")]
    [InlineData("SELECT name AS v FROM {0} WHERE name <> 'x; DELETE FROM {0}'")]
    public async Task Should_IgnoreKeywordsInLiteralsAndComments_When_Classifying(string template)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        var table = await CreateSeededTableAsync(connection);

        var description = await new MySqlQueryDescriber().DescribeAsync(
            connection, string.Format(template, table), TestContext.Current.CancellationToken);

        Assert.Equal(["v"], description.Columns.Select(column => column.Name));
        Assert.Equal(["1:one", "2:two"], await ReadRowsAsync(connection, table));
    }

    /// <summary>
    /// Pins a documented gap rather than desired behaviour: a procedure that ends the describe's
    /// read-only transaction itself (here with <c>COMMIT</c>; DDL, <c>ROLLBACK</c> and
    /// <c>START TRANSACTION</c> do the same) runs its later writes for real. Closing it needs a
    /// different design and is tracked as follow-up work.
    /// </summary>
    [Fact]
    public async Task Should_LetLaterWritesRun_When_CalledProcedureEndsTheTransaction()
    {
        await using var connection = await fixture.OpenConnectionAsync();
        var table = await CreateSeededTableAsync(connection);
        var procedure = await CreateProcedureAsync(connection, $"BEGIN COMMIT; DELETE FROM {table}; END");

        await new MySqlQueryDescriber().DescribeAsync(
            connection, $"CALL {procedure}()", TestContext.Current.CancellationToken);

        Assert.Empty(await ReadRowsAsync(connection, table));
    }

    [Fact]
    public async Task Should_DescribeColumns_When_CalledProcedureSelects()
    {
        await using var connection = await fixture.OpenConnectionAsync();
        var table = await CreateSeededTableAsync(connection);
        var procedure = await CreateProcedureAsync(connection, $"SELECT id, name FROM {table}");

        var description = await new MySqlQueryDescriber().DescribeAsync(
            connection, $"CALL {procedure}()", TestContext.Current.CancellationToken);

        Assert.Equal(["id", "name"], description.Columns.Select(column => column.Name));
    }

    [Theory]
    [InlineData("(select id, name from {0})")]
    [InlineData("/* leading comment */ SELECT id, name FROM {0}")]
    [InlineData("WITH kept AS (SELECT id, name FROM {0}) SELECT id, name FROM kept")]
    [InlineData("TABLE {0}")]
    [InlineData("SELECT id, name FROM {0} WHERE id = @id FOR UPDATE")]
    [InlineData("SELECT id, name FROM {0} FOR UPDATE SKIP LOCKED")]
    [InlineData("SELECT id, name FROM {0} FOR SHARE NOWAIT")]
    [InlineData("SELECT id, name FROM {0} FOR UPDATE OF {0}")]
    [InlineData("SELECT id, name FROM {0} LOCK IN SHARE MODE")]
    public async Task Should_DescribeColumns_When_StatementReturnsRows(string template)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        var table = await CreateSeededTableAsync(connection);

        var description = await new MySqlQueryDescriber().DescribeAsync(
            connection, string.Format(template, table), TestContext.Current.CancellationToken);

        Assert.Equal(["id", "name"], description.Columns.Select(column => column.Name));
    }

    [Fact]
    public async Task Should_ThrowInvalidOperation_When_ConnectionAlreadyHasATransaction()
    {
        await using var connection = await fixture.OpenConnectionAsync();
        var table = await CreateSeededTableAsync(connection);
        await using var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(() => new MySqlQueryDescriber().DescribeAsync(
            connection, $"SELECT id FROM {table}", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Should_DescribeInsert_When_ParametersTargetNotNullColumns()
    {
        await using var connection = await fixture.OpenConnectionAsync();
        var table = await CreateSeededTableAsync(connection);

        var description = await new MySqlQueryDescriber().DescribeAsync(
            connection,
            $"INSERT INTO {table} (id, name) VALUES (@id, @name)",
            TestContext.Current.CancellationToken);

        Assert.Empty(description.Columns);
        Assert.Equal(["id", "name"], description.Parameters.Select(parameter => parameter.Name));
        Assert.Equal(["1:one", "2:two"], await ReadRowsAsync(connection, table));
    }

    private static async Task<string> CreateSeededTableAsync(MySqlConnection connection, string engine = "InnoDB")
    {
        var table = $"side_effect_{Guid.NewGuid():N}";
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"""
            CREATE TABLE {table} (id INT NOT NULL PRIMARY KEY, name VARCHAR(50) NOT NULL) ENGINE = {engine};
            INSERT INTO {table} (id, name) VALUES (1, 'one'), (2, 'two');
            """;
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        return table;
    }

    private static async Task<string> CreateProcedureAsync(MySqlConnection connection, string body)
    {
        var procedure = $"side_effect_proc_{Guid.NewGuid():N}";
        await using var command = connection.CreateCommand();
        command.CommandText = $"CREATE PROCEDURE {procedure}() {body}";
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        return procedure;
    }

    private async Task<MySqlConnection> OpenRootConnectionAsync()
    {
        var builder = new MySqlConnectionStringBuilder(fixture.GetConnectionString()) { UserID = "root" };
        var connection = new MySqlConnection(builder.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        return connection;
    }

    private static async Task ExecuteAsync(MySqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<object?> ScalarAsync(MySqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        return value is DBNull ? null : value;
    }

    private static async Task<List<string>> ReadRowsAsync(MySqlConnection connection, string table)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT id, name FROM {table} ORDER BY id";
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var rows = new List<string>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            rows.Add($"{reader.GetInt32(0)}:{reader.GetString(1)}");
        }

        return rows;
    }
}
