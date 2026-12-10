namespace SqlBound.MySql;

/// <summary>
/// Splits a MySQL command text into its statements and decides which of them
/// <c>MySqlQueryDescriber</c> may execute. MySqlConnector exposes column metadata only by
/// executing a statement, and MySQL's data-changing and DDL statements never return rows, so only a
/// statement led by <c>SELECT</c>, <c>WITH … SELECT</c>, <c>TABLE</c>, <c>VALUES</c>, <c>CALL</c>,
/// <c>SHOW</c>, <c>DESCRIBE</c>/<c>DESC</c> or <c>EXPLAIN</c> is describable. A <c>SELECT … INTO</c>
/// sends no rows to the client (and may write a file), so it is not. A trailing locking clause
/// (<c>FOR UPDATE</c>, <c>FOR SHARE</c>, <c>LOCK IN SHARE MODE</c>) is removed, since it does not
/// change the columns and a read-only transaction rejects it. The scan skips quoted literals and
/// identifiers and <c>--</c>/<c>#</c>/<c>/* */</c> comments. A <c>/*! … */</c> version comment is
/// executable SQL, so a statement that starts with one is never describable.
/// </summary>
internal static class MySqlStatementClassifier
{
    private static readonly HashSet<string> CommandKeywords =
        new(["SHOW", "DESCRIBE", "DESC", "EXPLAIN", "CALL"], StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> QueryKeywords =
        new(["SELECT", "TABLE", "VALUES"], StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> WithMainKeywords =
        new(["SELECT", "TABLE", "VALUES", "UPDATE", "DELETE", "INSERT", "REPLACE"], StringComparer.OrdinalIgnoreCase);

    /// <summary>Splits on top-level <c>;</c>, dropping pieces that hold only whitespace and comments.</summary>
    public static IReadOnlyList<string> Split(string commandText)
    {
        var statements = new List<string>();
        var start = 0;
        var position = 0;
        while (position < commandText.Length)
        {
            var skipped = SkipNonCode(commandText, position);
            if (skipped != position)
            {
                position = skipped;
                continue;
            }

            if (commandText[position] == ';')
            {
                AddStatement(statements, commandText.Substring(start, position - start));
                start = position + 1;
            }

            position++;
        }

        AddStatement(statements, commandText.Substring(start));
        return statements;
    }

    /// <summary>
    /// Returns what to execute to describe <paramref name="statement"/>'s columns, or
    /// <see langword="null"/> when it returns no rows and must never be executed.
    /// </summary>
    public static DescribableStatement? Classify(string statement)
    {
        var words = ReadWords(statement, out var startsWithVersionComment);
        if (startsWithVersionComment || words.Count == 0)
        {
            return null;
        }

        var lead = words[0].Text;
        var isCall = lead.Equals("CALL", StringComparison.OrdinalIgnoreCase);
        if (lead.Equals("WITH", StringComparison.OrdinalIgnoreCase))
        {
            var main = words.Skip(1).FirstOrDefault(word => word.Depth == 0 && WithMainKeywords.Contains(word.Text));
            if (main.Text is null || !QueryKeywords.Contains(main.Text))
            {
                return null;
            }
        }
        else if (!QueryKeywords.Contains(lead) && !CommandKeywords.Contains(lead))
        {
            return null;
        }

        if (!isCall && words.Exists(word => word.Text.Equals("INTO", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        for (var index = 0; index + 1 < words.Count; index++)
        {
            var word = words[index].Text;
            var next = words[index + 1].Text;
            var opensLockingClause =
                (word.Equals("FOR", StringComparison.OrdinalIgnoreCase)
                    && (next.Equals("UPDATE", StringComparison.OrdinalIgnoreCase) || next.Equals("SHARE", StringComparison.OrdinalIgnoreCase)))
                || (word.Equals("LOCK", StringComparison.OrdinalIgnoreCase) && next.Equals("IN", StringComparison.OrdinalIgnoreCase));
            if (words[index].Depth == 0 && opensLockingClause)
            {
                return new DescribableStatement(statement.Substring(0, words[index].Start).TrimEnd(), isCall);
            }
        }

        return new DescribableStatement(statement, isCall);
    }

    private static void AddStatement(List<string> statements, string statement)
    {
        if (HoldsCode(statement))
        {
            statements.Add(statement.Trim());
        }
    }

    /// <summary>
    /// Whether <paramref name="text"/> holds anything but whitespace, comments and quoted literals.
    /// A <c>/*! … */</c> version comment counts, since MySQL runs it as SQL. A piece that is only a
    /// literal does not: MySqlConnector neither prepares nor executes one, so it never reaches the
    /// server, and text made only of such pieces holds no statement.
    /// </summary>
    private static bool HoldsCode(string text)
    {
        var position = 0;
        while (position < text.Length)
        {
            var current = text[position];
            if (IsVersionComment(text, position))
            {
                return true;
            }

            var skipped = SkipNonCode(text, position);
            if (skipped != position)
            {
                position = skipped;
            }
            else if (char.IsWhiteSpace(current))
            {
                position++;
            }
            else
            {
                return true;
            }
        }

        return false;
    }

    private static List<Word> ReadWords(string text, out bool startsWithVersionComment)
    {
        var words = new List<Word>();
        startsWithVersionComment = false;
        var depth = 0;
        var position = 0;
        while (position < text.Length)
        {
            if (words.Count == 0 && IsVersionComment(text, position))
            {
                startsWithVersionComment = true;
            }

            var skipped = SkipNonCode(text, position);
            if (skipped != position)
            {
                position = skipped;
                continue;
            }

            var current = text[position];
            if (current == '(')
            {
                depth++;
                position++;
            }
            else if (current == ')')
            {
                depth--;
                position++;
            }
            else if (char.IsLetter(current) || current == '_')
            {
                var end = position;
                while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_' || text[end] == '$'))
                {
                    end++;
                }

                words.Add(new Word(text.Substring(position, end - position), depth, position));
                position = end;
            }
            else if (char.IsDigit(current) || current == '@')
            {
                // Skip numbers and @name / @@name tokens whole, so their tails never read as words.
                position++;
                while (position < text.Length && (char.IsLetterOrDigit(text[position]) || text[position] is '_' or '.' or '@'))
                {
                    position++;
                }
            }
            else
            {
                position++;
            }
        }

        return words;
    }

    /// <summary>
    /// Returns the position after a quoted literal or identifier, or a comment, that starts at
    /// <paramref name="position"/>; returns <paramref name="position"/> itself when none does.
    /// </summary>
    private static int SkipNonCode(string text, int position)
    {
        var current = text[position];
        if (current is '\'' or '"' or '`')
        {
            return SkipQuoted(text, position, current);
        }

        // MySQL only treats -- as a comment when whitespace or the end of the text follows it.
        var isDashComment = current == '-' && Peek(text, position + 1) == '-'
            && (position + 2 >= text.Length || char.IsWhiteSpace(text[position + 2]));
        if (current == '#' || isDashComment)
        {
            var newline = text.IndexOf('\n', position);
            return newline < 0 ? text.Length : newline + 1;
        }

        if (current == '/' && Peek(text, position + 1) == '*')
        {
            var close = text.IndexOf("*/", position + 2, StringComparison.Ordinal);
            return close < 0 ? text.Length : close + 2;
        }

        return position;
    }

    private static int SkipQuoted(string text, int position, char quote)
    {
        position++;
        while (position < text.Length)
        {
            var current = text[position];
            if (current == '\\' && quote != '`')
            {
                position += 2;
                continue;
            }

            if (current == quote)
            {
                if (Peek(text, position + 1) == quote)
                {
                    position += 2;
                    continue;
                }

                return position + 1;
            }

            position++;
        }

        return position;
    }

    private static bool IsVersionComment(string text, int position) =>
        text[position] == '/' && Peek(text, position + 1) == '*' && Peek(text, position + 2) == '!';

    private static char Peek(string text, int position) => position < text.Length ? text[position] : '\0';

    private readonly record struct Word(string Text, int Depth, int Start);
}

/// <summary>A statement <c>MySqlQueryDescriber</c> may execute to read its columns.</summary>
/// <param name="Text">The text to execute: the statement, less any trailing locking clause.</param>
/// <param name="IsProcedureCall">Whether the statement is a <c>CALL</c>.</param>
internal readonly record struct DescribableStatement(string Text, bool IsProcedureCall);
