namespace SqlBound.Npgsql.UnitTests;

public sealed class NpgsqlMigrationLedgerTests
{
    [Fact]
    public void Should_ReportThatTheCommandTimeoutLimitsExecution_Because_PostgresEndsACommandAtItsTimeout()
    {
        Assert.True(new NpgsqlMigrationLedger().CommandTimeoutLimitsExecution);
    }
}
