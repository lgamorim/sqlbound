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
    /// Whether the script holds anything but whitespace and comments: <c>--</c> and MySQL's <c>#</c>
    /// line comments, ended by a line feed or a carriage return, and <c>/* */</c> block comments,
    /// which nest as on SQL Server and PostgreSQL. The down file <c>migrate add</c> writes holds only a
    /// comment until it is filled in, and running it would revert nothing. A MySQL or MariaDB
    /// executable comment (<c>/*! … */</c>, <c>/*M! … */</c>) counts as SQL. No statement starts
    /// with <c>#</c> on any provider, so reading it as a comment cannot hide one.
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
            else if (script[index] == '#' || StartsWith(script, index, "--"))
            {
                var end = script.IndexOfAny(['\n', '\r'], index);
                index = end < 0 ? script.Length : end + 1;
            }
            else if (StartsWith(script, index, "/*") && !StartsWith(script, index, "/*!") && !StartsWith(script, index, "/*M!"))
            {
                index = EndOfBlockComment(script, index);
            }
            else
            {
                return true;
            }
        }

        return false;
    }

    // The index after the block comment that opens at start, counting nested ones; the script's end
    // when it is never closed.
    private static int EndOfBlockComment(string script, int start)
    {
        var depth = 0;
        var index = start;
        while (index < script.Length)
        {
            if (StartsWith(script, index, "/*"))
            {
                depth++;
                index += 2;
            }
            else if (StartsWith(script, index, "*/"))
            {
                index += 2;
                if (--depth == 0)
                {
                    return index;
                }
            }
            else
            {
                index++;
            }
        }

        return script.Length;
    }

    private static bool StartsWith(string script, int index, string value) =>
        string.CompareOrdinal(script, index, value, 0, value.Length) == 0;

    private static string FirstLine(string script)
    {
        var end = script.IndexOf('\n', StringComparison.Ordinal);
        return (end < 0 ? script : script[..end]).Trim();
    }
}
