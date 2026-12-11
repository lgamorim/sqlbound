using System.Text;

namespace SqlBound.Cli;

/// <summary>
/// Decodes a source file the way the C# compiler does, so discovery reads the same command text
/// the analyzer sees: a byte order mark wins, then the project's <c>CodePage</c>, then strict
/// UTF-8, falling back when the bytes are not valid UTF-8 to what Roslyn's
/// <c>EncodedStringText</c> falls back to: the system's ANSI code page, else 1252, else Latin-1.
/// </summary>
internal static class SourceDecoder
{
    private static readonly (byte[] Preamble, Encoding Encoding)[] ByteOrderMarks =
    [
        // UTF-32 LE first: its mark starts with UTF-16 LE's.
        ([0xFF, 0xFE, 0x00, 0x00], new UTF32Encoding(bigEndian: false, byteOrderMark: true)),
        ([0xEF, 0xBB, 0xBF], new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)),
        ([0xFF, 0xFE], new UnicodeEncoding(bigEndian: false, byteOrderMark: true)),
        ([0xFE, 0xFF], new UnicodeEncoding(bigEndian: true, byteOrderMark: true)),
    ];

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly Encoding Fallback = CreateFallback();

    public static string Decode(byte[] bytes, string? codePage)
    {
        foreach (var (preamble, encoding) in ByteOrderMarks)
        {
            if (bytes.AsSpan().StartsWith(preamble))
            {
                return encoding.GetString(bytes, preamble.Length, bytes.Length - preamble.Length);
            }
        }

        if (int.TryParse(codePage, out var page))
        {
            return (TryGetEncoding(page) ?? Fallback).GetString(bytes);
        }

        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Fallback.GetString(bytes);
        }
    }

    private static Encoding CreateFallback()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return TryGetEncoding(0) ?? TryGetEncoding(1252) ?? Encoding.Latin1;
    }

    private static Encoding? TryGetEncoding(int codePage)
    {
        try
        {
            return Encoding.GetEncoding(codePage);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
