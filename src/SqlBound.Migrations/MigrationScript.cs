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
    internal static bool OptsOutOfTransaction(string script) =>
        FirstLine(script).Equals(NoTransactionHeader, StringComparison.Ordinal);

    /// <summary>
    /// Throws when the script's first line is meant as a directive but is not the header: a comment
    /// that names <c>sqlbound</c> followed by a colon, such as <c>--sqlbound:no-transaction</c> or
    /// <c>-- sqlbound: notransaction</c>. Ignored, such a line would run the script in a transaction
    /// it asked to avoid, which SQLite does silently for <c>PRAGMA foreign_keys</c>.
    /// </summary>
    /// <param name="script">The script's text.</param>
    /// <param name="fileName">The script's file name, for the message.</param>
    /// <exception cref="MigrationFormatException">The first line is an unknown directive.</exception>
    internal static void ValidateDirective(string script, string fileName)
    {
        var firstLine = FirstLine(script);
        if (firstLine.Equals(NoTransactionHeader, StringComparison.Ordinal) || !firstLine.StartsWith("--", StringComparison.Ordinal))
        {
            return;
        }

        var comment = firstLine[2..].TrimStart();
        if (comment.StartsWith("sqlbound", StringComparison.OrdinalIgnoreCase)
            && comment["sqlbound".Length..].TrimStart().StartsWith(':'))
        {
            throw new MigrationFormatException(
                $"'{fileName}' starts with '{firstLine}', which is not a sqlbound directive; the only one is "
                + $"'{NoTransactionHeader}', alone on the first line.");
        }
    }

    /// <summary>
    /// Whether the script holds anything but whitespace, <c>--</c> line comments and <c>/* */</c>
    /// block comments: the down file <c>migrate add</c> writes holds only a comment until it is filled
    /// in, and running it would revert nothing. A MySQL executable comment (<c>/*! … */</c>) counts as
    /// SQL.
    /// </summary>
    internal static bool HasSql(string script)
    {
        var index = 0;
        while (index < script.Length)
        {
            if (char.IsWhiteSpace(script[index]))
            {
                index++;
            }
            else if (string.CompareOrdinal(script, index, "--", 0, 2) == 0)
            {
                var end = script.IndexOf('\n', index);
                index = end < 0 ? script.Length : end + 1;
            }
            else if (string.CompareOrdinal(script, index, "/*", 0, 2) == 0
                && string.CompareOrdinal(script, index, "/*!", 0, 3) != 0)
            {
                var end = script.IndexOf("*/", index + 2, StringComparison.Ordinal);
                index = end < 0 ? script.Length : end + 2;
            }
            else
            {
                return true;
            }
        }

        return false;
    }

    private static string FirstLine(string script)
    {
        var end = script.IndexOf('\n', StringComparison.Ordinal);
        return (end < 0 ? script : script[..end]).Trim();
    }
}
