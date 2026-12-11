using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SqlBound.Cli;

/// <summary>
/// Finds <c>[SqlQuery]</c>/<c>[SqlExecute]</c> command texts in a compilation of the project, the
/// way the analyzer reads them: the attribute must bind to SqlBound's own type, and the command
/// text is the compiler's constant value of its argument, so literals, <c>const</c>s,
/// <c>nameof</c> and constant interpolated strings all work, and an <c>#if</c> follows the
/// build's symbols. A query discovery cannot read is an error, never a silent skip: a skipped
/// query would get no snapshot, and its old one would be pruned.
/// </summary>
internal static class QueryDiscovery
{
    private const string QueryAttributeName = "SqlBound.SqlQueryAttribute";
    private const string ExecuteAttributeName = "SqlBound.SqlExecuteAttribute";

    /// <summary>
    /// Discovers every query in the project, across all its target frameworks: a query compiled
    /// for any one of them needs a snapshot.
    /// </summary>
    public static async Task<DiscoveryResult> DiscoverProjectAsync(
        string projectFile, string? configuration, CancellationToken cancellationToken)
    {
        var projectDirectory = Path.GetDirectoryName(projectFile)!; // A resolved project file always has a directory.
        var queries = new List<DiscoveredQuery>();
        var errors = new List<string>();
        foreach (var compilation in await ProjectCompiler.CompileAsync(projectFile, configuration, cancellationToken).ConfigureAwait(false))
        {
            var result = Discover(compilation, projectDirectory);
            queries.AddRange(result.Queries.Except(queries));
            errors.AddRange(result.Errors.Except(errors, StringComparer.Ordinal));
        }

        return new DiscoveryResult(queries, errors);
    }

    public static DiscoveryResult Discover(CSharpCompilation compilation, string projectDirectory)
    {
        var queries = new List<DiscoveredQuery>();
        var errors = new List<string>();
        foreach (var tree in compilation.SyntaxTrees)
        {
            var filePath = Path.GetRelativePath(projectDirectory, tree.FilePath);

            // A file that does not parse can hide a method from the tree, and with it a query.
            var parseError = tree.GetDiagnostics().FirstOrDefault(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
            if (parseError is not null)
            {
                errors.Add(
                    $"{filePath}: the file does not parse ({parseError.Id} at line {parseError.Location.GetLineSpan().StartLinePosition.Line + 1}: " +
                    $"{parseError.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}), so prepare cannot tell which queries it holds.");
                continue;
            }

            var model = compilation.GetSemanticModel(tree);
            var methods = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>();
            foreach (var method in methods.Where(method => method.AttributeLists.Count > 0))
            {
                var methodName = method.Identifier.ValueText;
                foreach (var attribute in method.AttributeLists.SelectMany(list => list.Attributes))
                {
                    var symbol = model.GetSymbolInfo(attribute);
                    var attributeType = (symbol.Symbol ?? symbol.CandidateSymbols.FirstOrDefault())?.ContainingType;
                    if (attributeType is null)
                    {
                        if (UnqualifiedName(attribute) is "SqlQuery" or "SqlQueryAttribute" or "SqlExecute" or "SqlExecuteAttribute")
                        {
                            errors.Add(
                                $"{filePath}: the [{attribute.Name}] attribute on '{methodName}' does not resolve to SqlBound's; " +
                                "check that the project restores and references SqlBound.");
                        }

                        continue;
                    }

                    var attributeName = attributeType.ToDisplayString();
                    if (attributeName is not (QueryAttributeName or ExecuteAttributeName))
                    {
                        continue;
                    }

                    var argument = attribute.ArgumentList?.Arguments.FirstOrDefault()?.Expression;
                    var constant = argument is null ? default : model.GetConstantValue(argument);
                    if (constant is { HasValue: true, Value: null })
                    {
                        // A null command text is the generator's SQLB001, like a blank one.
                        continue;
                    }

                    if (constant is not { HasValue: true, Value: string commandText })
                    {
                        errors.Add(
                            $"{filePath}: the command text of '{methodName}' is not a constant string the compiler can read; " +
                            "prepare cannot describe it. (Prepare runs no source generators, so a constant one emits cannot be read.)");
                        continue;
                    }

                    // A blank command text is the generator's SQLB001; the analyzer verifies nothing for it.
                    if (!string.IsNullOrWhiteSpace(commandText))
                    {
                        queries.Add(new DiscoveredQuery(
                            SnapshotKey.NormalizeLineEndings(commandText), methodName, filePath, attributeName == ExecuteAttributeName));
                    }
                }
            }
        }

        return new DiscoveryResult(queries, errors);
    }

    private static string UnqualifiedName(AttributeSyntax attribute) => attribute.Name switch
    {
        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
        AliasQualifiedNameSyntax aliased => aliased.Name.Identifier.ValueText,
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        _ => string.Empty,
    };
}

/// <summary>One discovered query: its command text (line endings normalized) and where it was declared.</summary>
internal sealed record DiscoveredQuery(string CommandText, string MethodName, string FilePath, bool IsExecute);

/// <summary>Everything one discovery pass found: queries, plus errors for queries it could not read.</summary>
internal sealed record DiscoveryResult(IReadOnlyList<DiscoveredQuery> Queries, IReadOnlyList<string> Errors);
