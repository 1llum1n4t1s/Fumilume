using Avalonia.Media.Imaging;
using Fumilume.Models;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Fumilume.Services;

public interface IPdfRenderer : IDisposable
{
    int PageCount { get; }

    Avalonia.Size GetPageSize(int pageIndex);

    Task<Bitmap> RenderAsync(int pageIndex, double zoom, CancellationToken cancellationToken = default);
}

public sealed class WindowsPdfRenderer : IPdfRenderer
{
    private readonly PdfDocument _document;
    private readonly Avalonia.Size[] _pageSizes;

    private WindowsPdfRenderer(PdfDocument document, Avalonia.Size[] pageSizes)
    {
        _document = document;
        _pageSizes = pageSizes;
    }

    public int PageCount => _pageSizes.Length;

    public Avalonia.Size GetPageSize(int pageIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(pageIndex, PageCount);
        return _pageSizes[pageIndex];
    }

    public static async Task<WindowsPdfRenderer> OpenAsync(string path)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        var document = await PdfDocument.LoadFromFileAsync(file);
        var pageSizes = await Task.Run(() =>
        {
            var sizes = new Avalonia.Size[checked((int)document.PageCount)];
            for (var index = 0; index < sizes.Length; index++)
            {
                using var page = document.GetPage((uint)index);
                sizes[index] = new Avalonia.Size(page.Size.Width, page.Size.Height);
            }

            return sizes;
        });
        return new WindowsPdfRenderer(document, pageSizes);
    }

    public async Task<Bitmap> RenderAsync(
        int pageIndex,
        double zoom,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (pageIndex < 0 || pageIndex >= PageCount)
        {
            throw new ArgumentOutOfRangeException(nameof(pageIndex));
        }

        using var page = _document.GetPage(checked((uint)pageIndex));
        using var randomAccessStream = new InMemoryRandomAccessStream();
        var pixels = PdfPageLayout.RenderPixels(_pageSizes[pageIndex], Math.Max(zoom, 0.001));
        var options = new PdfPageRenderOptions
        {
            DestinationWidth = (uint)pixels.Width,
            DestinationHeight = (uint)pixels.Height,
            BitmapEncoderId = EncoderIdFor(pixels.Width, pixels.Height),
        };

        await page.RenderToStreamAsync(randomAccessStream, options);
        cancellationToken.ThrowIfCancellationRequested();
        randomAccessStream.Seek(0);
        using var stream = randomAccessStream.AsStreamForRead();
        var bitmap = await Task.Run(() => new Bitmap(stream), CancellationToken.None);
        if (cancellationToken.IsCancellationRequested)
        {
            bitmap.Dispose();
            cancellationToken.ThrowIfCancellationRequested();
        }

        return bitmap;
    }

    internal static Guid EncoderIdFor(double pixelWidth, double pixelHeight)
        => pixelWidth * pixelHeight > 16_000_000 ? BitmapEncoder.PngEncoderId : BitmapEncoder.BmpEncoderId;

    public void Dispose()
    {
    }
}
