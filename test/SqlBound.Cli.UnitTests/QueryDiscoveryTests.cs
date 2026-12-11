using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace SqlBound.Cli.UnitTests;

public sealed class QueryDiscoveryTests
{
    private const string Usings =
        """
        using System.Collections.Generic;
        using System.Data.Common;
        using System.Threading.Tasks;

        """;

    private static readonly string ProjectDirectory = Path.GetFullPath("app");

    // The host's platform assemblies, less SqlBound's own, so a test can leave SqlBound out.
    private static readonly IReadOnlyList<MetadataReference> FrameworkReferences =
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!) // Always set by the .NET host.
            .Split(Path.PathSeparator)
            .Where(path => !Path.GetFileName(path).StartsWith("SqlBound", StringComparison.Ordinal))
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToList();

    [Fact]
    public void Should_DiscoverCommandTextAndMethod_When_AttributeUsesARegularLiteral()
    {
        var result = Discover(
            """
            using SqlBound;

            public static partial class ItemQueries
            {
                [SqlQuery("SELECT Id, Name FROM dbo.Items WHERE Id = @id")]
                public static partial Task<IReadOnlyList<int>> GetItemsAsync(DbConnection connection, int id);
            }
            """);

        var query = Assert.Single(result.Queries);
        Assert.Equal("SELECT Id, Name FROM dbo.Items WHERE Id = @id", query.CommandText);
        Assert.Equal("GetItemsAsync", query.MethodName);
        Assert.Equal("ItemQueries.cs", query.FilePath);
        Assert.False(query.IsExecute);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Should_DiscoverCommandText_When_AttributeUsesVerbatimRawAndConcatenatedLiterals()
    {
        var result = Discover(
            """"
            using SqlBound;

            public static partial class ItemQueries
            {
                [SqlQuery(@"SELECT ""Id"" FROM dbo.Items")]
                public static partial Task<IReadOnlyList<int>> VerbatimAsync(DbConnection connection);

                [SqlQuery("""
                    SELECT Id
                    FROM dbo.Items
                    """)]
                public static partial Task<IReadOnlyList<int>> RawAsync(DbConnection connection);

                [SqlQuery("SELECT Id " + ("FROM " + "dbo.Items"))]
                public static partial Task<IReadOnlyList<int>> ConcatenatedAsync(DbConnection connection);
            }
            """");

        Assert.Equal(
            ["SELECT \"Id\" FROM dbo.Items", "SELECT Id\nFROM dbo.Items", "SELECT Id FROM dbo.Items"],
            result.Queries.Select(query => query.CommandText));
    }

    [Fact]
    public void Should_ReadTheConstantValue_When_CommandTextComesFromConstants()
    {
        var result = Discover(
            ("ItemQueries.cs",
                """
                using SqlBound;

                public static partial class ItemQueries
                {
                    private const string Columns = "Id, Name";
                    private const string Sql = "SELECT Id FROM dbo.Items";

                    [SqlQuery(Sql)]
                    public static partial Task<IReadOnlyList<int>> FromConstAsync(DbConnection connection);

                    [SqlQuery(Shared.Sql)]
                    public static partial Task<IReadOnlyList<int>> FromAnotherFileAsync(DbConnection connection);

                    [SqlQuery($"SELECT {Columns} FROM dbo.{nameof(ItemQueries)}")]
                    public static partial Task<IReadOnlyList<int>> FromInterpolationAsync(DbConnection connection);
                }
                """),
            ("Shared.cs",
                """
                public static class Shared
                {
                    public const string Sql = "SELECT Name FROM dbo.Items";
                }
                """));

        Assert.Equal(
            ["SELECT Id FROM dbo.Items", "SELECT Name FROM dbo.Items", "SELECT Id, Name FROM dbo.ItemQueries"],
            result.Queries.Select(query => query.CommandText));
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Should_NormalizeLineEndings_When_ALiteralSpansCrlfLines()
    {
        var result = Discover("using SqlBound;\r\n\r\npublic static partial class ItemQueries\r\n{\r\n" +
            "    [SqlQuery(@\"SELECT Id\r\nFROM dbo.Items\")]\r\n" +
            "    public static partial Task<IReadOnlyList<int>> GetIdsAsync(DbConnection connection);\r\n}\r\n");

        Assert.Equal("SELECT Id\nFROM dbo.Items", Assert.Single(result.Queries).CommandText);
    }

    [Fact]
    public void Should_MarkQueryAsExecute_When_AttributeIsSqlExecute()
    {
        var result = Discover(
            """
            public static partial class ItemQueries
            {
                [SqlBound.SqlExecuteAttribute("DELETE FROM dbo.Items WHERE Id = @id")]
                public static partial Task<int> DeleteAsync(DbConnection connection, int id);
            }
            """);

        Assert.True(Assert.Single(result.Queries).IsExecute);
    }

    [Fact]
    public void Should_DiscoverQuery_When_TheAttributeIsReachedThroughAUsingAlias()
    {
        var result = Discover(
            """
            using Sql = SqlBound.SqlQueryAttribute;

            public static partial class ItemQueries
            {
                [Sql("SELECT 1")]
                public static partial Task<int> GetOneAsync(DbConnection connection);
            }
            """);

        Assert.Equal("SELECT 1", Assert.Single(result.Queries).CommandText);
    }

    [Fact]
    public void Should_IgnoreTheAttribute_When_ItIsAnotherLibrarysSqlQuery()
    {
        var result = Discover(
            """
            namespace Other
            {
                [System.AttributeUsage(System.AttributeTargets.Method)]
                public sealed class SqlQueryAttribute(string sql) : System.Attribute
                {
                    public string Sql { get; } = sql;
                }
            }

            public static class ItemQueries
            {
                [Other.SqlQuery("SELECT 1")]
                public static int GetOne() => 1;

                [System.Obsolete("SELECT looking string")]
                public static void OldMethod() { }
            }
            """);

        Assert.Empty(result.Queries);
        Assert.Empty(result.Errors);
    }

    [Theory]
    [InlineData(new string[0], new[] { "SELECT 1" })]
    [InlineData(new[] { "NET8_0_OR_GREATER" }, new[] { "SELECT 1", "SELECT 2" })]
    public void Should_FollowTheBuildsSymbols_When_AQueryIsUnderIf(string[] symbols, string[] expected)
    {
        var result = Discover(
            symbols,
            ("ItemQueries.cs",
                """
                using SqlBound;

                public static partial class ItemQueries
                {
                    [SqlQuery("SELECT 1")]
                    public static partial Task<int> FirstAsync(DbConnection connection);
                #if NET8_0_OR_GREATER
                    [SqlQuery("SELECT 2")]
                    public static partial Task<int> SecondAsync(DbConnection connection);
                #endif
                }
                """));

        Assert.Equal(expected, result.Queries.Select(query => query.CommandText));
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Should_DiscoverAllQueries_When_MethodsSpanNestedTypes()
    {
        var result = Discover(
            """
            using SqlBound;

            namespace App;

            public static partial class Outer
            {
                [SqlQuery("SELECT 1")]
                public static partial Task<int> FirstAsync(DbConnection connection);

                public static partial class Inner
                {
                    [SqlExecute("DELETE FROM dbo.Items")]
                    public static partial Task<int> SecondAsync(DbConnection connection);
                }
            }
            """);

        Assert.Equal(["FirstAsync", "SecondAsync"], result.Queries.Select(query => query.MethodName));
    }

    [Theory]
    [InlineData("\"  \"")]
    [InlineData("null!")]
    [InlineData("default!")]
    public void Should_SkipTheQuery_When_TheCommandTextIsBlankOrNull(string argument)
    {
        // The generator reports SQLB001 for it and the analyzer verifies nothing, so no snapshot is due.
        var result = Discover(
            $$"""
            using SqlBound;

            public static partial class ItemQueries
            {
                [SqlQuery({{argument}})]
                public static partial Task<int> BlankAsync(DbConnection connection);
            }
            """);

        Assert.Empty(result.Queries);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Should_ReportAnError_When_TheCommandTextIsNotAConstant()
    {
        var result = Discover(
            """
            using SqlBound;

            public static partial class ItemQueries
            {
                private static readonly string Sql = "SELECT 1";

                [SqlQuery(Sql)]
                public static partial Task<int> FromFieldAsync(DbConnection connection);

                [SqlQuery($"SELECT {1}")]
                public static partial Task<int> FromNumberAsync(DbConnection connection);
            }
            """);

        Assert.Empty(result.Queries);
        Assert.Equal(2, result.Errors.Count);
        Assert.Contains("FromFieldAsync", result.Errors[0]);
        Assert.Contains("ItemQueries.cs", result.Errors[0]);
        Assert.Contains("FromNumberAsync", result.Errors[1]);
    }

    [Fact]
    public void Should_ReportAnError_When_AFileDoesNotParse()
    {
        // An unbalanced brace hides the second method from the syntax tree; skipping it silently
        // would prune its snapshot.
        var result = Discover(
            """
            using SqlBound;

            public static partial class ItemQueries
            {
                public static void Broken() {

                [SqlQuery("SELECT 2")]
                public static partial Task<int> SecondAsync(DbConnection connection);
            }
            """);

        var error = Assert.Single(result.Errors);
        Assert.StartsWith("ItemQueries.cs", error);
        Assert.Contains("does not parse", error);
    }

    [Fact]
    public void Should_ReportAnError_When_TheAttributeCannotBeResolved()
    {
        // Without a SqlBound reference (an unrestored project) the attribute binds to nothing, and
        // skipping it would leave the query without a snapshot.
        var result = Discover(
            [],
            referenceSqlBound: false,
            ("ItemQueries.cs",
                """
                using SqlBound;

                public static partial class ItemQueries
                {
                    [SqlQuery("SELECT 1")]
                    public static partial Task<int> GetOneAsync(DbConnection connection);
                }
                """));

        Assert.Empty(result.Queries);
        var error = Assert.Single(result.Errors);
        Assert.Contains("GetOneAsync", error);
        Assert.Contains("SqlQuery", error);
    }

    private static DiscoveryResult Discover(string source) => Discover([], ("ItemQueries.cs", source));

    private static DiscoveryResult Discover(params (string Path, string Source)[] files) => Discover([], files);

    private static DiscoveryResult Discover(string[] symbols, params (string Path, string Source)[] files) =>
        Discover(symbols, referenceSqlBound: true, files);

    private static DiscoveryResult Discover(
        string[] symbols, bool referenceSqlBound, params (string Path, string Source)[] files)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest, preprocessorSymbols: symbols);
        var trees = files.Select(file => CSharpSyntaxTree.ParseText(
            Usings + file.Source, parseOptions, Path.Combine(ProjectDirectory, file.Path)));
        IEnumerable<MetadataReference> references = referenceSqlBound
            ? [.. FrameworkReferences, MetadataReference.CreateFromFile(typeof(SqlQueryAttribute).Assembly.Location)]
            : FrameworkReferences;
        var compilation = CSharpCompilation.Create(
            "App", trees, references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        return QueryDiscovery.Discover(compilation, ProjectDirectory);
    }
}
