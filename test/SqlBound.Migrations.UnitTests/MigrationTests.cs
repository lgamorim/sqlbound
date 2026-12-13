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

    [Theory]
    [InlineData("")]
    [InlineData("  \r\n\t")]
    [InlineData("-- Migration: 20260712143000_m (down)\n-- Write the SQL that reverses this migration below.\n")]
    [InlineData("-- no newline at the end")]
    [InlineData("/* a block */")]
    [InlineData("-- a line\n/* a block\n over lines */\n")]
    [InlineData("/* never closed")]
    [InlineData("# TODO write the rollback")]
    [InlineData("-- a\r\n# b\n")]
    public void Should_BeIrreversible_When_TheDownScriptHasNoSql(string downScript)
    {
        var migration = Create("m") with { DownScript = downScript };

        Assert.False(migration.IsReversible);
    }

    [Theory]
    [InlineData("DROP TABLE items;")]
    [InlineData("-- drop it\nDROP TABLE items;")]
    [InlineData("/* drop it */ DROP TABLE items;")]
    [InlineData("-- sqlbound:no-transaction\nVACUUM;")]
    [InlineData("/*!40101 SET NAMES utf8 */")]
    [InlineData("/*M!100100 SET NAMES utf8 */")]
    [InlineData("-- undo\rDROP TABLE items;")]
    [InlineData("# undo\rDROP TABLE items;")]
    [InlineData("/* a /* nested */ comment */ DROP TABLE items;")]
    [InlineData("/* regenerate from scripts/*.sql */\nDROP TABLE items;")]
    [InlineData("-")]
    [InlineData("/")]
    public void Should_BeReversible_When_TheDownScriptHasSql(string downScript)
    {
        var migration = Create("m") with { DownScript = downScript };

        Assert.True(migration.IsReversible);
    }

    private static Migration Create(string name) => new(20260712143000, name, "SELECT 1;", null, "aaa");
}
