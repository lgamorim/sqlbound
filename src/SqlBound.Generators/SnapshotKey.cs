using System.Security.Cryptography;
using System.Text;

namespace SqlBound.Generators;

/// <summary>
/// Derives the key that pairs a query with its <c>.sqlbound/</c> snapshot file: the lowercase hex
/// SHA-256 of the UTF-8 command text. Only line endings are normalized (CRLF to LF), so a
/// multi-line literal keys the same on a Windows checkout as on a Linux one; any other edit to the
/// SQL requires re-running <c>prepare</c>, which is exactly the staleness signal the analyzer
/// relies on.
/// </summary>
internal static class SnapshotKey
{
    public static string Compute(string commandText)
    {
        using var sha256 = SHA256.Create();
        var hash = sha256.ComputeHash(Encoding.UTF8.GetBytes(NormalizeLineEndings(commandText)));
        var builder = new StringBuilder(hash.Length * 2);
        foreach (var value in hash)
        {
            builder.Append(value.ToString("x2"));
        }

        return builder.ToString();
    }

    /// <summary>Turns CRLF into LF, the rule migration checksums follow too (ADR 0006).</summary>
    public static string NormalizeLineEndings(string commandText) => commandText.Replace("\r\n", "\n");
}
