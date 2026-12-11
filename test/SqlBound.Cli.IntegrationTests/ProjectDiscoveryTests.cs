using System.Text;
using Microsoft.CodeAnalysis.CSharp;

namespace SqlBound.Cli.IntegrationTests;

public sealed class ProjectDiscoveryTests : IDisposable
{
    private readonly DirectoryInfo _project = Directory.CreateTempSubdirectory("sqlbound-discovery-tests-");

    // TEMPORARY DIAGNOSTIC for the Windows CI failure; to be reverted.
    private readonly DateTime _started = DateTime.Now;

    public void Dispose()
    {
        try
        {
            _project.Delete(recursive: true);
            return;
        }
        catch (IOException) when (OperatingSystem.IsWindows())
        {
        }

        var report = new StringBuilder($"DIAG folder {_project.FullName} locked; test started {_started:HH:mm:ss.fff}\n");
        var ps = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            "powershell",
            "-NoProfile -Command \"Get-CimInstance Win32_Process | Where-Object { $_.CreationDate -ge (Get-Date).AddSeconds(-60) } | ForEach-Object { '{0} parent={1} {2:HH:mm:ss.fff} {3}' -f $_.ProcessId, $_.ParentProcessId, $_.CreationDate, $_.CommandLine }\"")
        { RedirectStandardOutput = true, UseShellExecute = false })!;
        report.Append(ps.StandardOutput.ReadToEnd());
        ps.WaitForExit();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(15))
        {
            Thread.Sleep(250);
            try
            {
                _project.Delete(recursive: true);
                report.Append($"DIAG deleted after {clock.ElapsedMilliseconds} ms\n");
                throw new InvalidOperationException(report.ToString());
            }
            catch (IOException exception)
            {
                report.Append($"DIAG {clock.ElapsedMilliseconds} ms: {exception.Message}\n");
            }
        }

        report.Append($"DIAG still locked; contents: {string.Join(", ", _project.EnumerateFileSystemInfos("*", SearchOption.AllDirectories).Select(info => info.FullName))}\n");
        throw new InvalidOperationException(report.ToString());
    }

    [Fact]
    public async Task Should_FindWhatTheCompilerCompiles_When_DiscoveringARealProject()
    {
        var projectFile = TestProject.Write(
            _project,
            targetFrameworks: "net8.0;net10.0",
            items: """<Using Include="SqlBound" /><Compile Remove="Excluded/**" />""");
        // No "using SqlBound;": the global using comes from the project's <Using> item.
        Write("ItemQueries.cs",
            """
            using System.Data.Common;

            public static partial class ItemQueries
            {
                [SqlQuery("SELECT 1")]
                public static partial Task<int> LiteralAsync(DbConnection connection);

                [SqlQuery(Shared.Sql)]
                public static partial Task<int> FromConstAsync(DbConnection connection);
            #if NET10_0_OR_GREATER
                [SqlQuery("SELECT 10")]
                public static partial Task<int> OnlyOnNet10Async(DbConnection connection);
            #endif
            }
            """);
        Write("Shared.cs", """public static class Shared { public const string Sql = "SELECT 'shared'"; }""");
        Write("Excluded/Old.cs",
            """
            public static partial class Old
            {
                [SqlQuery("SELECT 'excluded'")]
                public static partial Task<int> GoneAsync(System.Data.Common.DbConnection connection);
            }
            """);
        // A code page 1252 file with no byte order mark, as an older editor saves it.
        File.WriteAllBytes(
            Path.Combine(_project.FullName, "Legacy.cs"),
            CodePage1252(
                """
                public static partial class Legacy
                {
                    [SqlQuery("SELECT 'Café'")]
                    public static partial Task<string> NameAsync(System.Data.Common.DbConnection connection);
                }
                """));

        var result = await QueryDiscovery.DiscoverProjectAsync(projectFile, configuration: null, TestContext.Current.CancellationToken);

        Assert.Empty(result.Errors);
        Assert.Equal(
            [LegacyText, "SELECT 'shared'", "SELECT 1", "SELECT 10"],
            result.Queries.Select(query => query.CommandText).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Should_ReadTheCurrentConstant_When_ItLivesInAReferencedProject()
    {
        // The library is never built by the test: prepare builds it, as dotnet build would, so a
        // constant edited there is read as it now stands, not from an old assembly.
        Write("Lib/Lib.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
            </Project>
            """);
        Write("Lib/Queries.cs", """namespace Lib; public static class Queries { public const string Sql = "SELECT 'first'"; }""");
        var appDirectory = _project.CreateSubdirectory("App");
        var projectFile = TestProject.Write(appDirectory, items: """<ProjectReference Include="../Lib/Lib.csproj" />""");
        Write("App/ItemQueries.cs",
            """
            using SqlBound;

            public static partial class ItemQueries
            {
                [SqlQuery(Lib.Queries.Sql)]
                public static partial Task<int> FromLibAsync(System.Data.Common.DbConnection connection);
            }
            """);

        var first = await QueryDiscovery.DiscoverProjectAsync(projectFile, configuration: null, TestContext.Current.CancellationToken);
        Write("Lib/Queries.cs", """namespace Lib; public static class Queries { public const string Sql = "SELECT 'second'"; }""");
        var second = await QueryDiscovery.DiscoverProjectAsync(projectFile, configuration: null, TestContext.Current.CancellationToken);

        Assert.Empty(first.Errors);
        Assert.Equal("SELECT 'first'", Assert.Single(first.Queries).CommandText);
        Assert.Equal("SELECT 'second'", Assert.Single(second.Queries).CommandText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Should_ReadAnInternalConstant_When_TheLibraryGrantsTheProjectFriendAccess(bool signed)
    {
        var signing = string.Empty;
        var friend = "App";
        if (signed)
        {
            // Both sign with the repository's key, the one SqlBound.dll carries.
            File.Copy(KeyFile(), Path.Combine(_project.FullName, "key.snk"));
            signing = "<SignAssembly>true</SignAssembly><AssemblyOriginatorKeyFile>../key.snk</AssemblyOriginatorKeyFile>";
            friend = $"App, PublicKey={Convert.ToHexString(typeof(SqlQueryAttribute).Assembly.GetName().GetPublicKey()!)}"; // SqlBound.dll is signed.
        }

        Write("Lib/Lib.csproj",
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework>{signing}</PropertyGroup>
            </Project>
            """);
        Write("Lib/Queries.cs",
            $$"""
            [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("{{friend}}")]

            namespace Lib;

            internal static class Queries
            {
                internal const string Sql = "SELECT 'friend'";
            }
            """);
        var appDirectory = _project.CreateSubdirectory("App");
        var projectFile = TestProject.Write(
            appDirectory,
            items: $"""<ProjectReference Include="../Lib/Lib.csproj" /></ItemGroup><PropertyGroup>{signing}</PropertyGroup><ItemGroup>""");
        Write("App/ItemQueries.cs",
            """
            using SqlBound;

            public static partial class ItemQueries
            {
                [SqlQuery(Lib.Queries.Sql)]
                public static partial Task<int> FromFriendAsync(System.Data.Common.DbConnection connection);
            }
            """);

        var result = await QueryDiscovery.DiscoverProjectAsync(projectFile, configuration: null, TestContext.Current.CancellationToken);

        Assert.Empty(result.Errors);
        Assert.Equal("SELECT 'friend'", Assert.Single(result.Queries).CommandText);
    }

    [Theory]
    [InlineData(null, new[] { "SELECT 'any'" })]
    [InlineData("Release", new[] { "SELECT 'any'", "SELECT 'release'" })]
    public async Task Should_FollowTheConfiguration_When_OneIsGiven(string? configuration, string[] expected)
    {
        var projectFile = TestProject.Write(_project);
        Write("ItemQueries.cs",
            """
            using SqlBound;

            public static partial class ItemQueries
            {
                [SqlQuery("SELECT 'any'")]
                public static partial Task<int> AnyAsync(System.Data.Common.DbConnection connection);
            #if RELEASE
                [SqlQuery("SELECT 'release'")]
                public static partial Task<int> ReleaseAsync(System.Data.Common.DbConnection connection);
            #endif
            }
            """);

        var result = await QueryDiscovery.DiscoverProjectAsync(projectFile, configuration, TestContext.Current.CancellationToken);

        Assert.Equal(expected, result.Queries.Select(query => query.CommandText));
    }

    [Fact]
    public async Task Should_SplitTheSymbolsAsTheCompilerDoes_When_DefineConstantsUsesCommasAndSpaces()
    {
        var projectFile = TestProject.Write(
            _project,
            items: "</ItemGroup><PropertyGroup><DefineConstants>$(DefineConstants),FEATURE_X FEATURE_Y</DefineConstants></PropertyGroup><ItemGroup>");
        Write("ItemQueries.cs",
            """
            using SqlBound;

            public static partial class ItemQueries
            {
            #if FEATURE_X
                [SqlQuery("SELECT 'x'")]
                public static partial Task<int> XAsync(System.Data.Common.DbConnection connection);
            #endif
            #if FEATURE_Y
                [SqlQuery("SELECT 'y'")]
                public static partial Task<int> YAsync(System.Data.Common.DbConnection connection);
            #endif
            }
            """);

        var result = await QueryDiscovery.DiscoverProjectAsync(projectFile, configuration: null, TestContext.Current.CancellationToken);

        Assert.Equal(["SELECT 'x'", "SELECT 'y'"], result.Queries.Select(query => query.CommandText));
    }

    [Fact]
    public async Task Should_Throw_When_ACompileItemDoesNotExist()
    {
        // A file a build target writes into obj/ exists only after a build; skipping it would
        // prune the snapshots of the queries it holds.
        var projectFile = TestProject.Write(_project, items: """<Compile Include="obj/Generated.cs" />""");
        Write("ItemQueries.cs", "public static class ItemQueries { }");

        var exception = await Assert.ThrowsAsync<ProjectLoadException>(
            () => QueryDiscovery.DiscoverProjectAsync(projectFile, configuration: null, TestContext.Current.CancellationToken));

        Assert.Contains("Generated.cs", exception.Message);
        Assert.Contains("build", exception.Message);
    }

    [Fact]
    public async Task Should_ParseWithTheNewestSyntax_When_TheProjectsLangVersionIsUnknownToTheTool()
    {
        var projectFile = TestProject.Write(_project, items: "</ItemGroup><PropertyGroup><LangVersion>99.0</LangVersion></PropertyGroup><ItemGroup>");
        Write("ItemQueries.cs",
            """
            using SqlBound;

            public static partial class ItemQueries
            {
                [SqlQuery("SELECT 1")]
                public static partial Task<int> OneAsync(System.Data.Common.DbConnection connection);
            }
            """);

        var result = await QueryDiscovery.DiscoverProjectAsync(projectFile, configuration: null, TestContext.Current.CancellationToken);

        Assert.Empty(result.Errors);
        Assert.Equal("SELECT 1", Assert.Single(result.Queries).CommandText);
    }

    [Fact]
    public async Task Should_ParseAsPreview_When_TheProjectsLangVersionIsUnknownToTheTool()
    {
        var projectFile = TestProject.Write(_project, items: "</ItemGroup><PropertyGroup><LangVersion>99.0</LangVersion></PropertyGroup><ItemGroup>");
        Write("ItemQueries.cs", "public static class ItemQueries { }");

        var compilation = Assert.Single(await ProjectCompiler.CompileAsync(projectFile, configuration: null, TestContext.Current.CancellationToken));

        Assert.All(compilation.SyntaxTrees, tree => Assert.Equal(LanguageVersion.Preview, ((CSharpParseOptions)tree.Options).SpecifiedLanguageVersion));
    }

    [Fact]
    public async Task Should_Throw_When_TheProjectNamesNoTargetFramework()
    {
        // No SDK, so restore has nothing to fail on and MSBuild evaluates the project cleanly.
        var projectFile = Path.Combine(_project.FullName, "NoFramework.csproj");
        File.WriteAllText(projectFile, """<Project><Target Name="Restore" /></Project>""");

        var exception = await Assert.ThrowsAsync<ProjectLoadException>(
            () => QueryDiscovery.DiscoverProjectAsync(projectFile, configuration: null, TestContext.Current.CancellationToken));

        Assert.Equal($"'{projectFile}' names no target framework.", exception.Message);
    }

    [Fact]
    public async Task Should_StopAndCancel_When_TheTokenIsCancelledWhileMSBuildRuns()
    {
        var projectFile = TestProject.Write(_project, targetFrameworks: "net8.0;net10.0");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromMilliseconds(300));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => QueryDiscovery.DiscoverProjectAsync(projectFile, configuration: null, cancellation.Token));
    }

    [Fact]
    public async Task Should_ThrowWithMSBuildsOutput_When_TheProjectCannotBeEvaluated()
    {
        var projectFile = Path.Combine(_project.FullName, "Broken.csproj");
        File.WriteAllText(projectFile, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup>");

        var exception = await Assert.ThrowsAsync<ProjectLoadException>(
            () => QueryDiscovery.DiscoverProjectAsync(projectFile, configuration: null, TestContext.Current.CancellationToken));

        Assert.Contains("Broken.csproj", exception.Message);
    }

    // What the compiler on this machine reads from the code page 1252 bytes: 'Café' wherever the
    // system's ANSI code page is 1252.
    private static string LegacyText
    {
        get
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(0).GetString(CodePage1252("SELECT 'Café'"));
        }
    }

    private static string KeyFile()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var key = Path.Combine(directory.FullName, "sqlbound.snk");
            if (File.Exists(key))
            {
                return key;
            }
        }

        throw new InvalidOperationException($"No sqlbound.snk above '{AppContext.BaseDirectory}'.");
    }

    private void Write(string relativePath, string source)
    {
        var path = Path.Combine(_project.FullName, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); // A path under the project always has a directory.
        File.WriteAllText(path, source);
    }

    private static byte[] CodePage1252(string text)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1252).GetBytes(text);
    }
}
