using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace SqlBound.Generators.UnitTests;

/// <summary>
/// Runs <see cref="SqlQueryVerificationAnalyzer"/> the way a real build does: over the compilation
/// <em>after</em> <see cref="SqlQueryGenerator"/> has added the partial implementations, with
/// in-memory additional files standing in for the committed <c>.sqlbound/</c> snapshots.
/// </summary>
internal static class AnalyzerHarness
{
    private static readonly IReadOnlyList<MetadataReference> References = CreateReferences();

    public static Task<IReadOnlyList<Diagnostic>> RunAsync(
        string source, params (string Path, string Content)[] additionalFiles) =>
        RunAsync([(string.Empty, source)], additionalFiles);

    /// <summary>Runs over several source files, each parsed with the given path.</summary>
    public static async Task<IReadOnlyList<Diagnostic>> RunAsync(
        IReadOnlyList<(string Path, string Text)> sources, params (string Path, string Content)[] additionalFiles)
    {
        var compilation = CSharpCompilation.Create(
            "SqlBound.Generators.UnitTests.AnalyzerTarget",
            [.. sources.Select(source => CSharpSyntaxTree.ParseText(source.Text, path: source.Path))],
            References,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));

        var driver = CSharpGeneratorDriver
            .Create(new SqlQueryGenerator())
            .RunGeneratorsAndUpdateCompilation(compilation, out var generatedCompilation, out _);

        // A target the generator accepted must compile once the implementations are added, or
        // every analyzer assertion is meaningless. A target with a deliberate usage error is left
        // alone: the generator reports it and emits nothing, so the definition has no implementation.
        var generatorDiagnostics = driver.GetRunResult().Diagnostics;
        var compileErrors = generatedCompilation
            .GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .ToList();
        if (generatorDiagnostics.IsEmpty && compileErrors.Count > 0)
        {
            throw new InvalidOperationException(
                "The analyzer target does not compile after generation: " + string.Join("; ", compileErrors));
        }

        var options = new AnalyzerOptions(
            [.. additionalFiles.Select(file => (AdditionalText)new InMemoryAdditionalText(file.Path, file.Content))]);
        var withAnalyzers = generatedCompilation.WithAnalyzers(
            ImmutableArray.Create<DiagnosticAnalyzer>(new SqlQueryVerificationAnalyzer()), options);
        return await withAnalyzers.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
    }

    private static IReadOnlyList<MetadataReference> CreateReferences()
    {
        var trustedAssemblies = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator);
        var references = trustedAssemblies
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToList();
        references.Add(MetadataReference.CreateFromFile(typeof(SqlQueryAttribute).Assembly.Location));
        return references;
    }

    private sealed class InMemoryAdditionalText(string path, string content) : AdditionalText
    {
        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default) =>
            SourceText.From(content);
    }
}
