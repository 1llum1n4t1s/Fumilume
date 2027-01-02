using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Fumilume.Models;

namespace Fumilume.ViewModels;

public sealed partial class PdfPageViewModel : ObservableObject
{
    internal PdfPageViewModel(PdfDocumentViewModel owner, int index)
    {
        Owner = owner;
        Index = index;
    }

    public PdfDocumentViewModel Owner { get; }

    public int Index { get; }

    public int Number => Index + 1;

    [ObservableProperty]
    private double _left;

    [ObservableProperty]
    private double _top;

    [ObservableProperty]
    private double _width;

    [ObservableProperty]
    private double _height;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLoadingText))]
    private Bitmap? _image;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLoadingText))]
    private bool _isLoading;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private PdfTextPage? _textPage;

    public bool ShowLoadingText => IsLoading && Image is null;

    internal int RenderedGeneration { get; set; } = -1;

    internal void ReleaseImage()
    {
        var image = Image;
        Image = null;
        RenderedGeneration = -1;
        image?.Dispose();
    }
}
