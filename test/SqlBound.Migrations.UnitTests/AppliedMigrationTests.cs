namespace SqlBound.Migrations.UnitTests;

public sealed class AppliedMigrationTests
{
    [Fact]
    public void Should_KeepTheTime_When_ItIsUtc()
    {
        var utc = new DateTime(2026, 7, 12, 14, 30, 0, DateTimeKind.Utc);

        var migration = new AppliedMigration(20260712143000, "first", "aaa", utc, 7);

        Assert.Equal(utc, migration.AppliedOnUtc);
        Assert.Equal(DateTimeKind.Utc, migration.AppliedOnUtc.Kind);
    }

    [Fact]
    public void Should_TakeTheTimeAsUtc_When_ItsKindIsUnspecified()
    {
        var unspecified = new DateTime(2026, 7, 12, 14, 30, 0, DateTimeKind.Unspecified);

        var migration = new AppliedMigration(20260712143000, "first", "aaa", unspecified, 7);

        Assert.Equal(unspecified, migration.AppliedOnUtc);
        Assert.Equal(DateTimeKind.Utc, migration.AppliedOnUtc.Kind);
    }

    [Fact]
    public void Should_ConvertTheTimeToUtc_When_ItIsLocal()
    {
        var local = new DateTime(2026, 7, 12, 14, 30, 0, DateTimeKind.Local);
        Assert.SkipWhen(
            TimeZoneInfo.Local.GetUtcOffset(local) == TimeSpan.Zero,
            "The local zone is UTC on this date, so a local time converts to itself.");

        var migration = new AppliedMigration(20260712143000, "first", "aaa", local, 7);

        Assert.Equal(local.ToUniversalTime(), migration.AppliedOnUtc);
        Assert.Equal(DateTimeKind.Utc, migration.AppliedOnUtc.Kind);
    }

    [Fact]
    public void Should_TakeTheTimeAsUtc_When_ItIsSetWithAWithExpressionAndItsKindIsUnspecified()
    {
        var migration = new AppliedMigration(20260712143000, "first", "aaa", DateTime.UnixEpoch, 7);
        var unspecified = new DateTime(2026, 7, 12, 14, 30, 0, DateTimeKind.Unspecified);

        var changed = migration with { AppliedOnUtc = unspecified };

        Assert.Equal(unspecified, changed.AppliedOnUtc);
        Assert.Equal(DateTimeKind.Utc, changed.AppliedOnUtc.Kind);
    }

    [Fact]
    public void Should_ConvertTheTimeToUtc_When_ItIsSetWithAWithExpression()
    {
        var migration = new AppliedMigration(20260712143000, "first", "aaa", DateTime.UnixEpoch, 7);
        var local = new DateTime(2026, 7, 12, 14, 30, 0, DateTimeKind.Local);
        Assert.SkipWhen(
            TimeZoneInfo.Local.GetUtcOffset(local) == TimeSpan.Zero,
            "The local zone is UTC on this date, so a local time converts to itself.");

        var changed = migration with { AppliedOnUtc = local };

        Assert.Equal(local.ToUniversalTime(), changed.AppliedOnUtc);
        Assert.Equal(DateTimeKind.Utc, changed.AppliedOnUtc.Kind);
    }
}
