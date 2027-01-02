using System.Text;
using Fumilume.Models;

namespace Fumilume.Services;

internal static class DocumentEncodingService
{
    private static readonly UTF8Encoding Utf8Strict = new(false, true);
    private static readonly UTF8Encoding Utf8BomStrict = new(true, true);
    private static readonly UnicodeEncoding Utf16LittleEndianStrict = new(false, true, true);
    private static readonly UnicodeEncoding Utf16BigEndianStrict = new(true, true, true);
    private static readonly UnicodeEncoding Utf16LittleEndianNoBomStrict = new(false, false, true);
    private static readonly UnicodeEncoding Utf16BigEndianNoBomStrict = new(true, false, true);
    private static readonly UTF32Encoding Utf32LittleEndianStrict = new(false, true, true);
    private static readonly UTF32Encoding Utf32BigEndianStrict = new(true, true, true);
    private static readonly UTF32Encoding Utf32LittleEndianNoBomStrict = new(false, false, true);
    private static readonly UTF32Encoding Utf32BigEndianNoBomStrict = new(true, false, true);
    private static readonly Encoding ShiftJisStrict = CreateCodePageEncoding(932);
    private static readonly Encoding EucJpStrict = CreateCodePageEncoding(51932);
    private static readonly Encoding Iso2022JpStrict = CreateCodePageEncoding(50221);

    public static TextDocumentContent Decode(byte[] bytes)
    {
        if (DetectUnicodeEncoding(bytes) is { } detected)
        {
            return TryDecodeExact(bytes, detected.Kind, detected.PreambleLength, detected.Decoder)
                ?? throw CreateUnsupportedEncodingException();
        }

        if (ContainsIso2022JpEscape(bytes) && TryDecodeIso2022Jp(bytes) is { } iso)
        {
            return iso;
        }

        var narrow = TryDecodeExact(bytes, DocumentEncoding.Utf8, 0, Utf8Strict)
            ?? TryDecodeExact(bytes, DocumentEncoding.EucJp, 0, EucJpStrict)
            ?? TryDecodeExact(bytes, DocumentEncoding.ShiftJis, 0, ShiftJisStrict);
        if (narrow is { Encoding: DocumentEncoding.ShiftJis }
            && narrow.Text.AsSpan().ContainsAnyInRange('\uFF61', '\uFF9F')
            && TryDecodeDuplicates(bytes, DocumentEncoding.EucJp) is { } duplicated
            && IsConvincing(duplicated, null))
        {
            return duplicated;
        }

        if (narrow is null || narrow.Text.Contains('\0'))
        {
            var wide = TryDecodeUtf16Lines(bytes, DocumentEncoding.Utf16LittleEndianNoBom)
                ?? TryDecodeUtf16Lines(bytes, DocumentEncoding.Utf16BigEndianNoBom);
            if (wide is not null)
            {
                return wide;
            }
        }

        return narrow
            ?? TryDecodeDuplicates(bytes, DocumentEncoding.EucJp)
            ?? TryDecodeDuplicates(bytes, DocumentEncoding.ShiftJis)
            ?? throw CreateUnsupportedEncodingException();
    }

    public static TextDocumentContent Decode(byte[] bytes, DocumentEncoding preferred)
    {
        TextDocumentContent? detected = null;
        InvalidDataException? failure = null;
        try
        {
            detected = Decode(bytes);
        }
        catch (InvalidDataException ex)
        {
            failure = ex;
        }

        return TryDecodePreferred(bytes, preferred, detected) ?? detected ?? throw failure!;
    }

    private static TextDocumentContent? TryDecodePreferred(
        byte[] bytes,
        DocumentEncoding preferred,
        TextDocumentContent? detected)
    {
        var encoder = GetEncoding(preferred);
        if (encoder.Preamble.Length > 0
            || preferred == detected?.Encoding
            || HasByteOrderMark(bytes)
            || detected is not null && HasRecognizableStructure(detected.Encoding)
            || preferred == DocumentEncoding.Iso2022Jp && HasUnsupportedDesignation(bytes))
        {
            return null;
        }

        var candidate = preferred == DocumentEncoding.Iso2022Jp
            ? TryDecodeIso2022Jp(bytes)
            : TryDecodeExact(bytes, preferred, 0, encoder)
                ?? (preferred is DocumentEncoding.ShiftJis or DocumentEncoding.EucJp
                    ? TryDecodeDuplicates(bytes, preferred)
                    : null);
        if (candidate is null || detected is null)
        {
            return candidate;
        }

        var wide = preferred != DocumentEncoding.Iso2022Jp && HasRecognizableStructure(preferred);
        if (wide && !LooksLikeText(candidate.Text))
        {
            return null;
        }

        return IsConvincing(detected, wide ? candidate.Text : null) ? null : candidate;
    }

