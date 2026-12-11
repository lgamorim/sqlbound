using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace SqlBound.SqlServer.IntegrationTests;

/// <summary>
/// SQL Server sends an untyped null parameter as nvarchar, which a varbinary column rejects, so a
/// null must reach it with a DbType: from <see cref="SqlParameters.Null{T}"/> or a generated method.
/// </summary>
public sealed partial class NullParameterTests(SqlServerFixture fixture)
{
    [Fact]
    public async Task Should_StoreANull_When_SqlSessionBindsATypedNullToAVarbinaryColumn()
    {
        await using var connection = await OpenWithFileAsync();
        var session = new SqlSession(connection);

        await session.RunAsync(
            "UPDATE #Files SET Data = @data",
            new SqlParameters(("data", SqlParameters.Null<byte[]>())),
            TestContext.Current.CancellationToken);

        Assert.True(await DataIsNullAsync(session));
    }

    [Fact]
    public async Task Should_StoreANull_When_AGeneratedMethodBindsANullToAVarbinaryColumn()
    {
        await using var connection = await OpenWithFileAsync();

        await ClearDataAsync(connection, null, TestContext.Current.CancellationToken);

        Assert.True(await DataIsNullAsync(new SqlSession(connection)));
    }

    [Fact]
    public async Task Should_StoreTheValue_When_AGeneratedMethodBindsANonNullValue()
    {
        await using var connection = await OpenWithFileAsync();

        await ClearDataAsync(connection, [0x2A], TestContext.Current.CancellationToken);

        Assert.Equal(1, await new SqlSession(connection).FetchScalarAsync<int>(
            "SELECT COUNT(*) FROM #Files WHERE Data = 0x2A", cancellationToken: TestContext.Current.CancellationToken));
    }

    [SqlExecute("UPDATE #Files SET Data = @data")]
    private static partial Task<int> ClearDataAsync(DbConnection connection, byte[]? data, CancellationToken cancellationToken);

    private static async Task<bool> DataIsNullAsync(SqlSession session) =>
        await session.FetchScalarAsync<int>(
            "SELECT COUNT(*) FROM #Files WHERE Data IS NULL", cancellationToken: TestContext.Current.CancellationToken) == 1;

    // A #temp table belongs to its connection, so tests running in parallel cannot see each other's.
    private async Task<SqlConnection> OpenWithFileAsync()
    {
        var connection = await fixture.OpenConnectionAsync();
        await new SqlSession(connection).RunAsync(
            "CREATE TABLE #Files (Id int PRIMARY KEY, Data varbinary(max) NULL); INSERT #Files VALUES (1, 0x01);",
            cancellationToken: TestContext.Current.CancellationToken);
        return connection;
    }
}
