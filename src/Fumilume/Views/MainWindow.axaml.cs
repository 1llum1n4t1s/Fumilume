using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using AvaloniaEdit.Search;
using CommunityToolkit.Mvvm.Input;
using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Views;

public sealed partial class MainWindow : Window
{
    private static readonly bool UsesMacPlatformConventions = OperatingSystem.IsMacOS();

    static MainWindow()
    {
        // DragDrop は Bubble のみ。クラスハンドラーで AvaloniaEdit の文字ドロップより先に受ける。
        DragDrop.DragEnterEvent.AddClassHandler<TextArea>((area, args) =>
            area.FindAncestorOfType<MainWindow>()?.OnFileDragOver(area, args));
        DragDrop.DragOverEvent.AddClassHandler<TextArea>((area, args) =>
            area.FindAncestorOfType<MainWindow>()?.OnFileDragOver(area, args));
        DragDrop.DropEvent.AddClassHandler<TextArea>((area, args) =>
            area.FindAncestorOfType<MainWindow>()?.OnFileDrop(area, args));
    }

    private readonly MainWindowViewModel _viewModel;
    private readonly AppOptionsViewModel _options;
    private readonly IExternalFileChangeMonitor _fileChangeMonitor;
    private readonly TextEditor _editor;
    private readonly SearchPanel _searchPanel;
    private readonly BracketHighlighter _bracketHighlighter;
    private readonly FullWidthSpaceHider _fullWidthSpaceHider = new();
    private readonly ColumnDefinition _sidePanelColumn;
    private DocumentViewModel? _boundDocument;
    private PdfDocumentViewModel? _boundPdf;
    private SettingsView? _settingsView;
    private bool _closeConfirmed;
    private bool _closeCheckInProgress;
    private bool _syncingCaret;
    private bool _opened;
    private bool _formatDocumentChordPending;
    private DateTime _workspaceChordStarted;
    private readonly Queue<IReadOnlyList<string>> _pendingForwardedArguments = [];
    private Task _forwardedOpen = Task.CompletedTask;

    /// <summary>XAML ローダー用（プレビューア）。設定は自分で読み込む。</summary>
    public MainWindow()
        : this(null)
    {
    }

    /// <param name="settings">
    /// <see cref="App"/> が起動時に読み込んだ設定。null のときは自分で読む。
    /// </param>
    public MainWindow(AppSettings? settings)
        : this(settings, null)
    {
    }

    /// <param name="shellFiles">ファイル操作の実装。null のときは実行中の OS の実装を使う（テストが差し替える）。</param>
    internal MainWindow(AppSettings? settings, IShellFileService? shellFiles)
    {
        InitializeComponent();

        settings ??= SettingsService.Load();
        var dialogs = new EditorDialogService(this);
        _fileChangeMonitor = new ExternalFileChangeMonitor();
        _viewModel = new MainWindowViewModel(
            new DocumentFileService(),
            dialogs,
            settings,
            fileChangeMonitor: _fileChangeMonitor,
            shellFiles: shellFiles ?? CreatePlatformShellFiles());
        _options = _viewModel.Options;
        DataContext = _viewModel;

        var workspaceGrid = this.FindControl<Grid>("WorkspaceGrid")
            ?? throw new InvalidOperationException("ワークスペースを初期化できませんでした。");
        ConfigurePlatformWindowChrome(workspaceGrid);
        _sidePanelColumn = workspaceGrid.ColumnDefinitions[0];
        _sidePanelColumn.Width = new GridLength(Math.Clamp(
            settings.SidePanelWidth,
            AppSettingsDefaults.MinimumSidePanelWidth,
            AppSettingsDefaults.MaximumSidePanelWidth));
        InitializeFolderExplorer();
        InitializeContextMenus();
        InitializeTabStrip();

        _editor = this.FindControl<TextEditor>("Editor")
            ?? throw new InvalidOperationException("エディタを初期化できませんでした。");
        _searchPanel = SearchPanel.Install(_editor);
        _searchPanel.TemplateApplied += SearchPanel_TemplateApplied;
        _ = new EditorInputMethod(_editor);
        _editor.TextArea.TextView.BackgroundRenderers.Add(new BookmarkRenderer(() => _boundDocument));
        _bracketHighlighter = new BracketHighlighter(_editor);
        // AvaloniaEdit の選択用 colorizer より後ろに置き、選択中も透明の前景を保つ。
        _editor.TextArea.TextView.LineTransformers.Add(_fullWidthSpaceHider);
        ApplyUiFontOptions();
        ApplyEditorOptions();
        ApplyTabHeight();

        BuildEditorContextMenu();
        ApplyPlatformShortcutLabels();
        RoundedClip.Attach(this.FindControl<Border>("ContentIsland"));
        ApplyWindowDecorations(WindowState);
        ApplyBackdrop();
        RestoreWindowBounds(settings);

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        UpdateSettingsView();
        _options.PropertyChanged += OnOptionsPropertyChanged;
        _editor.TextArea.Caret.PositionChanged += OnEditorCaretPositionChanged;
        _editor.TextArea.SelectionChanged += OnEditorSelectionChanged;

        // キーボードマクロの記録。移動と削除は AvaloniaEdit が処理する前に見たいので Tunnel で受ける
        // （読むだけで Handled は立てない）。打った文字そのものは TextEntered から拾う。
        _editor.TextArea.AddHandler(KeyDownEvent, OnEditorKeyDownForMacro, RoutingStrategies.Tunnel);
        _editor.TextArea.TextEntered += OnEditorTextEnteredForMacro;
        AddHandler(KeyDownEvent, OnGlobalKeyDown, RoutingStrategies.Tunnel);
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragEnterEvent, OnFileDragOver);
        AddHandler(DragDrop.DragOverEvent, OnFileDragOver);
        AddHandler(DragDrop.DropEvent, OnFileDrop);
        // システムのライト・ダーク切り替えにも強調表示の配色を追従させる。
        ActualThemeVariantChanged += (_, _) =>
        {
            ApplySyntaxHighlighting();
            ApplyCurrentLineColors();
        };
        BindSelectedDocument();

        _fileChangeMonitor.FileChanged += OnExternalFileChanged;
        Opened += OnOpened;
        // 拡大率の違うモニターへ移ると、表示領域の DIP 寸法が同じでも PDF の描き直しが要る。
        ScalingChanged += (_, _) => Dispatcher.UIThread.Post(SyncPdfScroll, DispatcherPriority.Loaded);
        Activated += OnActivated;
        Closing += OnClosing;
        Closed += OnClosed;
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    private void ConfigurePlatformWindowChrome(Grid workspaceGrid)
    {
        if (!UsesMacPlatformConventions)
        {
            return;
        }

        ExtendClientAreaToDecorationsHint = false;
        ExtendClientAreaTitleBarHeightHint = 0;
        WindowDecorations = WindowDecorations.Full;

        // macOS ではシステムのタイトルバーと traffic lights を使い、自前の Windows 用タイトルバーを隠す。
        // Row0 はタブ列のために残し（高さは ApplyTabHeight が決める）、キャプションボタンが無いので右の逃げも不要。
        if (this.FindControl<Grid>("TitleBar") is { } titleBar)
        {
            titleBar.IsVisible = false;
            if (this.FindControl<Grid>("TabStrip") is { } tabStrip)
            {
                tabStrip.Margin = new Thickness(0, 0, 8, 0);
            }
        }
    }

