namespace SqlBound.Migrations.UnitTests;

public sealed class MigrationTests
{
    [Fact]
    public void Should_KeepTheName_When_ItIsASlugOfAtMostTwoHundredCharacters()
    {
        var name = new string('a', 200);

        Assert.Equal(name, Create(name).Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("create-items")]
    [InlineData("create items")]
    [InlineData("créer")]
    public void Should_Throw_When_TheNameIsNotASlug(string name)
    {
        Assert.Throws<ArgumentException>(() => Create(name));
    }

    [Fact]
    public void Should_ThrowArgumentNull_When_TheNameIsNull()
    {
        // The null-forgiving operator passes the null a caller without nullable checks could.
        Assert.Throws<ArgumentNullException>(() => Create(null!));
    }

    [Fact]
    public void Should_Throw_When_TheNameIsLongerThanTwoHundredCharacters()
    {
        Assert.Throws<ArgumentException>(() => Create(new string('a', 201)));
    }

    [Fact]
    public void Should_Throw_When_AnInvalidNameIsSetWithAWithExpression()
    {
        var migration = Create("create_items");

        Assert.Throws<ArgumentException>(() => migration with { Name = "create items" });
    }

    private static Migration Create(string name) => new(20260712143000, name, "SELECT 1;", null, "aaa");
}
