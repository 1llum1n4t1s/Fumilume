using Avalonia;

namespace Fumilume.Models;

/// <summary>表示回転済みページの左上原点で表した、選択可能な文字。</summary>
public sealed record PdfTextCharacter(string Text, Rect Bounds, string SeparatorBefore = "");

/// <summary>ページ内のリンク。Boundsは<see cref="PdfTextPage.Size"/>に対する左上原点、移動先ページは0始まり。</summary>
public sealed record PdfLink(Rect Bounds, int TargetPageIndex, double? TargetTop);

/// <summary>移動先ページのCropBox（ユーザー空間）と/Rotate。/XYZのtopを表示上の縦位置へ換算する。</summary>
public sealed record PdfDestinationFrame(double Left, double Bottom, double Width, double Height, int Rotation)
{
    /// <summary>topの位置をページ上端0・下端1の割合で返す。換算できない場合（90/270度回転、不正値）はnull。</summary>
    public double? FractionForTop(double top)
    {
        if (!double.IsFinite(top) || !double.IsFinite(Bottom) || !double.IsFinite(Height) || Height <= 0)
        {
            return null;
        }

        var fraction = (((Rotation % 360) + 360) % 360) switch
        {
            0 => (Bottom + Height - top) / Height,
            180 => (top - Bottom) / Height,
            _ => double.NaN,
        };
        return double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : null;
    }
}

public sealed record PdfTextPage(Size Size, IReadOnlyList<PdfTextCharacter> Characters)
{
    public static PdfTextPage Empty { get; } = new(default, Array.Empty<PdfTextCharacter>());

    public IReadOnlyList<PdfLink> Links { get; init; } = Array.Empty<PdfLink>();

    /// <summary>コピー禁止のPDF。このときCharactersは必ず空。</summary>
    public bool IsCopyDenied { get; init; }

    public PdfDestinationFrame? Frame { get; init; }
}