    private static bool IsConvincing(TextDocumentContent detected, string? wideText)
    {
        if (detected.Encoding == DocumentEncoding.Utf8)
        {
            return !Ascii.IsValid(detected.Text)
                || wideText is not null && wideText.AsSpan().ContainsAnyExceptInRange('\u3000', '\u30FF');
        }

        var text = detected.Text.AsSpan();
        return text.ContainsAnyInRange('\u3041', '\u30FA')
            && !text.ContainsAnyInRange('\uFF61', '\uFF9F')
            && LooksLikeText(detected.Text);
    }

    private static bool LooksLikeText(string text)
    {
        foreach (var unit in text)
        {
            var expected = unit switch
            {
                '\t' or '\n' or '\r' or '\f' => true,
                < ' ' or >= '\u007F' and <= '\u009F' => false,
                <= '\u052F' => true,
                >= '\u2000' and <= '\u27FF' => true,
                >= '\u3000' and <= '\u30FF' => true,
                >= '\u3400' and <= '\u9FFF' => true,
                >= '\uD800' and <= '\uDFFF' => true,
                >= '\uF900' and <= '\uFAFF' => true,
                >= '\uFF00' and <= '\uFFEF' => true,
                _ => false,
            };
            if (!expected)
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasRecognizableStructure(DocumentEncoding encoding)
        => encoding is DocumentEncoding.Utf16LittleEndianNoBom or DocumentEncoding.Utf16BigEndianNoBom
            or DocumentEncoding.Utf32LittleEndianNoBom or DocumentEncoding.Utf32BigEndianNoBom
            or DocumentEncoding.Iso2022Jp;

    private static bool HasByteOrderMark(ReadOnlySpan<byte> bytes)
        => bytes.StartsWith(Utf8BomStrict.Preamble)
            || bytes.StartsWith(Utf16LittleEndianStrict.Preamble)
            || bytes.StartsWith(Utf16BigEndianStrict.Preamble)
            || bytes.StartsWith(Utf32BigEndianStrict.Preamble);

    private static TextDocumentContent? TryDecodeUtf16Lines(byte[] bytes, DocumentEncoding encoding)
    {
        if (bytes.Length % 2 != 0
            || TryDecodeExact(bytes, encoding, 0, GetEncoding(encoding)) is not { } content)
        {
            return null;
        }

        return content.Text.AsSpan().IndexOfAny('\r', '\n') >= 0 && LooksLikeText(content.Text) ? content : null;
    }

    private static TextDocumentContent? TryDecodeExact(
        byte[] bytes,
        DocumentEncoding encoding,
        int preambleLength,
        Encoding decoder)
    {
        string text;
        try
        {
            text = decoder.GetString(bytes, preambleLength, bytes.Length - preambleLength);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }

        return CreateContent(text, encoding);
    }

    private static TextDocumentContent? TryDecodeIso2022Jp(byte[] bytes)
    {
        try
        {
            var text = Iso2022JpStrict.GetString(bytes);
            var encoded = Iso2022JpStrict.GetBytes(text);
            if (encoded.AsSpan().SequenceEqual(bytes))
            {
                return CreateContent(text, DocumentEncoding.Iso2022Jp);
            }

            return string.Equals(Iso2022JpStrict.GetString(encoded), text, StringComparison.Ordinal)
                ? CreateContent(text, DocumentEncoding.Iso2022Jp) with { OriginalBytes = bytes }
                : null;
        }
        catch (Exception ex) when (ex is DecoderFallbackException or EncoderFallbackException)
        {
            return TryDecodeDuplicates(bytes, DocumentEncoding.Iso2022Jp);
        }
    }

    private static TextDocumentContent? TryDecodeDuplicates(byte[] bytes, DocumentEncoding encoding)
    {
        var strict = GetEncoding(encoding);
        var text = CodePagesEncodingProvider.Instance.GetEncoding(strict.CodePage)!.GetString(bytes);
        if (text.Contains('\0') || text.AsSpan().Count('\u30FB') != CountMiddleDots(bytes, encoding))
        {
            return null;
        }

        try
        {
            return string.Equals(strict.GetString(strict.GetBytes(text)), text, StringComparison.Ordinal)
                ? CreateContent(text, encoding) with { OriginalBytes = bytes }
                : null;
        }
        catch (Exception ex) when (ex is DecoderFallbackException or EncoderFallbackException)
        {
            return null;
        }
    }

    private static int CountMiddleDots(ReadOnlySpan<byte> bytes, DocumentEncoding encoding)
    {
        var count = 0;
        var doubleByte = encoding != DocumentEncoding.Iso2022Jp;
        for (var index = 0; index < bytes.Length; index++)
        {
            var first = bytes[index];
            var second = index + 1 < bytes.Length ? bytes[index + 1] : (byte)0;
            if (encoding == DocumentEncoding.Iso2022Jp)
            {
                if (first == 0x1B && index + 2 < bytes.Length)
                {
                    doubleByte = second == (byte)'$';
                    index += 2;
                }
                else if (doubleByte && first > 0x20)
                {
                    count += first == 0x21 && second == 0x26 ? 1 : 0;
                    index++;
                }
            }
            else if (encoding == DocumentEncoding.ShiftJis)
            {
                if (first is >= 0x81 and <= 0x9F or >= 0xE0 and <= 0xFC)
                {
                    count += first == 0x81 && second == 0x45 ? 1 : 0;
                    index++;
                }
            }
            else if (first >= 0x8E && first != 0xFF && first != 0xA0)
            {
                count += first == 0xA1 && second == 0xA6 ? 1 : 0;
                index += first == 0x8F ? 2 : 1;
            }
        }

        return count;
    }

    public static Encoding GetEncoding(DocumentEncoding encoding)
        => encoding switch
        {
            DocumentEncoding.Utf8 => Utf8Strict,
            DocumentEncoding.Utf8Bom => Utf8BomStrict,
            DocumentEncoding.Utf16LittleEndian => Utf16LittleEndianStrict,
            DocumentEncoding.Utf16BigEndian => Utf16BigEndianStrict,
            DocumentEncoding.Utf16LittleEndianNoBom => Utf16LittleEndianNoBomStrict,
            DocumentEncoding.Utf16BigEndianNoBom => Utf16BigEndianNoBomStrict,
            DocumentEncoding.Utf32LittleEndian => Utf32LittleEndianStrict,
            DocumentEncoding.Utf32BigEndian => Utf32BigEndianStrict,
            DocumentEncoding.Utf32LittleEndianNoBom => Utf32LittleEndianNoBomStrict,
            DocumentEncoding.Utf32BigEndianNoBom => Utf32BigEndianNoBomStrict,
            DocumentEncoding.ShiftJis => ShiftJisStrict,
            DocumentEncoding.EucJp => EucJpStrict,
            DocumentEncoding.Iso2022Jp => Iso2022JpStrict,
            _ => throw new ArgumentOutOfRangeException(nameof(encoding)),
        };

    public static bool HasRecognizableUnicodeLayout(ReadOnlySpan<byte> bytes)
        => DetectUnicodeEncoding(bytes) is not null;

    public static bool HasIncompleteUtf8Tail(ReadOnlySpan<byte> bytes)
    {
        var firstCandidate = Math.Max(0, bytes.Length - 4);
        for (var start = firstCandidate; start < bytes.Length; start++)
        {
            var expectedContinuationBytes = bytes[start] switch
            {
                >= 0xC2 and <= 0xDF => 1,
                >= 0xE0 and <= 0xEF => 2,
                >= 0xF0 and <= 0xF4 => 3,
                _ => 0,
            };
            var availableContinuationBytes = bytes.Length - start - 1;
            if (expectedContinuationBytes == 0
                || availableContinuationBytes >= expectedContinuationBytes)
            {
                continue;
            }

            var allContinuationBytes = true;
            for (var index = start + 1; index < bytes.Length; index++)
            {
                if ((bytes[index] & 0xC0) == 0x80)
                {
                    continue;
                }

                allContinuationBytes = false;
                break;
            }

            if (allContinuationBytes)
            {
                return true;
            }
        }

        return false;
    }

    private static TextDocumentContent CreateContent(string text, DocumentEncoding encoding)
        => new(text, encoding, DetectNewLine(text));

    private static (DocumentEncoding Kind, int PreambleLength, Encoding Decoder)? DetectUnicodeEncoding(
        ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 4
            && bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0x00 && bytes[3] == 0x00)
        {
            return (DocumentEncoding.Utf32LittleEndian, 4, Utf32LittleEndianStrict);
        }

        if (bytes.Length >= 4
            && bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0xFE && bytes[3] == 0xFF)
        {
            return (DocumentEncoding.Utf32BigEndian, 4, Utf32BigEndianStrict);
        }

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return (DocumentEncoding.Utf8Bom, 3, Utf8Strict);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return (DocumentEncoding.Utf16LittleEndian, 2, Utf16LittleEndianNoBomStrict);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return (DocumentEncoding.Utf16BigEndian, 2, Utf16BigEndianNoBomStrict);
        }

        if (LooksLikeBomlessUtf32(bytes, bigEndian: false))
        {
            return (DocumentEncoding.Utf32LittleEndianNoBom, 0, Utf32LittleEndianNoBomStrict);
        }

        if (LooksLikeBomlessUtf32(bytes, bigEndian: true))
        {
            return (DocumentEncoding.Utf32BigEndianNoBom, 0, Utf32BigEndianNoBomStrict);
        }

        if (LooksLikeBomlessUtf16(bytes, bigEndian: false))
        {
            return (DocumentEncoding.Utf16LittleEndianNoBom, 0, Utf16LittleEndianNoBomStrict);
        }

        if (LooksLikeBomlessUtf16(bytes, bigEndian: true))
        {
            return (DocumentEncoding.Utf16BigEndianNoBom, 0, Utf16BigEndianNoBomStrict);
        }

        return null;
    }

