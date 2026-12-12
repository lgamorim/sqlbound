namespace SqlBound.Generators;

/// <summary>
/// The value-equatable model of one valid <c>[SqlQuery]</c> method, extracted from the semantic
/// model in the pipeline's transform step. Emission works exclusively from this model so that
/// incremental caching can skip regeneration whenever the model is unchanged.
/// </summary>
internal sealed record QueryMethodModel(
    string Namespace,
    EquatableArray<ContainingTypeModel> ContainingTypes,
    string Accessibility,
    string MethodName,
    bool IsExtensionMethod,
    string CommandText,
    string ReturnTypeText,
    ResultShape Shape,
    ResultElementKind ElementKind,
    RowMappingKind RowMapping,
    string RowTypeText,
    EquatableArray<ColumnModel> Columns,
    EquatableArray<MethodParameterModel> Parameters);

/// <summary>The result shape a query method's return type declares, driving body emission.</summary>
internal enum ResultShape
{
    RowList,
    SingleRow,
    OptionalRow,
    Stream,
    Execute,
    ExecuteDiscard,
}

/// <summary>How row columns reach the row instance: through the single parameterized public
/// constructor, or through settable properties on a parameterless-constructible type.</summary>
internal enum RowMappingKind
{
    Constructor,
    Properties,
}

/// <summary>Whether the result element is a constructor-mapped row or a first-column scalar.
/// For scalars, <c>Columns</c> holds a single nameless entry describing the conversion.</summary>
internal enum ResultElementKind
{
    Row,
    Scalar,
}

/// <summary>One type in the (outermost-first) declaration chain wrapping the query method.</summary>
internal sealed record ContainingTypeModel(string Keyword, string Name);

/// <summary>One row-type constructor parameter, read from the result set column of the same name.</summary>
internal sealed record ColumnModel(string Name, string TypeText, string GetterInvocation, bool IsNullable);

/// <summary>One parameter of the query method, classified by the role it plays in the generated body.
/// <paramref name="CanBeNull"/> and <paramref name="IsBinary"/> are meaningful for scalars only: a
/// null argument binds as <c>DBNull.Value</c>, typed as unbounded binary when <paramref name="IsBinary"/>,
/// since SQL Server sends an untyped null as nvarchar, which a varbinary column rejects.</summary>
internal sealed record MethodParameterModel(
    string Name, string TypeText, ParameterKind Kind, bool CanBeNull = false, bool IsBinary = false);

/// <summary>The role a method parameter plays in the generated implementation.</summary>
internal enum ParameterKind
{
    Connection,
    Transaction,
    CancellationToken,
    Scalar,
}
