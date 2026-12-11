namespace SqlBound.Cli.IntegrationTests;

public sealed class ProjectFileTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("sqlbound-project-file-tests-");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void Should_ReturnTheFile_When_GivenAProjectFilePath()
    {
        var project = Touch("App.csproj");

        Assert.Equal(project, ProjectFile.Resolve(project, _root.FullName));
    }

    [Fact]
    public void Should_ReturnTheOnlyProject_When_GivenADirectory()
    {
        var project = Touch(Path.Combine("src", "App", "App.csproj"));

        Assert.Equal(project, ProjectFile.Resolve(Path.Combine(_root.FullName, "src", "App"), _root.FullName));
    }

    [Fact]
    public void Should_LookInTheCurrentDirectory_When_NoProjectIsGiven()
    {
        var project = Touch("App.csproj");

        Assert.Equal(project, ProjectFile.Resolve(null, _root.FullName));
    }

    [Fact]
    public void Should_ResolveARelativePathAgainstTheCurrentDirectory_When_GivenOne()
    {
        var project = Touch(Path.Combine("App", "App.csproj"));

        Assert.Equal(project, ProjectFile.Resolve(Path.Combine("App", "App.csproj"), _root.FullName));
    }

    [Fact]
    public void Should_Refuse_When_TheDirectoryHasNoProject()
    {
        // A repository root: prepare there would write a .sqlbound/ no build reads.
        Touch(Path.Combine("src", "App", "App.csproj"));

        var exception = Assert.Throws<ArgumentException>(() => ProjectFile.Resolve(null, _root.FullName));

        Assert.Contains("no .csproj", exception.Message);
        Assert.Contains("--project", exception.Message);
    }

    [Fact]
    public void Should_RefuseAndNameThem_When_TheDirectoryHasSeveralProjects()
    {
        Touch("App.csproj");
        Touch("App.Tests.csproj");

        var exception = Assert.Throws<ArgumentException>(() => ProjectFile.Resolve(null, _root.FullName));

        Assert.Contains("App.csproj", exception.Message);
        Assert.Contains("App.Tests.csproj", exception.Message);
        Assert.Contains("--project", exception.Message);
    }

    [Fact]
    public void Should_Refuse_When_TheProjectSharesItsFolderWithAnother()
    {
        // Both projects' builds read the folder's one .sqlbound/, so preparing either would prune
        // the other's snapshots.
        var project = Touch("App.csproj");
        Touch("App.Tests.csproj");

        var exception = Assert.Throws<ArgumentException>(() => ProjectFile.Resolve(project, _root.FullName));

        Assert.Contains("App.Tests.csproj", exception.Message);
        Assert.Contains(".sqlbound", exception.Message);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("Missing.csproj")]
    public void Should_Refuse_When_ThePathDoesNotExist(string name)
    {
        var exception = Assert.Throws<ArgumentException>(
            () => ProjectFile.Resolve(Path.Combine(_root.FullName, name), _root.FullName));

        Assert.Contains("does not exist", exception.Message);
    }

    [Theory]
    [InlineData("App.sln")]
    [InlineData("Program.cs")]
    public void Should_Refuse_When_TheFileIsNotACsproj(string name)
    {
        var file = Touch(name);

        var exception = Assert.Throws<ArgumentException>(() => ProjectFile.Resolve(file, _root.FullName));

        Assert.Contains(".csproj", exception.Message);
    }

    private string Touch(string relativePath)
    {
        var path = Path.Combine(_root.FullName, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); // A path under the root always has a directory.
        File.WriteAllText(path, string.Empty);
        return path;
    }
}
