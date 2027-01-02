using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Fumilume.ViewModels;

public abstract partial class WorkspaceTabViewModel : ObservableObject
{
    private readonly Func<WorkspaceTabViewModel, Task> _closeAsync;

    protected WorkspaceTabViewModel(Func<WorkspaceTabViewModel, Task> closeAsync)
        => _closeAsync = closeAsync;

    public abstract string TabTitle { get; }

    public virtual string TabLabel => TabTitle;

    public virtual bool IsUnsaved => false;

    public string AutomationName
        => TabLabel + (IsUnsaved ? "、未保存" : string.Empty) + (IsPinned ? "、固定" : string.Empty);

    protected override void OnPropertyChanged(PropertyChangedEventArgs args)
    {
        base.OnPropertyChanged(args);
        if (args.PropertyName is nameof(TabLabel) or nameof(TabTitle) or nameof(IsUnsaved) or nameof(IsPinned))
        {
            base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(AutomationName)));
        }
    }

    public abstract string TabTooltip { get; }

    public virtual bool IsSettingsTab => false;

    public virtual bool IsDocumentTab => false;

    public virtual bool IsPdfTab => false;

    public virtual bool IsGrepTab => false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewFontStyle))]
    private bool _isPreview;

    public Avalonia.Media.FontStyle PreviewFontStyle => IsPreview
        ? Avalonia.Media.FontStyle.Italic : Avalonia.Media.FontStyle.Normal;

    public bool CanPin => !IsSettingsTab;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PinTooltip))]
    private bool _isPinned;

    public string PinTooltip => IsPinned ? "ピン留めを解除" : "タブをピン留め";

    public event EventHandler? PinStateChanged;

    partial void OnIsPinnedChanged(bool value) => PinStateChanged?.Invoke(this, EventArgs.Empty);

    [RelayCommand(CanExecute = nameof(CanPin))]
    private void TogglePin() => IsPinned = !IsPinned;

    [RelayCommand]
    private Task CloseTabAsync() => _closeAsync(this);
}