    private void ApplyPlatformShortcutLabels()
    {
        if (!UsesMacPlatformConventions)
        {
            return;
        }

        SetShortcutTip("NewDocumentToolbarButton", "新しい文書 (⌘N)");
        SetShortcutTip("OpenToolbarButton", "ファイルを開く (⌘O)");
        SetShortcutTip("SaveToolbarButton", "保存 (⌘S)");
        SetShortcutTip("UndoToolbarButton", "元に戻す (⌘Z)");
        SetShortcutTip("RedoToolbarButton", "やり直す (⇧⌘Z)");
        SetShortcutTip("FindToolbarButton", "検索 (⌘F)");
        SetShortcutTip("CommandPaletteButton", "すべての機能を名前で探す (⇧⌘P)");
        SetShortcutTip("TogglePreviewToolbarButton", "Markdown / CSV プレビュー (⇧⌘M)");
        SetShortcutTip("SettingsToolbarButton", "設定 (⌘,)");
        SetShortcutTip("GrepToolbarButton", "新しい検索 (⇧⌘F)");
        SetShortcutTip("ExplorerPanelButton", "エクスプローラー (⌘B)");

        if (this.FindControl<TextBlock>("CommandPaletteShortcutLabel") is { } paletteShortcut)
        {
            paletteShortcut.Text = "⇧⌘P";
        }

        if (this.FindControl<TextBlock>("PdfRendererLabel") is { } rendererLabel)
        {
            rendererLabel.Text = "macOS 標準 PDF レンダラー";
        }
    }

    private void SetShortcutTip(string controlName, string tip)
    {
        if (this.FindControl<Button>(controlName) is { } button)
        {
            ToolTip.SetTip(button, tip);
        }
    }

    private static string[] GetDroppedFilePaths(DragEventArgs args)
        => args.DataTransfer.TryGetFiles()?
            .OfType<IStorageFile>()
            .Select(file => file.TryGetLocalPath())
            .OfType<string>()
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .ToArray() ?? [];

    private void OnFileDragOver(object? sender, DragEventArgs args)
    {
        if (!args.DataTransfer.Contains(DataFormat.File))
        {
            return;
        }

        args.DragEffects = GetDroppedFilePaths(args).Length > 0
            ? args.DragEffects & DragDropEffects.Copy
            : DragDropEffects.None;
        args.Handled = true;
    }

    private void OnFileDrop(object? sender, DragEventArgs args)
    {
        if (!args.DataTransfer.Contains(DataFormat.File))
        {
            return;
        }

        // エディタへの文字挿入より先に受け取り、初回復元と既存の直列オープンを経由する。
        var paths = GetDroppedFilePaths(args);
        args.Handled = true;
        args.DragEffects = paths.Length > 0
            ? args.DragEffects & DragDropEffects.Copy
            : DragDropEffects.None;
        if (paths.Length > 0 && args.DragEffects != DragDropEffects.None)
        {
            OpenForwardedArguments(paths);
        }
    }

    private void OnOpened(object? sender, EventArgs args)
    {
        _opened = true;
        UpdateMaximizeRestoreGlyph();
        // テーマ辞書はウィンドウが VisualRoot へ接続されたあとに確定する。
        ApplyUiFontOptions();
        ApplyEditorOptions();
        _ = _viewModel.InitializeAsync(Program.StartupArgs);
        while (_pendingForwardedArguments.TryDequeue(out var arguments))
        {
            StartForwardedOpen(arguments);
        }

        if (_options.CheckUpdatesOnStartup)
        {
            _ = UpdateService.CheckAsync(this, manually: false);
        }

        _editor.Focus();
    }

    private void OnActivated(object? sender, EventArgs args)
        => _fileChangeMonitor.CheckForChanges();

    private void OnExternalFileChanged(object? sender, ExternalFileChangedEventArgs args)
        => Dispatcher.UIThread.Post(() => _ = ProcessExternalFileChangeAsync(args));

    private async Task ProcessExternalFileChangeAsync(ExternalFileChangedEventArgs change)
    {
        if (await _viewModel.ProcessExternalFileChangeAsync(change.FullPath))
        {
            _fileChangeMonitor.Acknowledge(change);
        }
    }

    private void OnClosed(object? sender, EventArgs args)
    {
        _viewModel.DisposeFolderTree();
        _fileChangeMonitor.FileChanged -= OnExternalFileChanged;
        _fileChangeMonitor.Dispose();
    }

    /// <summary>別プロセスから転送されたファイルを開き、既存ウィンドウを前面へ戻す。</summary>
    internal void OpenForwardedArguments(IReadOnlyList<string> arguments)
    {
        if (!_opened)
        {
            _pendingForwardedArguments.Enqueue(arguments);
            return;
        }

        StartForwardedOpen(arguments);
    }

    private void StartForwardedOpen(IReadOnlyList<string> arguments)
        => _forwardedOpen = OpenForwardedArgumentsAfterAsync(_forwardedOpen, arguments);

    private async Task OpenForwardedArgumentsAfterAsync(
        Task previous,
        IReadOnlyList<string> arguments)
    {
        await previous;
        await _viewModel.OpenForwardedPathsAsync(arguments);
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
    }

    // ===== エディタのオプション =====

    private void ApplyEditorOptions()
    {
        // 表示
        _editor.ShowLineNumbers = _options.ShowLineNumbers;
        _editor.WordWrap = _options.WordWrap;
        _editor.Options.InheritWordWrapIndentation = _options.InheritWordWrapIndentation;
        _editor.Options.HighlightCurrentLine = _options.HighlightCurrentLine;
        _editor.Options.ShowColumnRulers = _options.ShowColumnRuler;
        _editor.Options.ColumnRulerPositions = [_options.ColumnRulerPosition];
        _editor.Options.LineHeightFactor = _options.LineHeightFactor;

        // 記号の表示（sakura と同じく種類ごとに切れる）
        _editor.Options.ShowSpaces = _options.ShowSpaces;
        _editor.Options.ShowTabs = _options.ShowTabs;
        _editor.Options.ShowEndOfLine = _options.ShowEndOfLine;
        _editor.Options.ShowBoxForControlCharacters = _options.ShowControlCharacters;
        // 全角空白はフォントのグリフとして描かれるため、AvaloniaEdit の設定ではなく前景色で隠す。
        _fullWidthSpaceHider.IsEnabled = !_options.ShowFullWidthSpaces;
        _editor.TextArea.TextView.Redraw();

        // 編集
        _editor.Options.IndentationSize = _options.IndentationSize;
        _editor.Options.ConvertTabsToSpaces = _options.ConvertTabsToSpaces;
        _editor.Options.AcceptsTab = _options.AcceptsTab;
        _editor.Options.EnableRectangularSelection = _options.EnableRectangularSelection;
        _editor.Options.EnableVirtualSpace = _options.EnableVirtualSpace;
        _editor.Options.EnableTextDragDrop = _options.EnableTextDragDrop;
        // 文字のドラッグ設定を切っても、ファイルのドロップは有効に保つ。
        DragDrop.SetAllowDrop(_editor.TextArea, true);
        _editor.Options.CutCopyWholeLine = _options.CutCopyWholeLine;
        _editor.Options.AllowScrollBelowDocument = _options.AllowScrollBelowDocument;
        _editor.Options.AllowToggleOverstrikeMode = _options.AllowToggleOverstrikeMode;
        _editor.Options.HideCursorWhileTyping = _options.HideCursorWhileTyping;
        _editor.Options.EnableHyperlinks = _options.EnableHyperlinks;
        _editor.Options.EnableEmailHyperlinks = _options.EnableHyperlinks;

        // VS Code 形式の引用符付きリストを解釈し、最後は等幅フォントへ落とす。
        _editor.FontFamily = new FontFamily(EditorFontFamily.ToAvalonia(_options.EditorFontFamily));
        _editor.FontSize = _options.EditorFontSize;

        ApplySyntaxHighlighting();
        ApplyCurrentLineColors();
    }

