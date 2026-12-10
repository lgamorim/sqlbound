namespace SqlBound.Cli.UnitTests;

public sealed class ProviderServicesDescribeTests
{
    [Theory]
    [InlineData(
        "sqlserver://sa:s3cret@db.example.com:14330/shop",
        "sqlserver database 'shop' on 'db.example.com,14330'")]
    [InlineData(
        "postgresql://app:s3cret@pg.example.com:6432/shop",
        "postgres database 'shop' on 'pg.example.com:6432'")]
    [InlineData(
        "mysql://root:s3cret@my.example.com/shop",
        "mysql database 'shop' on 'my.example.com:3306'")]
    [InlineData(
        "Server=localhost;Database=shop;User Id=sa;Password=s3cret",
        "sqlserver database 'shop' on 'localhost'")]
    public void Should_NameTheServerAndDatabaseButNotThePassword_When_DescribingAServerTarget(
        string url, string expected)
    {
        var description = ProviderServices.Describe(DatabaseUrl.Resolve(url));

        Assert.Equal(expected, description);
        Assert.DoesNotContain("s3cret", description);
    }

    [Fact]
    public void Should_NameTheFullFilePath_When_DescribingASqliteTarget()
    {
        var description = ProviderServices.Describe(DatabaseUrl.Resolve("sqlite://app.db"));

        Assert.Equal($"sqlite database file '{Path.GetFullPath("app.db")}'", description);
    }

    [Fact]
    public void Should_NameTheFullPath_When_TheSqliteSchemeIsNotLowerCaseFile()
    {
        // SQLite reads only a lower-case "file:" as a URI; "FILE:app.db" is a plain relative path.
        var description = ProviderServices.Describe(DatabaseUrl.Resolve("sqlite://FILE:app.db"));

        Assert.Equal($"sqlite database file '{Path.GetFullPath("FILE:app.db")}'", description);
    }
}
