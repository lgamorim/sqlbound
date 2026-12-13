namespace SqlBound.Npgsql.UnitTests;

public sealed class NpgsqlMigrationLedgerTests
{
    [Fact]
    public void Should_ReportThatTheCommandTimeoutLimitsExecution_When_TheProviderIsPostgres()
    {
        Assert.True(new NpgsqlMigrationLedger().CommandTimeoutLimitsExecution);
    }
}