    private void ApplyCurrentLineColors()
    {
        // AvaloniaEdit の既定色（緑系）を使わず、テーマに合う青系へ固定する。
        var textView = _editor.TextArea.TextView;
        if (textView.TryFindResource("EditorCurrentLineBg", ActualThemeVariant, out var currentLineBackground))
        {
            textView.CurrentLineBackground = currentLineBackground as IBrush;
        }

        if (textView.TryFindResource("EditorCurrentLineBorder", ActualThemeVariant, out var currentLineBorder))
        {
            textView.CurrentLineBorder = currentLineBorder is IBrush brush
                ? new Pen(brush, 1)
                : null;
        }
    }

    /// <summary>タブ 1 枚の高さを反映する。項目テンプレートの Grid と ListBoxItem の
    /// ControlTheme が同じ <c>TabItemHeight</c> を DynamicResource で見ているので、
    /// ここを 1 箇所書き換えれば両方が追従する（DataTemplate の DataContext はタブ側の
    /// ビューモデルなので、テンプレートから設定を辿らせずに済ませたい）。
    /// タブ列の行（Row0）は <see cref="TabStripRowHeight"/> に追従させる。</summary>
    private void ApplyTabHeight()
    {
        Resources["TabItemHeight"] = _options.TabHeight;
        if (this.FindControl<Grid>("WorkspaceGrid") is { } workspaceGrid)
        {
            workspaceGrid.RowDefinitions[0].Height = new GridLength(TabStripRowHeight(_options.TabHeight));
        }
    }

    /// <summary>タブ列の行の高さ。タブの上に 6px の余白（窓を掴む場所）を残し、キャプションボタンの高さ 32 を下回らせない。</summary>
    internal static double TabStripRowHeight(double tabHeight) => Math.Max(32, tabHeight + 6);

    /// <summary>
    /// 今の文書に合う強調表示を当てる。同梱定義の役割名をOne Dark／One Lightの
    /// 共通パレットへ割り当ててから、現在のテーマへ適用する。
    /// </summary>
    private void ApplySyntaxHighlighting()
    {
        _editor.SyntaxHighlighting = _options.EnableSyntaxHighlighting
            ? SyntaxHighlightingService.Resolve(
                _boundDocument?.FilePath,
                ActualThemeVariant == ThemeVariant.Dark)
            : null;
        _bracketHighlighter.Apply(_boundDocument?.FilePath, _options.EnableSyntaxHighlighting);
        _editor.TextArea.IndentationStrategy = EditorIndentationService.Resolve(
            _boundDocument?.FilePath,
            _editor.Options);
    }

    /// <summary>ウィンドウの継承フォントを変え、明示指定されたアイコンとエディタは各自の設定を保つ。</summary>
    private void ApplyUiFontOptions()
    {
        FontFamily = AppFontFamilies.ResolveUiFont(_options.UiFontFamily);
        FontSize = _options.UiFontSize;
    }