    private static Encoding CreateCodePageEncoding(int codePage)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    private static InvalidDataException CreateUnsupportedEncodingException(Exception? innerException = null)
        => new("対応している文字コードとして判定できませんでした。", innerException);

    private static bool HasUnsupportedDesignation(ReadOnlySpan<byte> bytes)
    {
        while (bytes.IndexOf((byte)0x1B) is >= 0 and var index)
        {
            bytes = bytes[(index + 1)..];
            if (bytes is [] or [(byte)'$'] or [(byte)'('] or [(byte)'&'])
            {
                return true;
            }

            if (bytes is [(byte)'&', ..]
                || bytes is [(byte)'$', not ((byte)'@' or (byte)'B'), ..]
                || bytes is [(byte)'(', not ((byte)'B' or (byte)'J' or (byte)'I'), ..])
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsIso2022JpEscape(ReadOnlySpan<byte> bytes)
        => !HasUnsupportedDesignation(bytes)
            && (bytes.IndexOf("\u001b$@"u8) >= 0
                || bytes.IndexOf("\u001b$B"u8) >= 0
                || bytes.IndexOf("\u001b(I"u8) >= 0);

    private static bool LooksLikeBomlessUtf16(ReadOnlySpan<byte> bytes, bool bigEndian)
    {
        if (bytes.Length == 2)
        {
            return bytes[bigEndian ? 0 : 1] == 0 && bytes[bigEndian ? 1 : 0] != 0;
        }

        var units = Math.Min(bytes.Length / 2, 2048);
        if (units < 2 || bytes.Length % 2 != 0)
        {
            return false;
        }

        var expectedZeros = 0;
        var unexpectedZeros = 0;
        for (var unit = 0; unit < units; unit++)
        {
            var offset = unit * 2;
            expectedZeros += bytes[offset + (bigEndian ? 0 : 1)] == 0 ? 1 : 0;
            unexpectedZeros += bytes[offset + (bigEndian ? 1 : 0)] == 0 ? 1 : 0;
        }

        return expectedZeros * 5 >= units * 3 && unexpectedZeros * 5 <= units;
    }

    private static bool LooksLikeBomlessUtf32(ReadOnlySpan<byte> bytes, bool bigEndian)
    {
        if (bytes.Length == 4)
        {
            return bigEndian
                ? bytes[0] == 0 && bytes[1] == 0 && bytes[2] is < 0xD8 or > 0xDF && bytes[3] != 0
                : bytes[0] != 0 && bytes[1] is < 0xD8 or > 0xDF && bytes[2] == 0 && bytes[3] == 0;
        }

        var units = Math.Min(bytes.Length / 4, 1024);
        if (units < 2 || bytes.Length % 4 != 0)
        {
            return false;
        }

        var expectedZeros = 0;
        var unexpectedZeros = 0;
        for (var unit = 0; unit < units; unit++)
        {
            var offset = unit * 4;
            if (bigEndian)
            {
                expectedZeros += bytes[offset] == 0 ? 1 : 0;
                expectedZeros += bytes[offset + 1] == 0 ? 1 : 0;
                unexpectedZeros += bytes[offset + 3] == 0 ? 1 : 0;
            }
            else
            {
                expectedZeros += bytes[offset + 2] == 0 ? 1 : 0;
                expectedZeros += bytes[offset + 3] == 0 ? 1 : 0;
                unexpectedZeros += bytes[offset] == 0 ? 1 : 0;
            }
        }

        return expectedZeros * 4 >= units * 7 && unexpectedZeros * 5 <= units;
    }

    private static string DetectNewLine(string text)
    {
        var first = text.AsSpan().IndexOfAny('\r', '\n');
        if (first < 0)
        {
            return Environment.NewLine;
        }

        if (text[first] == '\n')
        {
            return "\n";
        }

        return first + 1 < text.Length && text[first + 1] == '\n' ? "\r\n" : "\r";
    }
}
