using System.Globalization;
using System.Text;

namespace Fumilume.Tests;

internal static class PdfLinkFixture
{
    internal sealed record FixtureText(string Text, double X, double Y, double Size = 16);

    internal sealed record FixtureLink(string? Rect, string? Dest = null, string? Action = null, int? Flags = null, string Subtype = "Link");

    internal sealed record FixturePage(
        IReadOnlyList<FixtureText>? Texts = null,
        IReadOnlyList<FixtureLink>? Links = null,
        string? CropBox = null,
        int Rotate = 0,
        string MediaBox = "[0 0 320 280]");

    internal static byte[] Build(
        IReadOnlyList<FixturePage> pages,
        IReadOnlyDictionary<string, string>? namesTreeDests = null,
        IReadOnlyDictionary<string, string>? catalogDests = null)
    {
        const int fontId = 3;
        const int firstPageId = 4;
        var pageId = (int index) => firstPageId + index * 2;
        var annotationId = firstPageId + pages.Count * 2;
        var objects = new SortedDictionary<int, string>();

        string Resolve(string fragment) => System.Text.RegularExpressions.Regex.Replace(
            fragment,
            @"\{page:(\d+)\}",
            match => $"{pageId(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) - 1)} 0 R");

        var catalog = new StringBuilder("<< /Type /Catalog /Pages 2 0 R");
        if (namesTreeDests is { Count: > 0 })
        {
            var entries = string.Join(' ', namesTreeDests.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"({p.Key}) {Resolve(p.Value)}"));
            catalog.Append($" /Names << /Dests << /Names [{entries}] >> >>");
        }
        if (catalogDests is { Count: > 0 })
        {
            var entries = string.Join(' ', catalogDests.Select(p => $"/{p.Key} {Resolve(p.Value)}"));
            catalog.Append($" /Dests << {entries} >>");
        }
        objects[1] = catalog.Append(" >>").ToString();
        objects[2] = $"<< /Type /Pages /Kids [{string.Join(' ', pages.Select((_, i) => $"{pageId(i)} 0 R"))}] /Count {pages.Count} >>";
        objects[fontId] = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>";

        for (var index = 0; index < pages.Count; index++)
        {
            var page = pages[index];
            var annotationRefs = new List<string>();
            foreach (var link in page.Links ?? [])
            {
                var body = new StringBuilder($"<< /Type /Annot /Subtype /{link.Subtype}");
                if (link.Rect is not null) body.Append(" /Rect ").Append(link.Rect);
                if (link.Flags is { } flags) body.Append(" /F ").Append(flags.ToString(CultureInfo.InvariantCulture));
                if (link.Dest is not null) body.Append(" /Dest ").Append(Resolve(link.Dest));
                if (link.Action is not null) body.Append(" /A ").Append(Resolve(link.Action));
                objects[annotationId] = body.Append(" /Border [0 0 0] >>").ToString();
                annotationRefs.Add($"{annotationId} 0 R");
                annotationId++;
            }

            var crop = page.CropBox is null ? string.Empty : $" /CropBox {page.CropBox}";
            var annots = annotationRefs.Count == 0 ? string.Empty : $" /Annots [{string.Join(' ', annotationRefs)}]";
            objects[pageId(index)] = $"<< /Type /Page /Parent 2 0 R /MediaBox {page.MediaBox}{crop} /Rotate {page.Rotate} /Resources << /Font << /F1 {fontId} 0 R >> >> /Contents {pageId(index) + 1} 0 R{annots} >>";
            var content = string.Concat((page.Texts ?? []).Select(t => string.Create(
                CultureInfo.InvariantCulture, $"BT /F1 {t.Size} Tf 1 0 0 1 {t.X} {t.Y} Tm ({t.Text}) Tj ET\n")));
            objects[pageId(index) + 1] = $"<< /Length {Encoding.ASCII.GetByteCount(content)} >>\nstream\n{content}\nendstream";
        }

        var builder = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        foreach (var (id, body) in objects)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(builder.ToString()));
            builder.Append(id).Append(" 0 obj\n").Append(body).Append("\nendobj\n");
        }
        var xref = Encoding.ASCII.GetByteCount(builder.ToString());
        builder.Append("xref\n0 ").Append(objects.Count + 1).Append("\n0000000000 65535 f \n");
        foreach (var offset in offsets) builder.Append(offset.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        builder.Append("trailer\n<< /Size ").Append(objects.Count + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        return Encoding.ASCII.GetBytes(builder.ToString());
    }

    internal static string Write(string directory, string name, byte[] bytes)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }
}
