using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.VisualTree;

namespace Fumilume.Views;

/// <summary>アプリ共通のダイアログ枠。メインウィンドウと同じ地・キャプション・角丸を使う。</summary>
public sealed partial class AppDialogWindow : Window
{
    private readonly ContentControl _contentHost;
    private readonly StackPanel _actionHost;
    private readonly bool _useAcrylic;

    /// <summary>XAML ローダー用（プレビューア）。</summary>
    public AppDialogWindow()
        : this(useAcrylic: true)
    {
    }

    public AppDialogWindow(bool useAcrylic)
    {
        InitializeComponent();
        _useAcrylic = useAcrylic;
        _contentHost = this.FindControl<ContentControl>("DialogContentHost")
            ?? throw new InvalidOperationException("ダイアログの内容領域を初期化できませんでした。");
        _actionHost = this.FindControl<StackPanel>("DialogActionHost")
            ?? throw new InvalidOperationException("ダイアログの操作領域を初期化できませんでした。");

        ConfigurePlatformWindowChrome();
        RoundedClip.Attach(this.FindControl<Border>("DialogSurface"));
        WindowBackdrop.SetTransparencyHint(this, useAcrylic);
        UpdateBackdropLayers();
        // 設定アプリで透過効果を切り替えて戻ってきた場合に追従する。
        Activated += (_, _) => UpdateBackdropLayers();
    }

    public AppDialogWindow(string title, Control content, params Button[] actions)
        : this(title, useAcrylic: true, content, actions)
    {
    }

    public AppDialogWindow(string title, bool useAcrylic, Control content, params Button[] actions)
        : this(useAcrylic)
    {
        Title = title;
        var titleBlock = this.FindControl<TextBlock>("DialogTitle")
            ?? throw new InvalidOperationException("ダイアログのタイトル領域を初期化できませんでした。");
        titleBlock.Text = title;
        _contentHost.Content = content;

        foreach (var action in actions)
        {
            action.Classes.Add("dialog");
            _actionHost.Children.Add(action);
        }
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    private void ConfigurePlatformWindowChrome()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        ExtendClientAreaToDecorationsHint = false;
        ExtendClientAreaTitleBarHeightHint = 0;
        WindowDecorations = WindowDecorations.Full;

        // macOS ではネイティブのタイトルバーへ任せ、Windows 用の自前キャプションを畳む。
        if (this.FindControl<Grid>("TitleBar") is { Parent: Grid layout } titleBar)
        {
            titleBar.IsVisible = false;
            layout.RowDefinitions[0].Height = new GridLength(0);
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ActualTransparencyLevelProperty)
        {
            UpdateBackdropLayers();
        }
    }

    private void UpdateBackdropLayers()
        => WindowBackdrop.UpdateLayers(this, _useAcrylic && !AcrylicAvailability.IsBlockedByOs());

    private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs args)
    {
        // 閉じるボタンの上はボタン自身の操作に任せる。
        if (args.Source is Visual visual && visual.FindAncestorOfType<Button>() is not null)
        {
            return;
        }

        if (args.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            BeginMoveDrag(args);
        }
    }

    private void Close_Click(object? sender, RoutedEventArgs args) => Close();
}
