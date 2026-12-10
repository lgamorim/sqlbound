using System.Data;
using System.Data.Common;
using System.Reflection;
using System.Runtime.CompilerServices;
using SqlBound.Introspection;
using SqlBound.IntegrationTests.ClashSamples;
using SqlBound.Migrations;
using SqlBound.MySql;
using SqlBound.Npgsql;
using SqlBound.Sqlite;
using SqlBound.SqlServer;

namespace SqlBound.IntegrationTests;

/// <summary>
/// Guards the Dapper-coexistence rule that no SqlBound assembly defines an extension method a
/// connection can bind to under one of Dapper's names (<c>Query*</c>, <c>Execute*</c>,
/// <c>ExecuteScalar*</c>). A compile-time check alone is not enough: an extension on
/// <see cref="DbConnection"/> is a better match than Dapper's on <see cref="IDbConnection"/>, so it
/// would take over consumers' Dapper calls with no ambiguity error at all.
/// </summary>
public sealed class DapperNameClashTests
{
    private static readonly Assembly[] ShippedAssemblies =
    [
        typeof(SqlSession).Assembly,
        typeof(IQueryDescriber).Assembly,
        typeof(IDatabaseAdmin).Assembly,
        typeof(MySqlDatabaseAdmin).Assembly,
        typeof(NpgsqlDatabaseAdmin).Assembly,
        typeof(SqliteDatabaseAdmin).Assembly,
        typeof(SqlServerDatabaseAdmin).Assembly,
    ];

    private static readonly string[] DapperPrefixes = ["Query", "Execute"];

    [Fact]
    public void Should_DefineNoDapperNamedExtensionOnAConnection_When_ScanningEveryShippedAssembly()
    {
        var clashes = FindClashes(ShippedAssemblies.SelectMany(assembly => assembly.GetExportedTypes()));

        Assert.Empty(clashes);
    }

    [Fact]
    public void Should_ReportExactlyTheExtensionsAConnectionCanBindTo_When_ScanningTheSamples()
    {
        var clashes = FindClashes([typeof(SampleExtensions)]);

        Assert.Equal(
            [
                nameof(SampleExtensions.ExecuteClashOnIDbConnection),
                nameof(SampleExtensions.ExecuteClashOnUnconstrainedGeneric),
                nameof(SampleExtensions.ExecuteScalarClashOnConnectionConstrainedGeneric),
                nameof(SampleExtensions.ExecuteScalarClashOnIAsyncDisposable),
                nameof(SampleExtensions.ExecuteScalarClashOnSqliteConnection),
                nameof(SampleExtensions.QueryClashOnClassConstrainedGeneric),
                nameof(SampleExtensions.QueryClashOnDbConnection),
                nameof(SampleExtensions.QueryClashOnObject),
            ],
            clashes.Select(name => name[(name.LastIndexOf('.') + 1)..]).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Should_ScanEveryRuntimeProject_When_ListingTheShippedAssemblies()
    {
        // Every project under src/ ships a runtime assembly except the dotnet tool and the
        // generator, which consumers never reference from their code.
        var source = Path.Combine(RepositoryRoot(), "src");
        var runtimeProjects = Directory.GetFiles(source, "*.csproj", SearchOption.AllDirectories)
            .Where(project => !File.ReadAllText(project).Contains("<PackAsTool>true</PackAsTool>", StringComparison.Ordinal))
            .Where(project => !File.ReadAllText(project).Contains("<IsRoslynComponent>true</IsRoslynComponent>", StringComparison.Ordinal))
            .Select(Path.GetFileNameWithoutExtension)
            .Order(StringComparer.Ordinal);

        Assert.Equal(
            runtimeProjects,
            ShippedAssemblies.Select(assembly => assembly.GetName().Name).Order(StringComparer.Ordinal));
    }

    private static List<string> FindClashes(IEnumerable<Type> types) =>
        types
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(method => method.IsDefined(typeof(ExtensionAttribute), inherit: false))
            .Where(method => DapperPrefixes.Any(prefix => method.Name.StartsWith(prefix, StringComparison.Ordinal)))
            .Where(method => ExtendsAConnection(method.GetParameters()[0].ParameterType))
            .Select(method => $"{method.DeclaringType!.FullName}.{method.Name}")
            .ToList();

    /// <summary>
    /// Whether some connection can be passed as an extension's receiver: a connection type, a type
    /// every connection derives from or implements (<see cref="IDbConnection"/>,
    /// <see cref="IAsyncDisposable"/>, <see cref="object"/>, …), or a type parameter whose every
    /// constraint a connection can meet, no constraint at all included.
    /// </summary>
    private static bool ExtendsAConnection(Type receiver)
    {
        if (receiver.IsGenericParameter)
        {
            // Connections are classes, so a struct-constrained parameter (unmanaged included) can
            // never be one; new() is left out, since concrete connections have public constructors.
            return !receiver.GenericParameterAttributes.HasFlag(GenericParameterAttributes.NotNullableValueTypeConstraint)
                && receiver.GetGenericParameterConstraints().All(ExtendsAConnection);
        }

        return receiver.IsAssignableFrom(typeof(DbConnection)) || typeof(IDbConnection).IsAssignableFrom(receiver);
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "sqlbound.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException($"No sqlbound.slnx above '{AppContext.BaseDirectory}'.");
    }
}
