namespace Fumilume.Models;

public enum DocumentEncoding
{
    Utf8,
    Utf8Bom,
    Utf16LittleEndian,
    Utf16BigEndian,
    Utf16LittleEndianNoBom,
    Utf16BigEndianNoBom,
    Utf32LittleEndian,
    Utf32BigEndian,
    Utf32LittleEndianNoBom,
    Utf32BigEndianNoBom,
    ShiftJis,
    EucJp,
    Iso2022Jp,
}

public static class DocumentNewLines
{
    public const string CrLf = "\r\n";
    public const string Lf = "\n";
    public const string Cr = "\r";

    public static bool IsSupported(string value) => value is CrLf or Lf or Cr;

    public static string[] SplitLines(string text) => [.. EnumerateLines(text)];

    public static IEnumerable<string> EnumerateLines(string text, CancellationToken cancellationToken = default)
    {
        foreach (var range in EnumerateLineRanges(text, cancellationToken))
        {
            yield return text[range];
        }
    }

    public static IEnumerable<Range> EnumerateLineRanges(string text, CancellationToken cancellationToken = default)
    {
        var start = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if ((index & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (text[index] is not ('\r' or '\n')) continue;
            cancellationToken.ThrowIfCancellationRequested();
            yield return start..index;
            if (text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n') index++;
            start = index + 1;
        }
        cancellationToken.ThrowIfCancellationRequested();
        yield return start..text.Length;
    }

    public static string TransformLines(string text, Func<string, string> transform)
    {
        var result = new System.Text.StringBuilder(text.Length);
        var start = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] is not ('\r' or '\n'))
            {
                continue;
            }

            result.Append(transform(text[start..index]));
            result.Append(text[index]);
            if (text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n')
            {
                result.Append(text[++index]);
            }

            start = index + 1;
        }

        result.Append(transform(text[start..]));
        return result.ToString();
    }
}

public sealed record TextDocumentContent(
    string Text,
    DocumentEncoding Encoding,
    string NewLine)
{
    public string? DiskHash { get; init; }

    public byte[]? OriginalBytes { get; init; }

    public Services.DiskStamp? DiskStamp { get; init; }

    public Services.DiskStamp? LinkStamp { get; init; }
}
