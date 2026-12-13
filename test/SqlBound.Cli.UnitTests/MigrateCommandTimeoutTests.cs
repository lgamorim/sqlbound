namespace SqlBound.Cli.UnitTests;

public sealed class MigrateCommandTimeoutTests
{
    [Theory]
    [InlineData("run")]
    [InlineData("revert")]
    public void Should_Accept_When_TheCommandTimeoutIsAPositiveNumberOfSeconds(string command)
    {
        var result = MigrateCommand.Build().Parse([command, "--command-timeout", "600"]);

        Assert.Empty(result.Errors);
    }

    [Theory]
    [InlineData("run", "0")]
    [InlineData("run", "-5")]
    [InlineData("revert", "0")]
    [InlineData("revert", "-5")]
    public void Should_Reject_When_TheCommandTimeoutIsNotPositive(string command, string seconds)
    {
        var result = MigrateCommand.Build().Parse([command, "--command-timeout", seconds]);

        var error = Assert.Single(result.Errors);
        Assert.Contains("--command-timeout", error.Message);
    }

    [Theory]
    [InlineData("run")]
    [InlineData("revert")]
    public void Should_Reject_When_TheCommandTimeoutIsNotANumber(string command)
    {
        var result = MigrateCommand.Build().Parse([command, "--command-timeout", "ten"]);

        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void Should_Reject_When_StatusIsGivenACommandTimeout()
    {
        var result = MigrateCommand.Build().Parse(["status", "--command-timeout", "600"]);

        Assert.NotEmpty(result.Errors);
    }
}
