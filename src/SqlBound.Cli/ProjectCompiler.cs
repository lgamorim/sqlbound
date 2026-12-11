using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace SqlBound.Cli;

/// <summary>
/// Builds a Roslyn compilation of a project for each of its target frameworks, from the inputs
/// MSBuild itself would hand the compiler: the <c>Compile</c> items, <c>DefineConstants</c>,
/// <c>LangVersion</c>, <c>CodePage</c> and resolved references, with the SDK's own generated global
/// usings among the <c>Compile</c> items, all in the chosen configuration. MSBuild runs out of
/// process (<c>dotnet msbuild -getProperty/-getItem</c>, SDK 8 or later) after a restore. The
/// project itself is not built, but its referenced projects are, as <c>dotnet build</c> would
/// build them, so a constant declared in one is read as it now stands.
/// </summary>
internal static class ProjectCompiler
{
    // Set by a parent dotnet process (dotnet test, an SDK-hosted run); they would point the child
    // MSBuild at the parent's SDK instead of the one the project's global.json picks.
    private static readonly string[] InheritedMSBuildVariables =
        ["MSBuildExtensionsPath", "MSBuildSDKsPath", "MSBUILD_EXE_PATH", "MSBuildLoadMicrosoftTargetsReadOnly"];

    // The Csc task splits DefineConstants on these, not on ';' alone.
    private static readonly char[] SymbolSeparators = [',', ';', ' '];

    public static async Task<IReadOnlyList<CSharpCompilation>> CompileAsync(
        string projectFile, string? configuration, CancellationToken cancellationToken)
    {
        string[] configurationArguments = configuration is null ? [] : [$"-p:Configuration={configuration}"];
        using var frameworks = await EvaluateAsync(
            projectFile,
            [.. configurationArguments, "-t:Restore", "-getProperty:TargetFramework", "-getProperty:TargetFrameworks"],
            cancellationToken).ConfigureAwait(false);
        var properties = frameworks.RootElement.GetProperty("Properties");
        var targetFrameworks = Split(properties.GetProperty("TargetFrameworks").GetString());
        if (targetFrameworks.Length == 0)
        {
            targetFrameworks = Split(properties.GetProperty("TargetFramework").GetString());
        }

        if (targetFrameworks.Length == 0)
        {
            throw new ProjectLoadException($"'{projectFile}' names no target framework.");
        }

        var compilations = new List<CSharpCompilation>();
        foreach (var targetFramework in targetFrameworks)
        {
            using var inputs = await EvaluateAsync(
                projectFile,
                [
                    .. configurationArguments,
                    $"-p:TargetFramework={targetFramework}",
                    // ResolveReferences builds referenced projects; GenerateGlobalUsings writes
                    // obj/<tfm>/<name>.GlobalUsings.g.cs. Both are what a build would do.
                    "-t:ResolveReferences;GenerateGlobalUsings",
                    "-getProperty:DefineConstants",
                    "-getProperty:LangVersion",
                    "-getProperty:CodePage",
                    "-getProperty:AssemblyName",
                    "-getProperty:SignAssembly",
                    "-getProperty:AssemblyOriginatorKeyFile",
                    "-getItem:Compile",
                    "-getItem:ReferencePath",
                ],
                cancellationToken).ConfigureAwait(false);
            compilations.Add(await CreateCompilationAsync(projectFile, inputs.RootElement, cancellationToken).ConfigureAwait(false));
        }

        return compilations;
    }

