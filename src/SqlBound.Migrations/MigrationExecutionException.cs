namespace SqlBound.Migrations;

/// <summary>
/// Thrown when a migration's script fails to execute against the database. When the migration ran in
/// a transaction, it is rolled back before this is raised, so no partial change or ledger row
/// survives. On MySQL, and for a script that opts out with <c>-- sqlbound:no-transaction</c>, the
/// statements that ran before the failure remain. The database's own exception is the
/// <see cref="Exception.InnerException"/>.
/// </summary>
public sealed class MigrationExecutionException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="MigrationExecutionException"/> class.</summary>
    /// <param name="version">The version of the migration that failed.</param>
    /// <param name="name">The name of the migration that failed.</param>
    /// <param name="innerException">The database exception that caused the failure.</param>
    public MigrationExecutionException(long version, string name, Exception innerException)
        : base($"migration {version}_{name} failed: {innerException.Message}", innerException)
    {
        Version = version;
        Name = name;
    }

    /// <summary>The version of the migration that failed.</summary>
    public long Version { get; }

    /// <summary>The name of the migration that failed.</summary>
    public string Name { get; }
}
