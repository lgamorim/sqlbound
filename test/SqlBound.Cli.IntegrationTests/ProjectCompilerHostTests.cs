namespace SqlBound.Cli.IntegrationTests;

/// <summary>
/// Changes the process's <c>DOTNET_HOST_PATH</c>, which every prepare test reads, so it runs alone.
/// </summary>
[Collection(nameof(ProjectCompilerHostTests))]
public sealed class ProjectCompilerHostTests : IDisposable
{
    private readonly DirectoryInfo _project = Directory.CreateTempSubdirectory("sqlbound-host-tests-");
    private readonly string? _hostPath = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("DOTNET_HOST_PATH", _hostPath);
        _project.Delete(recursive: true);
    }

    [Fact]
    public async Task Should_ThrowAProjectLoadException_When_DotnetCannotBeStarted()
    {
        var projectFile = TestProject.Write(_project);
        var missing = Path.Combine(_project.FullName, "no-such-dotnet.exe");
        Environment.SetEnvironmentVariable("DOTNET_HOST_PATH", missing);

        var exception = await Assert.ThrowsAsync<ProjectLoadException>(
            () => QueryDiscovery.DiscoverProjectAsync(projectFile, configuration: null, TestContext.Current.CancellationToken));

        Assert.Contains(missing, exception.Message);
    }
}

[CollectionDefinition(nameof(ProjectCompilerHostTests), DisableParallelization = true)]
public sealed class ProjectCompilerHostTestsCollection;