    private static async Task<CSharpCompilation> CreateCompilationAsync(
        string projectFile, JsonElement inputs, CancellationToken cancellationToken)
    {
        var properties = inputs.GetProperty("Properties");
        var items = inputs.GetProperty("Items");
        // A LangVersion newer than this Roslyn knows gets the newest syntax it has; a file that
        // still does not parse is reported by discovery rather than read partially.
        var languageVersion = LanguageVersionFacts.TryParse(properties.GetProperty("LangVersion").GetString(), out var parsed)
            ? parsed
            : LanguageVersion.Preview;
        var parseOptions = new CSharpParseOptions(
            languageVersion,
            preprocessorSymbols: (properties.GetProperty("DefineConstants").GetString() ?? string.Empty)
                .Split(SymbolSeparators, StringSplitOptions.RemoveEmptyEntries));
        var codePage = properties.GetProperty("CodePage").GetString();

        var trees = new List<SyntaxTree>();
        foreach (var path in FullPaths(items, "Compile"))
        {
            // A file a build target writes exists only after a build, and may hold queries.
            if (!File.Exists(path))
            {
                throw new ProjectLoadException(
                    $"the compile item '{path}' does not exist; a build target probably generates it, so build the project before running prepare.");
            }

            var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            trees.Add(CSharpSyntaxTree.ParseText(SourceDecoder.Decode(bytes, codePage), parseOptions, path, cancellationToken: cancellationToken));
        }

        var references = new List<MetadataReference>();
        foreach (var path in FullPaths(items, "ReferencePath"))
        {
            references.Add(File.Exists(path)
                ? MetadataReference.CreateFromFile(path)
                : throw new ProjectLoadException($"the reference '{path}' does not exist after resolving the project's references."));
        }

        // The project's own name, and its key when it signs, so a library's InternalsVisibleTo
        // grants this compilation the access it grants the real build. Public signing needs only
        // the public half of the key.
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true);
        var keyFile = properties.GetProperty("AssemblyOriginatorKeyFile").GetString();
        if (string.Equals(properties.GetProperty("SignAssembly").GetString(), "true", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrEmpty(keyFile))
        {
            options = options
                .WithCryptoKeyFile(Path.GetFullPath(keyFile, Path.GetDirectoryName(projectFile)!)) // A resolved project file always has a directory.
                .WithPublicSign(true)
                .WithStrongNameProvider(new DesktopStrongNameProvider());
        }

        return CSharpCompilation.Create(properties.GetProperty("AssemblyName").GetString(), trees, references, options);
    }

    private static async Task<JsonDocument> EvaluateAsync(
        string projectFile, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(projectFile)!, // A resolved project file always has a directory.
        };
        startInfo.ArgumentList.Add("msbuild");
        startInfo.ArgumentList.Add(projectFile);
        startInfo.ArgumentList.Add("-nologo");

        // All the work in this one process, so killing it and waiting for it on cancellation leaves
        // nothing running: no worker nodes (they start in this folder, and nothing would wait for
        // them), no idle nodes left behind for a later build, and no MSBuild server, which is not
        // this process's child.
        startInfo.ArgumentList.Add("-maxCpuCount:1");
        startInfo.ArgumentList.Add("-nodeReuse:false");
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        foreach (var variable in InheritedMSBuildVariables)
        {
            startInfo.Environment.Remove(variable);
        }

        Process process;
        try
        {
            process = Process.Start(startInfo)!; // Never null with UseShellExecute = false: it throws instead.
        }
        catch (Win32Exception exception)
        {
            throw new ProjectLoadException(
                $"could not start '{startInfo.FileName} msbuild' ({exception.Message}); prepare needs the .NET SDK on PATH.");
        }

        using var started = process;
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Kill only asks the process to end. Wait until it has, so a cancelled run leaves no
            // MSBuild behind still holding the project's files or folder. WaitForExit waits on the
            // process handle itself; WaitForExitAsync returns once the exit code can be read, and on
            // Windows that comes before the process has let go of its working directory.
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            throw;
        }

        var stdout = await output.ConfigureAwait(false);
        var stderr = await error.ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            throw new ProjectLoadException(
                $"'dotnet msbuild' could not evaluate '{projectFile}' (exit code {process.ExitCode}):\n{(stdout + stderr).Trim()}");
        }

        try
        {
            return JsonDocument.Parse(stdout);
        }
        catch (JsonException)
        {
            throw new ProjectLoadException(
                $"'dotnet msbuild' gave unexpected output for '{projectFile}'; prepare needs the .NET 8 SDK or later:\n{stdout.Trim()}");
        }
    }

    private static IEnumerable<JsonElement> Items(JsonElement items, string name) =>
        items.TryGetProperty(name, out var list) ? list.EnumerateArray() : [];

    private static IEnumerable<string> FullPaths(JsonElement items, string name) =>
        Items(items, name).Select(item => item.GetProperty("FullPath").GetString()).OfType<string>();

    private static string[] Split(string? value) =>
        (value ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>MSBuild could not hand over the project's compiler inputs.</summary>
internal sealed class ProjectLoadException(string message) : Exception(message);
