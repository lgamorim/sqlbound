using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace SqlBound.SqlServer.IntegrationTests;

/// <summary>
/// SQL Server sends an untyped null parameter as nvarchar, which a varbinary column rejects, so a
/// null binary must reach it typed: as <see cref="SqlParameters.NullBinary"/> or from a generated method.
/// </summary>
public sealed partial class NullParameterTests(SqlServerFixture fixture)
{
    [Fact]
    public async Task Should_StoreANull_When_SqlSessionBindsNullBinaryToAVarbinaryColumn()
    {
        await using var connection = await OpenWithFileAsync();
        var session = new SqlSession(connection);

        await session.RunAsync(
            "UPDATE #Files SET Data = @data",
            new SqlParameters(("data", SqlParameters.NullBinary)),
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

    // An untyped null is nvarchar(4000), which converts to the column's type; a typed one without a
    // size or scale would be decimal(29,0), int or varbinary(8000), and ISNULL returns the type of
    // its first argument, so it would cast the column's own value.
    [Fact]
    public async Task Should_KeepTheDecimalsValue_When_ANullDecimalMeetsTheColumnInIsNull()
    {
        await using var connection = await OpenWithPriceAsync();

        await KeepPriceAsync(connection, null, TestContext.Current.CancellationToken);

        Assert.Equal(12.34m, await new SqlSession(connection).FetchScalarAsync<decimal>(
            "SELECT Price FROM #Prices", cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Should_KeepTheBigintsValue_When_ANullIntMeetsTheColumnInIsNull()
    {
        await using var connection = await OpenWithPriceAsync();

        await KeepBigAsync(connection, null, TestContext.Current.CancellationToken);

        Assert.Equal(5_000_000_000L, await new SqlSession(connection).FetchScalarAsync<long>(
            "SELECT Big FROM #Prices", cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Should_KeepEveryByte_When_ANullBinaryFromAGeneratedMethodMeetsTheColumnInIsNull()
    {
        await using var connection = await OpenWithLargeFileAsync();

        await KeepDataAsync(connection, null, TestContext.Current.CancellationToken);

        Assert.Equal(10_000, await DataLengthAsync(connection));
    }

    [Fact]
    public async Task Should_KeepEveryByte_When_NullBinaryFromSqlSessionMeetsTheColumnInIsNull()
    {
        await using var connection = await OpenWithLargeFileAsync();

        await new SqlSession(connection).RunAsync(
            "UPDATE #Files SET Data = ISNULL(@data, Data)",
            new SqlParameters(("data", SqlParameters.NullBinary)),
            TestContext.Current.CancellationToken);

        Assert.Equal(10_000, await DataLengthAsync(connection));
    }

    [SqlExecute("UPDATE #Prices SET Price = ISNULL(@price, Price)")]
    private static partial Task<int> KeepPriceAsync(DbConnection connection, decimal? price, CancellationToken cancellationToken);

    [SqlExecute("UPDATE #Prices SET Big = ISNULL(@big, Big)")]
    private static partial Task<int> KeepBigAsync(DbConnection connection, int? big, CancellationToken cancellationToken);

    [SqlExecute("UPDATE #Files SET Data = ISNULL(@data, Data)")]
    private static partial Task<int> KeepDataAsync(DbConnection connection, byte[]? data, CancellationToken cancellationToken);

    [SqlExecute("UPDATE #Files SET Data = @data")]
    private static partial Task<int> ClearDataAsync(DbConnection connection, byte[]? data, CancellationToken cancellationToken);

    private static Task<int> DataLengthAsync(SqlConnection connection) =>
        new SqlSession(connection).FetchScalarAsync<int>(
            "SELECT DATALENGTH(Data) FROM #Files", cancellationToken: TestContext.Current.CancellationToken);

    private async Task<SqlConnection> OpenWithPriceAsync()
    {
        var connection = await fixture.OpenConnectionAsync();
        await new SqlSession(connection).RunAsync(
            "CREATE TABLE #Prices (Price decimal(18,2) NULL, Big bigint NULL); INSERT #Prices VALUES (12.34, 5000000000);",
            cancellationToken: TestContext.Current.CancellationToken);
        return connection;
    }

    private async Task<SqlConnection> OpenWithLargeFileAsync()
    {
        var connection = await fixture.OpenConnectionAsync();
        await new SqlSession(connection).RunAsync(
            "CREATE TABLE #Files (Id int PRIMARY KEY, Data varbinary(max) NULL); "
            + "INSERT #Files VALUES (1, CAST(REPLICATE(CAST(0x2A AS varbinary(max)), 10000) AS varbinary(max)));",
            cancellationToken: TestContext.Current.CancellationToken);
        return connection;
    }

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
