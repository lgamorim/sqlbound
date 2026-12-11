namespace SqlBound.Cli.IntegrationTests;

/// <summary>
/// Writes a consumer project for prepare to compile. It references the built SqlBound assembly by
/// path rather than the repository's project, so restoring it never touches the repository's own
/// <c>obj/</c> folders while other tests run.
/// </summary>
internal static class TestProject
{
    public static string Write(DirectoryInfo directory, string targetFrameworks = "net10.0", string items = "")
    {
        var path = Path.Combine(directory.FullName, "App.csproj");
        File.WriteAllText(
            path,
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFrameworks>{targetFrameworks}</TargetFrameworks>
                <ImplicitUsings>enable</ImplicitUsings>
              </PropertyGroup>
              <ItemGroup>
                <Reference Include="SqlBound" HintPath="{typeof(SqlQueryAttribute).Assembly.Location}" />
                {items}
              </ItemGroup>
            </Project>
            """);
        return path;
    }
}
