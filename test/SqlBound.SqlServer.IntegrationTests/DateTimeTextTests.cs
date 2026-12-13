namespace SqlBound.SqlServer.IntegrationTests;

/// <summary>
/// SQL Server writes a <c>datetimeoffset</c> cast to text with a space before the offset, and in
/// the ISO 8601 form when converted with style 126; a <c>datetime</c> cast to text takes its
/// default, non-ISO style, which does not convert.
/// </summary>
public sealed class DateTimeTextTests(SqlServerFixture fixture)
{
    private const string Value = "CAST('2026-12-11 13:45:00.1234567 +02:00' AS datetimeoffset(7))";

    private static readonly DateTimeOffset Expected =
        new DateTimeOffset(2026, 12, 11, 13, 45, 0, TimeSpan.FromHours(2)).AddTicks(1_234_567);

    [Theory]
    [InlineData("CAST(" + Value + " AS varchar(40))")]
    [InlineData("CONVERT(varchar(40), " + Value + ", 126)")]
    public async Task Should_ReadDatetimeoffsetText_When_SqlServerWritesIt(string expression)
    {
        await using var connection = await fixture.OpenConnectionAsync();

        var result = await new SqlSession(connection).FetchScalarAsync<DateTimeOffset>(
            $"SELECT {expression}", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(Expected, result);
        Assert.Equal(Expected.Offset, result.Offset);
    }

    [Fact]
    public async Task Should_Throw_When_DateTimeTextIsPaddedByACharColumn()
    {
        await using var connection = await fixture.OpenConnectionAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => new SqlSession(connection).FetchScalarAsync<DateTime>(
            "SELECT CAST(CAST('2026-12-11 13:45:00' AS datetime2(0)) AS char(20))",
            cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Should_Throw_When_DatetimeTextIsInTheDefaultNonIsoStyle()
    {
        await using var connection = await fixture.OpenConnectionAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => new SqlSession(connection).FetchScalarAsync<DateTime>(
            "SELECT CAST(CAST('2026-12-11 13:45' AS datetime) AS varchar(30))",
            cancellationToken: TestContext.Current.CancellationToken));
    }
}
