namespace SqlBound.Migrations;

/// <summary>
/// Reads what a migration script says about how it runs. A script whose first line is
/// <c>-- sqlbound:no-transaction</c> runs outside a transaction, for statements a transaction
/// refuses (PostgreSQL's <c>CREATE INDEX CONCURRENTLY</c>, SQLite's <c>VACUUM</c>, SQL Server's
/// <c>ALTER DATABASE</c>). ADR 0006 records the header.
/// </summary>
internal static class MigrationScript
{
    private const string NoTransactionHeader = "-- sqlbound:no-transaction";

    /// <summary>Whether the script's first line, ignoring surrounding whitespace, is the no-transaction header.</summary>
    internal static bool OptsOutOfTransaction(string script)
    {
        var end = script.IndexOf('\n', StringComparison.Ordinal);
        var firstLine = end < 0 ? script : script[..end];
        return firstLine.Trim().Equals(NoTransactionHeader, StringComparison.Ordinal);
    }
}
