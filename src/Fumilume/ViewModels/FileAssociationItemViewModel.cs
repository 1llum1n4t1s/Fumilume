using CommunityToolkit.Mvvm.ComponentModel;

namespace Fumilume.ViewModels;

public sealed partial class FileAssociationItemViewModel : ObservableObject
{
    public FileAssociationItemViewModel(string extension, string description)
    {
        Extension = extension;
        Description = description;
    }

    public string Extension { get; }

    public string Description { get; }

    [ObservableProperty]
    private bool _isAssociated;
}
