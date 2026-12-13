namespace SqlBound.Npgsql.IntegrationTests;

/// <summary>
/// Postgres writes <c>timestamptz</c> text in the session's time zone, with an hour-only offset
/// (<c>+01</c>) when the zone's offset is whole hours and <c>+05:30</c> when it is not.
/// </summary>
public sealed class DateTimeTextTests(PostgresFixture fixture)
{
    [Theory]
    [InlineData("Europe/Berlin", 1, 0)]
    [InlineData("Asia/Kolkata", 5, 30)]
    public async Task Should_ReadTimestamptzText_When_TheSessionZoneSetsTheOffset(string zone, int offsetHours, int offsetMinutes)
    {
        await using var connection = await fixture.OpenConnectionAsync();
        var session = new SqlSession(connection);
        await session.RunAsync($"SET TIME ZONE '{zone}'", cancellationToken: TestContext.Current.CancellationToken);

        var result = await session.FetchScalarAsync<DateTimeOffset>(
            "SELECT '2026-12-11 13:45:00.5+00'::timestamptz::text", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(new DateTimeOffset(2026, 12, 11, 13, 45, 0, 500, TimeSpan.Zero), result);
        Assert.Equal(new TimeSpan(offsetHours, offsetMinutes, 0), result.Offset);
    }

    [Fact]
    public async Task Should_ReadTimestamptzTextAsUtc_When_TheTargetIsDateTime()
    {
        await using var connection = await fixture.OpenConnectionAsync();
        var session = new SqlSession(connection);
        await session.RunAsync("SET TIME ZONE 'Europe/Berlin'", cancellationToken: TestContext.Current.CancellationToken);

        var result = await session.FetchScalarAsync<DateTime>(
            "SELECT '2026-12-11 13:45:00+00'::timestamptz::text", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(new DateTime(2026, 12, 11, 13, 45, 0), result);
        Assert.Equal(DateTimeKind.Utc, result.Kind);
    }
}
