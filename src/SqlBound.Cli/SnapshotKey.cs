using System.Security.Cryptography;
using System.Text;

namespace SqlBound.Cli;

/// <summary>
/// The prepare-side twin of the analyzer's <c>SqlBound.Generators.SnapshotKey</c>: lowercase hex
/// SHA-256 of the UTF-8 command text with its line endings normalized to <c>\n</c>. The two implementations cannot share source (the same
/// type in two internals-visible assemblies is ambiguous to their shared tests), so parity is
/// enforced by test instead — if they ever diverge, prepare and verification silently split.
/// </summary>
internal static class SnapshotKey
{
    public static string Compute(string commandText) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(NormalizeLineEndings(commandText)))).ToLowerInvariant();

    /// <summary>
    /// Turns CRLF into LF, so a multi-line literal keys the same on a Windows checkout as on a
    /// Linux one (the rule migration checksums follow, per ADR 0006).
    /// </summary>
    public static string NormalizeLineEndings(string commandText) => commandText.Replace("\r\n", "\n");
}
