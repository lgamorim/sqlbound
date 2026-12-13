using SqlBound.Migrations;

namespace SqlBound.Cli.UnitTests;

public sealed class MigrateCommandStatusTests
{
    [Theory]
    [InlineData(MigrationState.Applied, "applied")]
    [InlineData(MigrationState.Pending, "pending")]
    [InlineData(MigrationState.Drifted, "drifted")]
    [InlineData(MigrationState.Missing, "missing")]
    [InlineData(MigrationState.OutOfOrder, "out of order")]
    public void Should_LabelTheState_When_StatusPrintsIt(MigrationState state, string label)
    {
        Assert.Equal(label, MigrateCommand.StateLabel(state));
    }
}
