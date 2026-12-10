namespace SqlBound.Npgsql.UnitTests;

public sealed class NpgsqlDatabaseAdminGuardTests
{
    // Port 1 refuses connections at once, so a guard that is missing fails fast with a connection
    // error rather than the expected ArgumentException.
    private const string Server = "Host=127.0.0.1;Port=1;Timeout=2;";

    [Theory]
    [InlineData(64)]
    [InlineData(70)]
    public async Task Should_ThrowArgumentException_When_NameIsLongerThan63Bytes(int length)
    {
        // PostgreSQL truncates identifiers to 63 bytes, so a longer name would create, or drop, a
        // database other than the one the connection string names.
        var connectionString = Server + "Database=" + new string('d', length);

        var create = await Assert.ThrowsAsync<ArgumentException>(
            () => new NpgsqlDatabaseAdmin().CreateAsync(connectionString, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(
            () => new NpgsqlDatabaseAdmin().DropAsync(connectionString, TestContext.Current.CancellationToken));

        Assert.Equal("connectionString", create.ParamName);
        Assert.Contains("63", create.Message);
    }

    [Fact]
    public async Task Should_CountBytesNotCharacters_When_CheckingTheNameLength()
    {
        // 32 characters, but 64 bytes in UTF-8.
        var connectionString = Server + "Database=" + new string('é', 32);

        await Assert.ThrowsAsync<ArgumentException>(
            () => new NpgsqlDatabaseAdmin().CreateAsync(connectionString, TestContext.Current.CancellationToken));
    }
}