    private void OnOptionsPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(AppOptionsViewModel.UseAcrylic))
        {
            ApplyBackdrop();
            return;
        }

        if (args.PropertyName == nameof(AppOptionsViewModel.TabHeight))
        {
            ApplyTabHeight();
            return;
        }

        if (args.PropertyName is nameof(AppOptionsViewModel.UiFontFamily) or nameof(AppOptionsViewModel.UiFontSize))
        {
            ApplyUiFontOptions();
            return;
        }

        // エディタに関係しない設定では、構文表示とインデント規則を作り直さない。
        // テーマは ActualThemeVariantChanged から現在の変種を反映する。
        if (args.PropertyName is nameof(AppOptionsViewModel.SearchMatchCase)
            or nameof(AppOptionsViewModel.SearchUseRegex)
            or nameof(AppOptionsViewModel.SearchUseCaretWord)
            or nameof(AppOptionsViewModel.RestoreCaretPosition)
            or nameof(AppOptionsViewModel.WarnOnLargeFile)
            or nameof(AppOptionsViewModel.LargeFileThresholdMegabytes)
            or nameof(AppOptionsViewModel.CreateBackupOnSave)
            or nameof(AppOptionsViewModel.ConfirmOnExit)
            or nameof(AppOptionsViewModel.RestoreSession)
            or nameof(AppOptionsViewModel.RememberWindowBounds)
            or nameof(AppOptionsViewModel.CheckUpdatesOnStartup)
            or nameof(AppOptionsViewModel.ThemeMode))
        {
            return;
        }

        ApplyEditorOptions();
    }

    // ===== ウィンドウの地（アクリル / 単色） =====

    /// <summary>設定のアクリル可否をウィンドウへ反映する。実際に効いたかどうかは
    /// <see cref="TopLevel.ActualTransparencyLevel"/> で確認し、効かない環境では単色へ落とす。</summary>
    private void ApplyBackdrop()
    {
        TransparencyLevelHint = _options.UseAcrylic
            ? [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.None]
            : [WindowTransparencyLevel.None];
        UpdateBackdropLayers();
    }

    private void UpdateBackdropLayers()
    {
        var acrylicActive = _options.UseAcrylic
            && ActualTransparencyLevel == WindowTransparencyLevel.AcrylicBlur;
        var acrylic = this.FindControl<ExperimentalAcrylicBorder>("AcrylicLayer");
        var scrim = this.FindControl<Border>("AcrylicScrim");
        var fallback = this.FindControl<Border>("FallbackLayer");
        if (acrylic is not null) acrylic.IsVisible = acrylicActive;
        if (scrim is not null) scrim.IsVisible = acrylicActive;
        if (fallback is not null) fallback.IsVisible = !acrylicActive;
    }

    // ===== ウィンドウ位置とサイズ =====

    private void RestoreWindowBounds(AppSettings settings)
    {
        if (!settings.RememberWindowBounds)
        {
            return;
        }

        if (settings.WindowWidth > 0 && settings.WindowHeight > 0)
        {
            Width = Math.Max(settings.WindowWidth, MinWidth);
            Height = Math.Max(settings.WindowHeight, MinHeight);
        }

        if (settings.WindowX != int.MinValue && settings.WindowY != int.MinValue)
        {
            // 位置は画面構成が変わっている可能性があるため、Screens が読める Opened 後に検証して適用する。
            WindowStartupLocation = WindowStartupLocation.Manual;
            Opened += RestorePositionOnce;
        }

        if (settings.WindowMaximized)
        {
            WindowState = WindowState.Maximized;
        }

        void RestorePositionOnce(object? sender, EventArgs args)
        {
            Opened -= RestorePositionOnce;
            var target = new PixelPoint(settings.WindowX, settings.WindowY);
            // 前回のモニターが外れている場合にウィンドウが画面外へ出るのを防ぐ。
            if (Screens.All.Any(screen => screen.Bounds.Contains(target)))
            {
                Position = target;
            }
        }
    }

    private void SaveWindowBounds()
    {
        var settings = _options.Settings;
        settings.SidePanelWidth = Math.Clamp(
            _viewModel.SidePanel.IsOpen ? _sidePanelColumn.Width.Value : _sidePanelOpenWidth,
            AppSettingsDefaults.MinimumSidePanelWidth,
            AppSettingsDefaults.MaximumSidePanelWidth);
        if (!settings.RememberWindowBounds)
        {
            return;
        }

        settings.WindowMaximized = WindowState is WindowState.Maximized or WindowState.FullScreen;
        if (WindowState == WindowState.Normal)
        {
            // 最大化・最小化中のサイズを保存すると次回に復元できないので、通常状態のときだけ更新する。
            settings.WindowWidth = Width;
            settings.WindowHeight = Height;
            settings.WindowX = Position.X;
            settings.WindowY = Position.Y;
        }
    }

    // ===== 文書の切り替え =====

    private void BindSelectedDocument()
    {
        if (_boundDocument is not null)
        {
            _boundDocument.PropertyChanged -= OnBoundDocumentPropertyChanged;
            _boundDocument.Bookmarks.Changed -= OnBookmarksChanged;
        }

        _boundDocument = _viewModel.SelectedDocument;
        if (_boundDocument is null)
        {
            // 設定タブを選んでいる状態。エディタは隠れているので空の文書を差しておく。
            _editor.Document = new TextDocument();
            return;
        }

        _boundDocument.PropertyChanged += OnBoundDocumentPropertyChanged;
        _boundDocument.Bookmarks.Changed += OnBookmarksChanged;
        _editor.Document = _boundDocument.EditorDocument;
        ApplySyntaxHighlighting();
        RestoreCaretFromDocument(scrollIntoView: false);
        InvalidateBookmarks();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MainWindowViewModel.SettingsTab))
        {
            UpdateSettingsView();
        }
        if (args.PropertyName == nameof(MainWindowViewModel.IsCommandPaletteOpen))
        {
            if (_viewModel.IsCommandPaletteOpen)
            {
                OnCommandPaletteOpened();
            }

            return;
        }

        if (args.PropertyName != nameof(MainWindowViewModel.SelectedTab))
        {
            return;
        }

        BindSelectedDocument();
        if (_viewModel.IsDocumentSelected && !_openingFolderNode)
        {
            _editor.Focus();
        }
        BindSelectedPdf();
        if (_viewModel.IsPdfSelected)
        {
            // タブ切り替えだけでは Viewport が変わらない場合もあるため、選択時にも渡す。
            // 表示が切り替わってから、キー操作を受ける表示部分へフォーカスを移す。
            Dispatcher.UIThread.Post(
                () =>
                {
                    SyncPdfScroll();
                    if (!_openingFolderNode && _viewModel.IsPdfSelected)
                    {
                        this.FindControl<ScrollViewer>("PdfScrollViewer")?.Focus();
                    }
                },
                DispatcherPriority.Loaded);
        }
    }

    /// <summary>選択中の PDF のスクロール要求を受けられるようにする。要求は ViewModel が位置の正本として出す。</summary>
    private void BindSelectedPdf()
    {
        var pdf = _viewModel.SelectedPdf;
        if (!ReferenceEquals(pdf, _boundPdf))
        {
            if (_boundPdf is not null) _boundPdf.PropertyChanged -= OnBoundPdfPropertyChanged;
            _boundPdf = pdf;
            if (pdf is not null) pdf.PropertyChanged += OnBoundPdfPropertyChanged;
        }

        // タブ選択の通知より前に、ViewModel が要求を出していることがある。
        if (pdf?.ScrollRequest is not null)
        {
            Dispatcher.UIThread.Post(ApplyPdfScrollRequest, DispatcherPriority.Loaded);
        }
    }

    private void OnBoundPdfPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(PdfDocumentViewModel.ScrollRequest)
            && sender is PdfDocumentViewModel { ScrollRequest: not null })
        {
            Dispatcher.UIThread.Post(ApplyPdfScrollRequest, DispatcherPriority.Loaded);
        }
    }

    private void OnPdfScrollChanged(object? sender, ScrollChangedEventArgs args) => SyncPdfScroll();

    /// <summary>表示領域の大きさとスクロール位置を ViewModel へ渡す。適用待ちの要求があれば、位置の報告より先に適用する。</summary>
    private void SyncPdfScroll()
    {
        if (_viewModel.SelectedPdf is not { } pdf
            || this.FindControl<ScrollViewer>("PdfScrollViewer") is not { } viewer)
        {
            return;
        }

        UpdatePdfViewport();
        if (pdf.ScrollRequest is not null)
        {
            ApplyPdfScrollRequest();
            return;
        }

        pdf.ReportScroll(viewer.Offset.X, viewer.Offset.Y);
    }

    private void ApplyPdfScrollRequest()
    {
        if (_viewModel.SelectedPdf is not { ScrollRequest: { } request } pdf
            || this.FindControl<ScrollViewer>("PdfScrollViewer") is not { } viewer)
        {
            return;
        }

        // 共有の ScrollViewer が、この PDF の内容寸法へ追従してから位置を当てる。
        // 追従前に当てると、前のタブの寸法で位置が丸められる。
        if (viewer.Extent.Height + 1 < pdf.ContentHeight)
        {
            return;
        }

        viewer.Offset = new Vector(request.OffsetX, request.OffsetY);
        pdf.CompleteScrollRequest(request.Id, viewer.Offset.X, viewer.Offset.Y);
    }

    private void OnPdfPageInputKeyDown(object? sender, KeyEventArgs args)
    {
        if (_viewModel.SelectedPdf is not { } pdf) return;
        if (args.Key == Key.Enter)
        {
            _ = pdf.CommitPageInputCommand.ExecuteAsync(null);
        }
        else if (args.Key == Key.Escape)
        {
            pdf.ResetPageInput();
        }
        else
        {
            return;
        }

        this.FindControl<ScrollViewer>("PdfScrollViewer")?.Focus();
        args.Handled = true;
    }

    private void OnPdfPageInputLostFocus(object? sender, RoutedEventArgs args)
        => _viewModel.SelectedPdf?.ResetPageInput();

    /// <summary>PDF の表示領域を操作するキー。入力欄・一覧・メニューにフォーカスがあるときは何もしない。</summary>
    private bool HandlePdfNavigationKey(PdfDocumentViewModel pdf, KeyEventArgs args, object? focused)
    {
        if (this.FindControl<ScrollViewer>("PdfScrollViewer") is not { } viewer) return false;
        var inViewer = focused is null or Window || ReferenceEquals(focused, viewer)
            || (focused is Visual visual && viewer.IsVisualAncestorOf(visual));
        // ボタンにフォーカスがあるときの Space は、ボタンの押下を優先する。
        if (!inViewer && !(focused is Button && args.Key != Key.Space)) return false;
        var page = Math.Max(viewer.Viewport.Height * 0.9, 1);
        double delta;
        switch (args.Key)
        {
            case Key.PageDown when args.KeyModifiers == KeyModifiers.None:
            case Key.Space when args.KeyModifiers == KeyModifiers.None:
                delta = page;
                break;
            case Key.PageUp when args.KeyModifiers == KeyModifiers.None:
            case Key.Space when args.KeyModifiers == KeyModifiers.Shift:
                delta = -page;
                break;
            case Key.Down when args.KeyModifiers == KeyModifiers.None:
                delta = 48;
                break;
            case Key.Up when args.KeyModifiers == KeyModifiers.None:
                delta = -48;
                break;
            case Key.Home when args.KeyModifiers == KeyModifiers.None:
                _ = pdf.NavigateAsync(1);
                return true;
            case Key.End when args.KeyModifiers == KeyModifiers.None:
                _ = pdf.NavigateAsync(pdf.PageCount);
                return true;
            default:
                return false;
        }

        viewer.Offset = new Vector(viewer.Offset.X, Math.Max(0, viewer.Offset.Y + delta));
        return true;
    }

    private void UpdateSettingsView()
    {
        if (_settingsView is null && _viewModel.SettingsTab is not null)
        {
            _settingsView = new SettingsView();
            this.FindControl<ContentControl>("SettingsHost")!.Content = _settingsView;
        }

        if (_settingsView is not null)
        {
            _settingsView.DataContext = _viewModel.SettingsTab;
        }
    }

    private void UpdatePdfViewport()
    {
        if (_viewModel.SelectedPdf is not { } pdf
            || this.FindControl<ScrollViewer>("PdfScrollViewer") is not { } viewer)
        {
            return;
        }

        // ページを囲む余白を除いた大きさと表示の拡大率を渡す。余白の幅は配置計算と同じ定数を使う。
        _ = pdf.UpdateViewportAsync(new Size(
            viewer.Viewport.Width - 2 * Models.PdfPageLayout.Margin,
            viewer.Viewport.Height - 2 * Models.PdfPageLayout.Margin), RenderScaling);
    }

    private void OnEditorCaretPositionChanged(object? sender, EventArgs args)
    {
        _bracketHighlighter.InvalidatePairHighlight();
        if (_syncingCaret || _boundDocument is null)
        {
            return;
        }

        _syncingCaret = true;
        try
        {
            _boundDocument.CaretIndex = _editor.CaretOffset;
            PushSelectionToDocument();
        }
        finally
        {
            _syncingCaret = false;
        }
    }

    private void OnBookmarksChanged(object? sender, EventArgs args) => InvalidateBookmarks();

    /// <summary>印の増減を背景レイヤーへ反映する（印は文字ではないので文書の変更通知では引き直されない）。</summary>
    private void InvalidateBookmarks()
        => _editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);

    /// <summary>選択範囲の変化を文書側へ渡す。変換系・行編集系のコマンドはこれを対象にする。</summary>
    private void OnEditorSelectionChanged(object? sender, EventArgs args)
    {
        if (_syncingCaret || _boundDocument is null)
        {
            return;
        }

        _syncingCaret = true;
        try
        {
            PushSelectionToDocument();
        }
        finally
        {
            _syncingCaret = false;
        }
    }

    private void PushSelectionToDocument()
    {
        if (_boundDocument is null)
        {
            return;
        }

        _boundDocument.SelectionStart = _editor.SelectionStart;
        _boundDocument.SelectionLength = _editor.SelectionLength;
    }

    private void OnBoundDocumentPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_syncingCaret)
        {
            return;
        }

        if (args.PropertyName == nameof(DocumentViewModel.CaretIndex))
        {
            RestoreCaretFromDocument(scrollIntoView: true);
        }
        else if (args.PropertyName is nameof(DocumentViewModel.SelectionStart)
                 or nameof(DocumentViewModel.SelectionLength))
        {
            RestoreSelectionFromDocument();
        }
        else if (args.PropertyName == nameof(DocumentViewModel.FilePath))
        {
            // 名前を付けて保存で拡張子が決まったら、その場で強調表示を切り替える。
            ApplySyntaxHighlighting();
        }
    }

    /// <summary>コマンドが動かした選択範囲をエディタへ映す（続けて別の変換を掛けられるように）。</summary>
    private void RestoreSelectionFromDocument()
    {
        if (_boundDocument is null)
        {
            return;
        }

        _syncingCaret = true;
        try
        {
            var length = _boundDocument.EditorDocument.TextLength;
            var start = Math.Clamp(_boundDocument.SelectionStart, 0, length);
            _editor.Select(start, Math.Clamp(_boundDocument.SelectionLength, 0, length - start));
        }
        finally
        {
            _syncingCaret = false;
        }
    }

    private void RestoreCaretFromDocument(bool scrollIntoView)
    {
        if (_boundDocument is null)
        {
            return;
        }

        _syncingCaret = true;
        try
        {
            _editor.CaretOffset = Math.Clamp(
                _boundDocument.CaretIndex,
                0,
                _boundDocument.EditorDocument.TextLength);
            if (scrollIntoView)
            {
                _editor.ScrollToLine(_boundDocument.CurrentLine);
            }
        }
        finally
        {
            _syncingCaret = false;
        }
    }

    // ===== コマンドメニューとコマンドパレット =====

    /// <summary>
    /// エディタの右クリックメニューを <see cref="EditorCommandCatalog"/> から組む。
    ///
    /// 変換・整形の類は「今どこを選んでいるか」が決まって初めて意味を持つので、常時見えるツールバーではなく
    /// 選択したその場に出す。ツールバーへ並べていた区分ボタン 4 つの置き換えでもある。
    ///
    /// <c>MenuFlyout.ItemsSource</c> でデータバインドすると、階層メニューの Header と ItemsSource を
    /// リフレクション束縛（<c>ReflectionBinding</c>）で引くことになり、<c>PublishAot</c> のトリミングで
    /// 落ちる。項目数は起動時に確定するので、ここで組み立てる。
    /// </summary>
    private void BuildEditorContextMenu()
    {
        var primaryModifier = UsesMacPlatformConventions ? KeyModifiers.Meta : KeyModifiers.Control;
        var cut = CreateEditorAction("切り取り", new KeyGesture(Key.X, primaryModifier), () => _editor.Cut());
        var copy = CreateEditorAction("コピー", new KeyGesture(Key.C, primaryModifier), () => _editor.Copy());
        var paste = CreateEditorAction("貼り付け", new KeyGesture(Key.V, primaryModifier), () => _editor.Paste());
        var selectAll = CreateEditorAction("すべて選択", new KeyGesture(Key.A, primaryModifier), () => _editor.SelectAll());

        var flyout = new MenuFlyout();
        flyout.Items.Add(cut);
        flyout.Items.Add(copy);
        flyout.Items.Add(paste);
        flyout.Items.Add(selectAll);
        flyout.Items.Add(new Separator());

        foreach (var group in _viewModel.EditorMenu)
        {
            var parent = new MenuItem
            {
                Header = group.Title,
                Icon = CreateCategoryIcon(group.Title),
            };
            foreach (var leaf in group.Children)
            {
                parent.Items.Add(new MenuItem
                {
                    Header = leaf.Title,
                    Command = leaf.Command,
                    CommandParameter = leaf.CommandParameter,
                    InputGesture = ParseGesture(leaf.Gesture),
                });
            }

            flyout.Items.Add(parent);
        }

        // 選択が要る項目は、開くたびに今の状態で判断する。
        flyout.Opening += (_, _) =>
        {
            var hasSelection = _editor.SelectionLength > 0;
            cut.IsEnabled = hasSelection;
            copy.IsEnabled = hasSelection;
        };

        _editor.ContextFlyout = flyout;
    }

    private static MenuItem CreateEditorAction(string header, KeyGesture gesture, Action run)
    {
        var item = new MenuItem { Header = header, InputGesture = gesture };
        item.Click += (_, _) => run();
        return item;
    }

    /// <summary>区分の見出しに添えるアイコン。対応が無ければ何も付けない。</summary>
    private static Control? CreateCategoryIcon(string category)
    {
        var glyph = EditorCommandCatalog.CategoryIcons
            .FirstOrDefault(icon => icon.Category == category)?.Glyph;
        return glyph is null
            ? null
            : new TextBlock { Text = glyph, FontFamily = new FontFamily("fonts:Fumilume#FluentSystemIcons-Regular"), FontSize = 14 };
    }

    /// <summary>メニュー右端へ出すキー表示。読めない書式は表示しないだけで、機能は動く。</summary>
    private static KeyGesture? ParseGesture(string? gesture)
    {
        if (string.IsNullOrWhiteSpace(gesture))
        {
            return null;
        }

        try
        {
            return KeyGesture.Parse(gesture);
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException)
        {
            return null;
        }
    }

    private void DocumentToolbar_SizeChanged(object? sender, SizeChangedEventArgs args)
    {
        if (sender is Control toolbar)
        {
            toolbar.Classes.Set("compact", args.NewSize.Width < 560);
        }
    }

    /// <summary>コマンド欄が狭いときは、ショートカット、文言の順に隠す。</summary>
    private void CommandPaletteButton_SizeChanged(object? sender, SizeChangedEventArgs args)
    {
        if (this.FindControl<TextBlock>("CommandPaletteShortcutLabel") is { } shortcut)
        {
            shortcut.IsVisible = args.NewSize.Width >= 250;
        }

        if (this.FindControl<TextBlock>("CommandPaletteTextLabel") is { } label)
        {
            label.IsVisible = args.NewSize.Width >= 110;
        }
    }

    private void OnCommandPaletteOpened()
    {
        var input = this.FindControl<TextBox>("CommandPaletteInput");
        // 開いた直後はレイアウトが済んでいないので、次のフレームで入力欄へ移す。
        Dispatcher.UIThread.Post(() =>
        {
            input?.Focus();
            input?.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void CommandPaletteScrim_PointerPressed(object? sender, PointerPressedEventArgs args)
    {
        // 外側の暗幕を押したときだけ閉じる（パレット本体のクリックは素通しする）。
        if (ReferenceEquals(args.Source, sender))
        {
            _viewModel.CloseCommandPaletteCommand.Execute(null);
            args.Handled = true;
        }
    }

    private void CommandPaletteList_DoubleTapped(object? sender, TappedEventArgs args)
    {
        _viewModel.RunSelectedPaletteCommandCommand.Execute(null);
        args.Handled = true;
    }

    private void CommandPalette_KeyDown(object? sender, KeyEventArgs args)
    {
        switch (args.Key)
        {
            case Key.Escape:
                _viewModel.CloseCommandPaletteCommand.Execute(null);
                _editor.Focus();
                args.Handled = true;
                break;
            case Key.Enter:
                _viewModel.RunSelectedPaletteCommandCommand.Execute(null);
                _editor.Focus();
                args.Handled = true;
                break;
            case Key.Down:
                MovePaletteSelection(1);
                args.Handled = true;
                break;
            case Key.Up:
                MovePaletteSelection(-1);
                args.Handled = true;
                break;
        }
    }

    /// <summary>入力欄に居たままでも候補を選び替えられるようにする。</summary>
    private void MovePaletteSelection(int delta)
    {
        var results = _viewModel.CommandPaletteResults;
        if (results.Count == 0)
        {
            return;
        }

        var current = _viewModel.SelectedPaletteCommand is { } selected
            ? results.IndexOf(selected)
            : -1;
        var next = Math.Clamp(current + delta, 0, results.Count - 1);
        _viewModel.SelectedPaletteCommand = results[next];
        this.FindControl<ListBox>("CommandPaletteList")?.ScrollIntoView(next);
    }

    // ===== 検索 =====

    private void OnGlobalKeyDown(object? sender, KeyEventArgs args)
    {
        if (_formatDocumentChordPending)
        {
            if (DateTime.UtcNow - _workspaceChordStarted > TimeSpan.FromSeconds(3))
                _formatDocumentChordPending = false;
            else if (args.Key is Key.LeftCtrl or Key.RightCtrl or Key.LWin or Key.RWin
                or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt)
                return;
        }
        var primaryOnly = args.KeyModifiers == (UsesMacPlatformConventions ? KeyModifiers.Meta : KeyModifiers.Control);
        if (_viewModel.SelectedPdf is { } pdf && !_viewModel.IsCommandPaletteOpen
            && FocusManager?.GetFocusedElement() is not TextBox)
        {
            if (primaryOnly && args.Key == Key.C)
            {
                _viewModel.CopyPdfSelectionCommand.Execute(null);
                args.Handled = true;
                return;
            }
            if (primaryOnly && args.Key == Key.A)
            {
                pdf.SelectAllTextCommand.Execute(null);
                args.Handled = true;
                return;
            }
            if (HandlePdfNavigationKey(pdf, args, FocusManager?.GetFocusedElement()))
            {
                args.Handled = true;
                return;
            }
        }
        if (_formatDocumentChordPending && primaryOnly && args.Key == Key.O)
        {
            _formatDocumentChordPending = false;
            _viewModel.OpenFolderCommand.Execute(null);
            args.Handled = true;
            return;
        }
        if (args.Key == Key.B
            && args.KeyModifiers == ((UsesMacPlatformConventions ? KeyModifiers.Meta : KeyModifiers.Control) | KeyModifiers.Shift))
        {
            _viewModel.SidePanel.ToggleSidePanelCommand.Execute(null);
            args.Handled = true;
            return;
        }
        if (primaryOnly && args.Key == Key.B)
        {
            _viewModel.ToggleFolderTreeCommand.Execute(null);
            args.Handled = true;
            return;
        }
        if (UsesMacPlatformConventions && primaryOnly && args.Key == Key.K)
        {
            _formatDocumentChordPending = true;
            _workspaceChordStarted = DateTime.UtcNow;
            _viewModel.StatusMessage = "⌘K が押されました。⌘O でフォルダを開きます";
            args.Handled = true;
            return;
        }
        if (TryHandleMacShortcut(args))
        {
            return;
        }

        var controlOnly = args.KeyModifiers == KeyModifiers.Control;
        if (_formatDocumentChordPending)
        {
            _formatDocumentChordPending = false;
            if (controlOnly && args.Key == Key.D && _viewModel.IsDocumentSelected)
            {
                _viewModel.RunEditorCommandCommand.Execute(EditorCommandId.FormatDocument);
                args.Handled = true;
                return;
            }
        }

        // 複数ストロークは KeyBinding で表せないため、フォルダを開く Ctrl+K, Ctrl+O と
        // 文書全体を書式整形する Ctrl+K, Ctrl+D をここで受ける。
        if (controlOnly && args.Key == Key.K)
        {
            _formatDocumentChordPending = true;
            _workspaceChordStarted = DateTime.UtcNow;
            _viewModel.StatusMessage = ControlKChordMessage(UsesMacPlatformConventions);
            args.Handled = true;
            return;
        }

        // Ctrl+O 単独は二打目として使われる Ctrl+K, Ctrl+O より後に判定する（XAML の KeyBinding だと先に奪う）。
        if (controlOnly && args.Key == Key.O)
        {
            _viewModel.OpenCommand.Execute(null);
            args.Handled = true;
            return;
        }

        // フォルダ横断検索はどのタブを見ていても始められる（結果タブからの再検索を含む）。
        var primaryModifier = UsesMacPlatformConventions ? KeyModifiers.Meta : KeyModifiers.Control;
        if (args.KeyModifiers.HasFlag(primaryModifier)
            && args.KeyModifiers.HasFlag(KeyModifiers.Shift)
            && args.Key == Key.F)
        {
            _viewModel.GrepCommand.Execute(null);
            args.Handled = true;
            return;
        }

        if (!_viewModel.IsDocumentSelected)
        {
            return;
        }

        if (args.KeyModifiers.HasFlag(primaryModifier) && args.Key == Key.F)
        {
            OpenSearch(replace: false);
            args.Handled = true;
        }
        else if (args.KeyModifiers.HasFlag(primaryModifier) && args.Key == Key.H)
        {
            OpenSearch(replace: true);
            args.Handled = true;
        }
        else if (args.Key == Key.F3)
        {
            ShowEditorForSearch();
            if (!_searchPanel.IsOpened)
            {
                OpenSearch(replace: false);
            }
            else if (args.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                _searchPanel.FindPrevious();
            }
            else
            {
                _searchPanel.FindNext(_editor.CaretOffset);
                _viewModel.RecordMacroStep(new MacroStep
                {
                    Kind = MacroStepKind.FindNext,
                    Text = _searchPanel.SearchPattern ?? string.Empty,
                    MatchCase = _searchPanel.MatchCase,
                    UseRegex = _searchPanel.UseRegex,
                });
            }

            args.Handled = true;
        }
    }

    /// <summary>macOS では二打目のフォルダを開く操作が ⌘O なので、実際に効くキーだけを案内する。</summary>
    internal static string ControlKChordMessage(bool macOS)
        => macOS
            ? "Ctrl+K が押されました。⌘O でフォルダを開く、Ctrl+D で書式整形します"
            : "Ctrl+K が押されました。Ctrl+O でフォルダを開く、Ctrl+D で書式整形します";

    /// <summary>
    /// 本文向けの編集ショートカットを受けてよいか。検索・置換パネルは本文エディタの子なので
    /// <c>IsKeyboardFocusWithin</c> だけでは真になるため、入力欄（TextBox）にいるときは除く。
    /// </summary>
    internal bool EditorBodyHasFocus()
        => _editor.IsKeyboardFocusWithin && FocusManager?.GetFocusedElement() is not TextBox;

    private bool TryHandleMacShortcut(KeyEventArgs args)
    {
        if (!UsesMacPlatformConventions)
        {
            return false;
        }

        var commandOnly = args.KeyModifiers == KeyModifiers.Meta;
        var commandShift = args.KeyModifiers == (KeyModifiers.Meta | KeyModifiers.Shift);
        var commandAlt = args.KeyModifiers == (KeyModifiers.Meta | KeyModifiers.Alt);
        if (commandShift)
        {
            switch (args.Key)
            {
                case Key.Z when EditorBodyHasFocus():
                    _viewModel.RedoCommand.Execute(null);
                    break;
                case Key.S:
                    _viewModel.SaveAsCommand.Execute(null);
                    break;
                case Key.R:
                    _viewModel.ReloadCommand.Execute(null);
                    break;
                case Key.M:
                    _viewModel.TogglePreviewCommand.Execute(null);
                    break;
                case Key.P:
                    _viewModel.OpenCommandPaletteCommand.Execute(null);
                    break;
                case Key.T:
                    _viewModel.ReopenLastClosedTabCommand.Execute(null);
                    break;
                default:
                    // Command+Shift+F は下の検索処理で扱う。
                    return false;
            }
        }
        else if (commandOnly)
        {
            switch (args.Key)
            {
                case Key.N:
                    _viewModel.NewDocumentCommand.Execute(null);
                    break;
                case Key.O:
                    _viewModel.OpenCommand.Execute(null);
                    break;
                case Key.S:
                    _viewModel.SaveCommand.Execute(null);
                    break;
                case Key.W:
                    _viewModel.CloseTabCommand.Execute(_viewModel.SelectedTab);
                    break;
                case Key.G:
                    _viewModel.GoToLineCommand.Execute(null);
                    break;
                case Key.OemComma:
                    _viewModel.OpenSettingsCommand.Execute(null);
                    break;
                case Key.Z when EditorBodyHasFocus():
                    _viewModel.UndoCommand.Execute(null);
                    break;
                case Key.X when EditorBodyHasFocus():
                    _editor.Cut();
                    break;
                case Key.C when EditorBodyHasFocus():
                    _editor.Copy();
                    break;
                case Key.V when EditorBodyHasFocus():
                    _editor.Paste();
                    break;
                case Key.A when EditorBodyHasFocus():
                    _editor.SelectAll();
                    break;
                default:
                    // Command+F / Command+H は下の検索処理で扱う。
                    return false;
            }
        }
        else if (commandAlt && args.Key == Key.S)
        {
            _viewModel.SaveAllCommand.Execute(null);
        }
        else
        {
            return false;
        }

        args.Handled = true;
        return true;
    }

    // ===== キーボードマクロの記録 =====

    /// <summary>
    /// カーソル移動・削除・改行・タブを 1 手として記録する。文字入力は
    /// <see cref="OnEditorTextEnteredForMacro"/> が受けるので、ここでは扱わない。
    /// </summary>
    private void OnEditorKeyDownForMacro(object? sender, KeyEventArgs args)
    {
        if (!_viewModel.IsCapturingMacro)
        {
            return;
        }

        var shift = args.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var step = ResolveRecordedMotion(args.Key, args.KeyModifiers) is { } motion
            ? Motion(motion, shift)
            : args.Key switch
        {
            // 削除の binding は OS 共通。Alt / Meta など無操作の組み合わせは記録しない。
            Key.Back when args.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift
                => new MacroStep { Kind = MacroStepKind.DeleteBack },
            Key.Back when args.KeyModifiers == KeyModifiers.Control
                => new MacroStep { Kind = MacroStepKind.DeleteBack, Motion = MacroMotion.WordLeft },
            Key.Delete when args.KeyModifiers == KeyModifiers.None
                => new MacroStep { Kind = MacroStepKind.DeleteForward },
            Key.Delete when args.KeyModifiers == KeyModifiers.Control
                => new MacroStep { Kind = MacroStepKind.DeleteForward, Motion = MacroMotion.WordRight },
            Key.Enter or Key.Return => new MacroStep { Kind = MacroStepKind.InsertNewLine },

            // Tab / Shift+Tab は、AcceptsTab が有効なときだけ記録する（切れているとフォーカス移動になる）。
            // 再生時の設定（TAB か空白か、字下げ幅）に従わせるため、文字ではなく操作として記録する。
            Key.Tab when args.KeyModifiers == KeyModifiers.None && _editor.Options.AcceptsTab
                => new MacroStep
                {
                    Kind = _editor.SelectionLength == 0 ? MacroStepKind.InsertTab : MacroStepKind.Indent,
                },
            Key.Tab when args.KeyModifiers == KeyModifiers.Shift && _editor.Options.AcceptsTab
                => new MacroStep { Kind = MacroStepKind.Unindent },
            _ => null,
        };

        if (step is not null)
        {
            _viewModel.RecordMacroStep(step);
        }
    }

    private static MacroMotion? ResolveRecordedMotion(Key key, KeyModifiers modifiers)
    {
        if (!UsesMacPlatformConventions)
        {
            var ctrl = modifiers.HasFlag(KeyModifiers.Control);
            return key switch
            {
                Key.Left => ctrl ? MacroMotion.WordLeft : MacroMotion.CharacterLeft,
                Key.Right => ctrl ? MacroMotion.WordRight : MacroMotion.CharacterRight,
                Key.Up => MacroMotion.LineUp,
                Key.Down => MacroMotion.LineDown,
                Key.Home => ctrl ? MacroMotion.DocumentStart : MacroMotion.LineStart,
                Key.End => ctrl ? MacroMotion.DocumentEnd : MacroMotion.LineEnd,
                _ => null,
            };
        }

        // AvaloniaEdit は Avalonia.Native の macOS 用 hotkey 設定をそのまま使う。
        // Shift は選択範囲の拡張なので、移動単位を決めるときだけ除く。
        var navigationModifiers = modifiers & ~KeyModifiers.Shift;
        return (key, navigationModifiers) switch
        {
            (Key.Left, KeyModifiers.None) => MacroMotion.CharacterLeft,
            (Key.Right, KeyModifiers.None) => MacroMotion.CharacterRight,
            (Key.Left, KeyModifiers.Alt) => MacroMotion.WordLeft,
            (Key.Right, KeyModifiers.Alt) => MacroMotion.WordRight,
            (Key.Left, KeyModifiers.Meta) => MacroMotion.LineStart,
            (Key.Right, KeyModifiers.Meta) => MacroMotion.LineEnd,
            (Key.Up, KeyModifiers.None) => MacroMotion.LineUp,
            (Key.Down, KeyModifiers.None) => MacroMotion.LineDown,
            (Key.Home, KeyModifiers.None) => MacroMotion.LineStart,
            (Key.End, KeyModifiers.None) => MacroMotion.LineEnd,
            (Key.Home, KeyModifiers.Meta) => MacroMotion.DocumentStart,
            (Key.End, KeyModifiers.Meta) => MacroMotion.DocumentEnd,
            _ => null,
        };
    }

    private void OnEditorTextEnteredForMacro(object? sender, TextInputEventArgs args)
    {
        if (_viewModel.IsCapturingMacro && !string.IsNullOrEmpty(args.Text))
        {
            _viewModel.RecordMacroStep(new MacroStep { Kind = MacroStepKind.InsertText, Text = args.Text });
        }
    }

    private static MacroStep Motion(MacroMotion motion, bool extendSelection)
        => new() { Kind = MacroStepKind.MoveCaret, Motion = motion, ExtendSelection = extendSelection };

    private void SearchPanel_TemplateApplied(object? sender, TemplateAppliedEventArgs args)
    {
        var close = _searchPanel.GetVisualDescendants().OfType<Button>()
            .Single(button => ReferenceEquals(button.Command, SearchCommands.CloseSearchPanel));
        // AvaloniaEdit の RoutedCommand はフォーカス依存の実行可否を再通知しない。
        // テンプレート生成時の無効状態を残さず、閉じる操作は常にパネルへ直接送る。
        Avalonia.Automation.AutomationProperties.SetAutomationId(close, "CloseSearchPanelButton");
        close.Command = new RelayCommand(_searchPanel.Close);
    }

    private void OpenSearch(bool replace)
    {
        ShowEditorForSearch();
        // 検索条件の初期値は設定に従う（sakura の共通設定『検索』相当）。
        _searchPanel.MatchCase = _options.SearchMatchCase;
        _searchPanel.UseRegex = _options.SearchUseRegex;

        if (_options.SearchUseCaretWord && !string.IsNullOrEmpty(_editor.SelectedText))
        {
            _searchPanel.SearchPattern = _editor.SelectedText;
        }

        _searchPanel.IsReplaceMode = replace;
        _searchPanel.Open();
        Dispatcher.UIThread.Post(_searchPanel.Reactivate, DispatcherPriority.Loaded);
    }

    private void ShowEditorForSearch()
    {
        if (_viewModel.SelectedDocument is { } document)
        {
            document.IsMarkdownPreview = false;
            document.IsCsvPreview = false;
        }
    }

    // ===== フォルダ横断検索の結果 =====

    private void GrepResults_DoubleTapped(object? sender, TappedEventArgs args)
    {
        _viewModel.SelectedGrep?.OpenSelectedCommand.Execute(null);
        args.Handled = true;
    }

    private void GrepResults_KeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key is not (Key.Enter or Key.Return))
        {
            return;
        }

        _viewModel.SelectedGrep?.OpenSelectedCommand.Execute(null);
        args.Handled = true;
    }

    private void Find_Click(object? sender, RoutedEventArgs args)
        => OpenSearch(replace: false);

    // ===== ウィンドウ状態 =====

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == WindowStateProperty && change.NewValue is WindowState state)
        {
            ApplyWindowDecorations(state);
            UpdateMaximizeRestoreGlyph();
        }
        else if (change.Property == ActualTransparencyLevelProperty)
        {
            UpdateBackdropLayers();
        }
    }

    /// <summary>
    /// 最大化・全画面のときはウィンドウ枠を消す。
    ///
    /// 通常時の BorderOnly は、キャプションを自前で描いているぶん OS 側の枠（リサイズ用の掴みしろ）を
    /// 残すためのもの。最大化・全画面ではリサイズできないので枠に用は無く、画面の端に線が 1 本残るだけになる。
    /// </summary>
    private void ApplyWindowDecorations(WindowState state)
    {
        if (UsesMacPlatformConventions)
        {
            WindowDecorations = WindowDecorations.Full;
            return;
        }

        WindowDecorations = state is WindowState.Maximized or WindowState.FullScreen
            ? WindowDecorations.None
            : WindowDecorations.BorderOnly;
    }

    internal async Task<bool> PrepareForUpdateRestartAsync()
    {
        if (!IsVisible || _closeConfirmed || _closeCheckInProgress)
        {
            return false;
        }

        _closeCheckInProgress = true;
        try
        {
            if (!await _viewModel.CanCloseAsync())
            {
                return false;
            }

            SaveWindowBounds();
            return await _viewModel.PersistSessionStateAsync(requireSuccessfulSave: true);
        }
        finally
        {
            _closeCheckInProgress = false;
        }
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs args)
    {
        if (_closeConfirmed)
        {
            return;
        }

        if (RequiresSynchronousShutdownPersistence(args.CloseReason))
        {
            SaveWindowBounds();
            if (!_viewModel.PersistSessionStateForShutdown())
            {
                AppLogger.For<MainWindow>().Warn("システム終了時にセッションを保存できませんでした。");
            }

            return;
        }

        args.Cancel = true;
        if (_closeCheckInProgress)
        {
            return;
        }

        _closeCheckInProgress = true;
        try
        {
            // 未保存の確認より先に「終了しますか？」を出す（sakura の m_bExitConfirm）。
            // 未保存があるときは続く CanCloseAsync が保存の要否を尋ねるので、確認は二段になる。
            if (_options.ConfirmOnExit &&
                !await _viewModel.ConfirmExitAsync())
            {
                return;
            }

            if (!await _viewModel.CanCloseAsync())
            {
                return;
            }

            SaveWindowBounds();

            // 未保存の内容をセッションへ預けられなかったときは閉じない（黙って捨てるより止まる）。
            if (!await _viewModel.PersistSessionStateAsync())
            {
                return;
            }

            _closeConfirmed = true;
            Close();
        }
        finally
        {
            _closeCheckInProgress = false;
        }
    }

    internal static bool RequiresSynchronousShutdownPersistence(WindowCloseReason reason)
        => reason == WindowCloseReason.OSShutdown;

    // ===== タイトルバー =====

    private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs args)
    {
        // キャプションボタンの上はボタン自身の操作に任せる。ここで掴むとクリックがドラッグに化ける。
        // タブ列でもこのハンドラを共用する。タブの上はタブ自身の選択・ドラッグ操作に任せ、余白だけで窓を動かす。
        if (IsOnWindowControl(args.Source))
        {
            return;
        }

        if (args.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            BeginMoveDrag(args);
        }
    }

    private void TitleBar_DoubleTapped(object? sender, TappedEventArgs args)
    {
        if (IsOnWindowControl(args.Source))
        {
            return;
        }

        ToggleMaximize();
    }

    /// <summary>窓の移動・最大化に使ってはいけない場所（ボタンの上、またはタブ <see cref="ListBoxItem"/> の上）か。</summary>
    internal static bool IsOnWindowControl(object? source)
        => source is Visual visual
           && (visual.FindAncestorOfType<Button>(includeSelf: true) is not null
               || visual.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null);

    private void Minimize_Click(object? sender, RoutedEventArgs args)
        => WindowState = WindowState.Minimized;

    private void MaximizeRestore_Click(object? sender, RoutedEventArgs args)
        => ToggleMaximize();

    private void Close_Click(object? sender, RoutedEventArgs args)
        => Close();

    private void ToggleMaximize()
        => WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;

    private void UpdateMaximizeRestoreGlyph()
    {
        var maximizeIcon = this.FindControl<PathIcon>("MaximizeIcon");
        var restoreIcon = this.FindControl<PathIcon>("RestoreIcon");
        if (maximizeIcon is not null && restoreIcon is not null)
        {
            var isMaximized = WindowState is WindowState.Maximized or WindowState.FullScreen;
            maximizeIcon.IsVisible = !isMaximized;
            restoreIcon.IsVisible = isMaximized;
        }
    }
}
