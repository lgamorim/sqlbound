namespace SqlBound.Migrations.UnitTests;

public sealed class MigrationReverterTests
{
    [Fact]
    public void Should_ReturnNull_When_NothingApplied()
    {
        Assert.Null(MigrationReverter.Plan([Migration(1)], []));
    }

    [Fact]
    public void Should_ReturnMostRecentlyApplied_When_ReversibleMigrationsApplied()
    {
        var target = MigrationReverter.Plan([Migration(1), Migration(2)], [Applied(1), Applied(2)]);

        Assert.Equal(2, target!.Version);
    }

    [Fact]
    public void Should_ThrowInconsistency_When_TargetMigrationFilesAreMissing()
    {
        var exception = Assert.Throws<MigrationInconsistencyException>(
            () => MigrationReverter.Plan([], [Applied(1)]));

        Assert.Contains("missing", exception.Message);
    }

    [Fact]
    public void Should_ThrowInconsistency_When_TargetMigrationIsIrreversible()
    {
        var irreversible = new Migration(1, "m1", "-- up 1", DownScript: null, "checksum");

        var exception = Assert.Throws<MigrationInconsistencyException>(
            () => MigrationReverter.Plan([irreversible], [Applied(1)]));

        Assert.Contains("irreversible", exception.Message);
    }

    [Fact]
    public void Should_ThrowInconsistency_When_TheTargetsDownScriptHasNoSql()
    {
        var placeholder = Migration(1) with { DownScript = "-- Migration: 1_m1 (down)\n-- Write the SQL that reverses this migration below.\n" };

        var exception = Assert.Throws<MigrationInconsistencyException>(
            () => MigrationReverter.Plan([placeholder], [Applied(1)]));

        Assert.Contains("1_m1", exception.Message);
        Assert.Contains("down script has no SQL", exception.Message);
    }

    [Fact]
    public void Should_ThrowInconsistency_When_TargetUpScriptWasEditedSinceItWasApplied()
    {
        var exception = Assert.Throws<MigrationInconsistencyException>(
            () => MigrationReverter.Plan([Migration(1), Migration(2, checksum: "edited")], [Applied(1), Applied(2)]));

        Assert.Contains("2_m2", exception.Message);
        Assert.Contains("modified since it was applied", exception.Message);
    }

    [Fact]
    public void Should_RevertTheTarget_When_OnlyAnEarlierMigrationWasEdited()
    {
        var target = MigrationReverter.Plan([Migration(1, checksum: "edited"), Migration(2)], [Applied(1), Applied(2)]);

        Assert.Equal(2, target!.Version); // A null target fails the test here, as a NullReferenceException.
    }

    private static Migration Migration(long version, string checksum = "checksum") =>
        new(version, $"m{version}", $"CREATE TABLE m{version} (id int);", $"DROP TABLE m{version};", checksum);

    private static AppliedMigration Applied(long version, string checksum = "checksum") =>
        new(version, $"m{version}", checksum, new DateTime(2026, 7, 12, 0, 0, 0), 1);
}
