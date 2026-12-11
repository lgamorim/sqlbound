using System.Text;

namespace SqlBound.Cli.UnitTests;

public sealed class SourceDecoderTests
{
    [Fact]
    public void Should_ReadUtf8_When_TheFileHasNoBom()
    {
        Assert.Equal("'Café'", SourceDecoder.Decode([.. "'Caf"u8, 0xC3, 0xA9, (byte)'\''], codePage: null));
    }

    [Fact]
    public void Should_DropTheBom_When_TheFileIsUtf8WithABom()
    {
        Assert.Equal("'Café'", SourceDecoder.Decode([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("'Café'")], codePage: null));
    }

    [Fact]
    public void Should_ReadUtf16_When_TheFileHasAUtf16Bom()
    {
        Assert.Equal("'Café'", SourceDecoder.Decode([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("'Café'")], codePage: null));
    }

    [Fact]
    public void Should_ReadUtf16BigEndian_When_TheFileHasThatBom()
    {
        Assert.Equal("'Café'", SourceDecoder.Decode([.. Encoding.BigEndianUnicode.GetPreamble(), .. Encoding.BigEndianUnicode.GetBytes("'Café'")], codePage: null));
    }

    [Fact]
    public void Should_LetTheBomWin_When_TheProjectAlsoSetsACodePage()
    {
        Assert.Equal("'Café'", SourceDecoder.Decode([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("'Café'")], codePage: "1252"));
    }

    [Fact]
    public void Should_ReadAUtf32MarkAsUtf16_When_DecodingLikeTheCompiler()
    {
        // Roslyn recognizes only UTF-8 and UTF-16 marks, so a UTF-32 LE file reads as UTF-16 LE
        // after its first two bytes (and cannot compile); prepare must read the same text.
        byte[] bytes = [.. new UTF32Encoding(bigEndian: false, byteOrderMark: true).GetPreamble(), .. new UTF32Encoding(bigEndian: false, byteOrderMark: false).GetBytes("ab")];

        Assert.Equal(Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2), SourceDecoder.Decode(bytes, codePage: null));
    }

    [Fact]
    public void Should_FallBackToTheSystemAnsiCodePage_When_TheBytesAreNotValidUtf8()
    {
        // Roslyn's EncodedStringText falls back to code page 0, the system's ANSI code page (1252
        // on a Western Windows machine), so prepare must read what the compiler on the same
        // machine reads.
        byte[] bytes = [.. "'Caf"u8, 0xE9, (byte)'\''];
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        Assert.Equal(Encoding.GetEncoding(0).GetString(bytes), SourceDecoder.Decode(bytes, codePage: null));
    }

    [Fact]
    public void Should_UseTheProjectsCodePage_When_OneIsSet()
    {
        // With <CodePage>1252</CodePage> the compiler reads even valid UTF-8 bytes as code page 1252.
        Assert.Equal("'CafÃ©'", SourceDecoder.Decode([.. "'Caf"u8, 0xC3, 0xA9, (byte)'\''], codePage: "1252"));
    }
}
