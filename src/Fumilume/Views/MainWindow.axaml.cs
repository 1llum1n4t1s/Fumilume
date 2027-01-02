using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Collections.Concurrent;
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
    private IInputElement? _paletteReturnFocus;
    private bool _navigatingTabsByKeyboard;
    private readonly ConditionalWeakTable<GrepResultTabViewModel, StrongBox<Vector>> _grepScrollMemos = [];
    private GrepResultTabViewModel? _grepScrollRestoreTarget;

    private bool _opened;
    private bool _formatDocumentChordPending;
    private DateTime _workspaceChordStarted;
    private readonly Queue<IReadOnlyList<string>> _pendingForwardedArguments = [];
    private Task _forwardedOpen = Task.CompletedTask;
    private readonly ConcurrentQueue<IReadOnlyList<string>> _forwardedInbox = new();
    private readonly List<IReadOnlyList<string>> _openingArguments = [];

    public MainWindow()
        : this(null)
    {
    }

    public MainWindow(AppSettings? settings)
        : this(settings, null)
    {
    }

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
        InstallView();
        _ = new EditorInputMethod(_editor);
        _editor.TextArea.TextView.BackgroundRenderers.Add(new BookmarkRenderer(() => _boundDocument));
        _bracketHighlighter = new BracketHighlighter(_editor);
        _editor.TextArea.TextView.LineTransformers.Add(_fullWidthSpaceHider);
        ApplyUiFontOptions();
        ApplyEditorOptions();

        BuildEditorContextMenu();
        ApplyPlatformShortcutLabels();
        RoundedClip.Attach(this.FindControl<Border>("ContentIsland"));
        ApplyWindowDecorations(WindowState);
        ApplyBackdrop();
        RestoreWindowBounds(settings);

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.PropertyChanging += OnViewModelPropertyChanging;
        _viewModel.LastTabClosed += () => Close();
        UpdateSettingsView();
        _options.PropertyChanged += OnOptionsPropertyChanged;
        _editor.TextArea.Caret.PositionChanged += OnEditorCaretPositionChanged;
        _editor.TextArea.SelectionChanged += OnEditorSelectionChanged;

        InstallMacro();
        this.FindControl<ListBox>("GrepResultList")!.AddHandler(KeyDownEvent, GrepResults_KeyDown, RoutingStrategies.Tunnel);
        RevealOnClick("OutlineList", () => _viewModel.SidePanel.SelectedOutlineItem?.LineNumber);
        RevealOnClick("BookmarkList", () => _viewModel.SidePanel.SelectedBookmark?.LineNumber);
        var tabList = this.FindControl<ListBox>("TabList")!;
        tabList.AddHandler(KeyDownEvent, (_, args) =>
            _navigatingTabsByKeyboard = args.Key is Key.Left or Key.Right or Key.Home or Key.End,
            RoutingStrategies.Tunnel);
        tabList.AddHandler(PointerPressedEvent, (_, _) => _navigatingTabsByKeyboard = false, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnGlobalKeyDown, RoutingStrategies.Tunnel);
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragEnterEvent, OnFileDragOver);
        AddHandler(DragDrop.DragOverEvent, OnFileDragOver);
        AddHandler(DragDrop.DropEvent, OnFileDrop);
        ActualThemeVariantChanged += (_, _) =>
        {
            ApplySyntaxHighlighting();
            ApplyCurrentLineColors();
        };
        BindSelectedDocument();

        _fileChangeMonitor.FileChanged += OnExternalFileChanged;
        Opened += OnOpened;
        ScalingChanged += (_, _) => Dispatcher.UIThread.Post(SyncPdfScroll, DispatcherPriority.Loaded);
        Activated += OnActivated;
        ClosingBehavior = WindowClosingBehavior.OwnerWindowOnly;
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
        if (RejectDragWhileHeld(args) || !args.DataTransfer.Contains(DataFormat.File))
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
        if (RejectDragWhileHeld(args) || !args.DataTransfer.Contains(DataFormat.File))
        {
            return;
        }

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
        ApplyUiFontOptions();
        ApplyEditorOptions();
        var initialization = _viewModel.InitializeAsync(Program.StartupArgs);
        _ = KeepStartupArgumentsUntilInitializedAsync(initialization);
        _ = EnableTabMotionAfterAsync(initialization);
        while (_pendingForwardedArguments.TryDequeue(out var arguments))
        {
            StartForwardedOpen(arguments);
        }

        if (_options.CheckUpdatesOnStartup)
        {
            _ = UpdateService.CheckAsync(this, manually: false);
        }

        RequestContentFocus();
    }

    private void OnActivated(object? sender, EventArgs args)
    {
        _fileChangeMonitor.CheckForChanges();
        UpdateBackdropLayers();
    }

    private void OnExternalFileChanged(object? sender, ExternalFileChangedEventArgs args)
        => Dispatcher.UIThread.Post(() => _ = ProcessExternalFileChangeAsync(args));

    private async Task ProcessExternalFileChangeAsync(ExternalFileChangedEventArgs change)
    {
        await WaitUntilOutsideChangesAreAllowedAsync();
        if (await _viewModel.ProcessExternalFileChangeAsync(change.FullPath))
        {
            _fileChangeMonitor.Acknowledge(change);
        }
    }

    private void OnClosed(object? sender, EventArgs args)
    {
        _tabMotion?.Disable();
        _viewModel.AbandonWaitingShellOperations();
        _viewModel.DisposeFolderTree();
        _fileChangeMonitor.FileChanged -= OnExternalFileChanged;
        _fileChangeMonitor.Dispose();
    }

    internal void OpenForwardedArguments(IReadOnlyList<string> arguments)
    {
        if (!_opened)
        {
            _pendingForwardedArguments.Enqueue(arguments);
            return;
        }

        StartForwardedOpen(arguments);
    }

    internal void ReceiveForwardedArguments(IReadOnlyList<string> arguments)
    {
        _forwardedInbox.Enqueue(arguments);
        Dispatcher.UIThread.Post(DrainForwardedInbox);
    }

    private void DrainForwardedInbox()
    {
        while (_forwardedInbox.TryDequeue(out var arguments))
        {
            OpenForwardedArguments(arguments);
        }
    }

    private async Task KeepStartupArgumentsUntilInitializedAsync(Task initialization)
    {
        IReadOnlyList<string> arguments = Program.StartupArgs
            .Where(argument => argument.Length > 0 && !argument.StartsWith('-'))
            .Select(argument => Path.IsPathFullyQualified(argument)
                ? argument
                : Path.Combine(Environment.CurrentDirectory, argument))
            .ToArray();
        _openingArguments.Add(arguments);
        await initialization.ConfigureAwait(
            ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        _openingArguments.Remove(arguments);
    }

    private void StartForwardedOpen(IReadOnlyList<string> arguments)
    {
        _openingArguments.Add(arguments);
        _forwardedOpen = Task.WhenAll(_forwardedOpen, OpenForwardedArgumentsAndActivateAsync(arguments));
    }

    private async Task OpenForwardedArgumentsAndActivateAsync(IReadOnlyList<string> arguments)
    {
        try
        {
            await WaitUntilOutsideChangesAreAllowedAsync();
            await _viewModel.OpenForwardedPathsAsync(arguments);
        }
        finally
        {
            _openingArguments.Remove(arguments);
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        (OwnedWindows.LastOrDefault() ?? this).Activate();
    }

    private void ApplyEditorOptions()
    {
        KeepView();

        _editor.ShowLineNumbers = _options.ShowLineNumbers;
        _editor.WordWrap = _options.WordWrap;
        _editor.Options.InheritWordWrapIndentation = _options.InheritWordWrapIndentation;
        _editor.Options.HighlightCurrentLine = _options.HighlightCurrentLine;
        _editor.Options.ShowColumnRulers = _options.ShowColumnRuler;
        _editor.Options.ColumnRulerPositions = [_options.ColumnRulerPosition];
        _editor.Options.LineHeightFactor = _options.LineHeightFactor;

        _editor.Options.ShowSpaces = _options.ShowSpaces;
        _editor.Options.ShowTabs = _options.ShowTabs;
        _editor.Options.ShowEndOfLine = _options.ShowEndOfLine;
        _editor.Options.ShowBoxForControlCharacters = _options.ShowControlCharacters;
        _fullWidthSpaceHider.IsEnabled = !_options.ShowFullWidthSpaces;
        _editor.TextArea.TextView.Redraw();

        _editor.Options.IndentationSize = _options.IndentationSize;
        _editor.Options.ConvertTabsToSpaces = _options.ConvertTabsToSpaces;
        _editor.Options.AcceptsTab = _options.AcceptsTab;
        _editor.Options.EnableRectangularSelection = _options.EnableRectangularSelection;
        _editor.Options.EnableVirtualSpace = _options.EnableVirtualSpace;
        _editor.Options.EnableTextDragDrop = _options.EnableTextDragDrop;
        DragDrop.SetAllowDrop(_editor.TextArea, true);
        _editor.Options.CutCopyWholeLine = _options.CutCopyWholeLine;
        _editor.Options.AllowScrollBelowDocument = _options.AllowScrollBelowDocument;
        _editor.Options.AllowToggleOverstrikeMode = _options.AllowToggleOverstrikeMode;
        _editor.Options.HideCursorWhileTyping = _options.HideCursorWhileTyping;
        _editor.Options.EnableHyperlinks = _options.EnableHyperlinks;
        _editor.Options.EnableEmailHyperlinks = _options.EnableHyperlinks;

        _editor.FontFamily = new FontFamily(EditorFontFamily.ToAvalonia(_options.EditorFontFamily));
        _editor.FontSize = _options.EditorFontSize;

        ApplySyntaxHighlighting();
        ApplyCurrentLineColors();
    }

    private void ApplyCurrentLineColors()
    {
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

        if (args.PropertyName is nameof(AppOptionsViewModel.UiFontFamily) or nameof(AppOptionsViewModel.UiFontSize))
        {
            ApplyUiFontOptions();
            return;
        }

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

    private void ApplyBackdrop()
    {
        WindowBackdrop.SetTransparencyHint(this, _options.UseAcrylic);
        UpdateBackdropLayers();
    }

    private void UpdateBackdropLayers()
        => WindowBackdrop.UpdateLayers(this, _options.UseAcrylic && !AcrylicAvailability.IsBlockedByOs());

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
            settings.WindowWidth = Width;
            settings.WindowHeight = Height;
            settings.WindowX = Position.X;
            settings.WindowY = Position.Y;
        }
    }

    private void BindSelectedDocument()
    {
        if (_boundDocument is { } leaving)
        {
            _ = leaving.RectangleLines;
            KeepPlace();
            leaving.PropertyChanged -= OnBoundDocumentPropertyChanged;
            leaving.Bookmarks.Changed -= OnBookmarksChanged;
            leaving.RevealRequested -= QueueViewUpdate;
            leaving.SelectionPlaced -= ShowSelection;
            leaving.Leaving -= OnBoundDocumentLeaving;
            leaving.EditorDocument.UpdateFinished -= OnBoundTextUpdated;
        }

        _boundDocument = _viewModel.SelectedDocument;
        _shownPlace = null;
        _hasMoved = true;
        var syncing = _syncingCaret;
        _syncingCaret = true;
        try
        {
            if (_boundDocument is null)
            {
                _editor.Document = new TextDocument();
                return;
            }

            _editor.Document = _boundDocument.EditorDocument;
            ApplySyntaxHighlighting();
            InvalidateBookmarks();
            ShowSelection();
            _boundDocument.PropertyChanged += OnBoundDocumentPropertyChanged;
            _boundDocument.Bookmarks.Changed += OnBookmarksChanged;
            _boundDocument.RevealRequested += QueueViewUpdate;
            _boundDocument.SelectionPlaced += ShowSelection;
            _boundDocument.Leaving += OnBoundDocumentLeaving;
            _boundDocument.EditorDocument.UpdateFinished += OnBoundTextUpdated;
            QueueViewUpdate();
        }
        finally
        {
            _syncingCaret = syncing;
        }
    }

    private void RevealOnClick(string listName, Func<int?> selectedLine)
    {
        var list = this.FindControl<ListBox>(listName)!;
        list.Tapped += (_, args) => Reveal(args.Source);
        list.DoubleTapped += (_, args) => Reveal(args.Source);
        list.AddHandler(PointerPressedEvent, (_, args) =>
            args.Handled = args.GetCurrentPoint(list).Properties.IsRightButtonPressed
                || ItemAt(args.Source) is not null,
            RoutingStrategies.Tunnel);
        RestoreFocusAfterItemsChange(list);

        static ListBoxItem? ItemAt(object? source)
            => (source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);

        void Reveal(object? source)
        {
            if (ItemAt(source) is not { } item)
            {
                return;
            }

            list.SelectedIndex = list.IndexFromContainer(item);
            item.Focus();
            if (selectedLine() is { } line)
            {
                _viewModel.SelectedDocument?.GoToLine(line);
            }
        }
    }

    private void RestoreFocusAfterItemsChange(ListBox list)
    {
        var focusedIndex = -1;
        list.AddHandler(GotFocusEvent, (_, args) =>
            focusedIndex = (args.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { } item
                ? list.IndexFromContainer(item)
                : -1);
        AddHandler(GotFocusEvent, (_, args) =>
        {
            if (args.Source is not Visual visual || !(ReferenceEquals(visual, list) || list.IsVisualAncestorOf(visual)))
            {
                focusedIndex = -1;
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        list.Items.CollectionChanged += (_, _) =>
        {
            if (focusedIndex >= 0)
            {
                Dispatcher.UIThread.Post(Restore, DispatcherPriority.Background);
            }
        };

        void Restore()
        {
            if (focusedIndex < 0 || OwnedWindows.Count > 0 || _viewModel.IsCommandPaletteOpen
                || CanTakeFocus(FocusManager?.GetFocusedElement()))
            {
                return;
            }

            UpdateLayout();
            if (list.IsEffectivelyVisible
                && list.ContainerFromIndex(Math.Min(focusedIndex, list.ItemCount - 1)) is { } item)
            {
                item.Focus();
            }
            else
            {
                FocusSelectedContent();
            }
        }
    }

    private ScrollViewer? GrepResultScrollViewer()
        => this.FindControl<ListBox>("GrepResultList")?.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

    private void OnViewModelPropertyChanging(object? sender, PropertyChangingEventArgs args)
    {
        if (args.PropertyName != nameof(MainWindowViewModel.SelectedTab)
            || _viewModel.SelectedGrep is not { } grep
            || ReferenceEquals(grep, _grepScrollRestoreTarget)
            || GrepResultScrollViewer() is not { } viewer)
        {
            return;
        }

        _grepScrollMemos.AddOrUpdate(grep, new StrongBox<Vector>(viewer.Offset));
    }

    private void ScheduleGrepScrollRestore()
    {
        var grep = _viewModel.SelectedGrep;
        _grepScrollRestoreTarget = null;
        if (grep is null || !_grepScrollMemos.TryGetValue(grep, out var memo))
        {
            return;
        }

        _grepScrollRestoreTarget = grep;
        Dispatcher.UIThread.Post(
            () =>
            {
                if (!ReferenceEquals(_grepScrollRestoreTarget, grep) || !ReferenceEquals(_viewModel.SelectedGrep, grep))
                {
                    return;
                }

                _grepScrollRestoreTarget = null;
                this.FindControl<ListBox>("GrepResultList")?.UpdateLayout();
                if (GrepResultScrollViewer() is { } viewer)
                {
                    viewer.Offset = memo.Value;
                }
            },
            DispatcherPriority.Background);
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
        BindSelectedPdf();
        ScheduleGrepScrollRestore();
        WatchContentChanges();
        if (_openingFolderNodeCount == 0)
        {
            RequestContentFocus();
        }

        if (_viewModel.IsPdfSelected)
        {
            Dispatcher.UIThread.Post(SyncPdfScroll, DispatcherPriority.Loaded);
        }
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

    private void OnEditorCaretPositionChanged(object? sender, EventArgs args)
    {
        _bracketHighlighter.InvalidatePairHighlight();
        if (_syncingCaret || _boundDocument is not { IsCarrying: false })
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

    private void InvalidateBookmarks()
        => _editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);

    private void OnEditorSelectionChanged(object? sender, EventArgs args)
    {
        if (_syncingCaret || _boundDocument is not { IsCarrying: false })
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

    private void OnBoundTextUpdated(object? sender, EventArgs args)
        => OnEditorSelectionChanged(sender, args);

    private void PushSelectionToDocument()
    {
        if (_boundDocument is null)
        {
            return;
        }

        _boundDocument.CaretIndex = _editor.CaretOffset;
        _boundDocument.SelectionStart = _editor.SelectionStart;
        _boundDocument.SelectionLength = _editor.SelectionLength;
        if (_editor.TextArea.Selection is RectangleSelection rectangle)
        {
            var document = _boundDocument;
            document.SetRectangleSelection(
                () => ReferenceEquals(_boundDocument, document)
                    && _editor.TextArea.Selection is RectangleSelection current
                        ? [.. current.Segments.Select(ToRectangleLine)]
                        : null);
        }
        else
        {
            _boundDocument.SetRectangleSelection(null);
        }
    }

    private RectangleLine ToRectangleLine(SelectionSegment segment)
    {
        var line = _editor.Document.GetLineByOffset(segment.StartOffset);
        var padding = segment.Length == 0 && segment.StartOffset == line.EndOffset
            ? Math.Max(0, segment.StartVisualColumn
                - _editor.TextArea.TextView.GetOrConstructVisualLine(line).VisualLength)
            : 0;
        return new RectangleLine(segment.StartOffset, segment.Length, padding);
    }

    private void OnBoundDocumentPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_syncingCaret || _boundDocument is { IsCarrying: true })
        {
            return;
        }

        if (args.PropertyName == nameof(DocumentViewModel.CaretIndex))
        {
            RestoreCaretFromDocument();
        }
        else if (args.PropertyName is nameof(DocumentViewModel.SelectionStart)
                 or nameof(DocumentViewModel.SelectionLength))
        {
            RestoreSelectionFromDocument();
        }
        else if (args.PropertyName == nameof(DocumentViewModel.FilePath))
        {
            ApplySyntaxHighlighting();
        }
    }

    private void RestoreSelectionFromDocument()
    {
        if (_boundDocument is null)
        {
            return;
        }

        var syncing = _syncingCaret;
        _syncingCaret = true;
        try
        {
            var length = _boundDocument.EditorDocument.TextLength;
            var start = Math.Clamp(_boundDocument.SelectionStart, 0, length);
            var selected = Math.Clamp(_boundDocument.SelectionLength, 0, length - start);
            var caret = Math.Clamp(_boundDocument.CaretIndex, 0, length);
            _editor.Select(start, selected);
            if (selected > 0 && caret >= start && caret <= start + selected)
            {
                if (caret == start)
                {
                    _editor.TextArea.Selection = Selection.Create(_editor.TextArea, start + selected, start);
                }

                _editor.CaretOffset = caret;
            }
        }
        finally
        {
            _syncingCaret = syncing;
        }
    }

    private void RestoreCaretFromDocument()
    {
        if (_boundDocument is null)
        {
            return;
        }

        var syncing = _syncingCaret;
        _syncingCaret = true;
        try
        {
            var caret = Math.Clamp(_boundDocument.CaretIndex, 0, _boundDocument.EditorDocument.TextLength);
            var start = _boundDocument.SelectionStart;
            var selected = _boundDocument.SelectionLength;
            if (selected > 0
                && caret == start
                && _editor.SelectionStart == start
                && _editor.SelectionLength == selected
                && _editor.TextArea.Selection is not RectangleSelection)
            {
                _editor.TextArea.Selection = Selection.Create(_editor.TextArea, start + selected, start);
            }

            _editor.CaretOffset = caret;
        }
        finally
        {
            _syncingCaret = syncing;
        }
    }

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

    private static Control? CreateCategoryIcon(string category)
    {
        var glyph = EditorCommandCatalog.CategoryIcons
            .FirstOrDefault(icon => icon.Category == category)?.Glyph;
        return glyph is null
            ? null
            : new TextBlock { Text = glyph, FontFamily = new FontFamily("fonts:Fumilume#FluentSystemIcons-Regular"), FontSize = 14 };
    }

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
        _paletteReturnFocus = FocusManager?.GetFocusedElement();
        Dispatcher.UIThread.Post(() =>
        {
            input?.Focus();
            input?.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void CommandPaletteScrim_PointerPressed(object? sender, PointerPressedEventArgs args)
    {
        if (ReferenceEquals(args.Source, sender))
        {
            DismissCommandPalette(runSelected: false);
            args.Handled = true;
        }
    }

    private void CommandPaletteList_DoubleTapped(object? sender, TappedEventArgs args)
    {
        DismissCommandPalette(runSelected: true);
        args.Handled = true;
    }

    private void DismissCommandPalette(bool runSelected)
    {
        if (runSelected)
        {
            _viewModel.RunSelectedPaletteCommandCommand.Execute(null);
        }
        else
        {
            _viewModel.CloseCommandPaletteCommand.Execute(null);
        }

        if (_viewModel.IsCommandPaletteOpen)
        {
            return;
        }

        var previous = _paletteReturnFocus;
        _paletteReturnFocus = null;
        if (runSelected && (OwnedWindows.Count > 0 || CanTakeFocus(FocusManager?.GetFocusedElement())))
        {
            return;
        }

        if (CanTakeFocus(previous) && !ReferenceEquals(previous, this.FindControl<Button>("CommandPaletteButton")))
        {
            previous!.Focus();
        }
        else
        {
            FocusSelectedContent();
        }
    }

    private static bool CanTakeFocus(IInputElement? element)
        => element is Control control
            && TopLevel.GetTopLevel(control) is not null
            && control.IsEffectivelyVisible
            && control.IsEffectivelyEnabled;

    private void FocusSelectedContent()
    {
        if (_viewModel.SelectedDocument is { } document)
        {
            if (document.IsCsvPreview)
            {
                this.GetVisualDescendants().OfType<CsvPreview>().FirstOrDefault()?.Focus();
            }
            else if (document.IsMarkdownPreview)
            {
                this.GetVisualDescendants().OfType<MarkdownPreview>().FirstOrDefault()?.Focus();
            }
            else
            {
                _editor.TextArea.Focus();
            }
        }
        else if (_viewModel.IsPdfSelected)
        {
            this.FindControl<ScrollViewer>("PdfScrollViewer")?.Focus();
        }
        else if (_viewModel.IsGrepSelected && this.FindControl<ListBox>("GrepResultList") is { } results)
        {
            var item = results.ContainerFromIndex(Math.Max(0, results.SelectedIndex));
            results.Focusable = true;
            ((Control?)item ?? results).Focus();
        }
        else if (_viewModel.IsSettingsSelected)
        {
            FocusSettingsSearch();
        }
    }

    private void RequestContentFocus()
        => Dispatcher.UIThread.Post(
            () =>
            {
                if (!IsFocusInUseElsewhere())
                {
                    UpdateLayout();
                    FocusSelectedContent();
                }
            },
            DispatcherPriority.Background);

    private void RequestContentFocusIfLost()
        => Dispatcher.UIThread.Post(
            () =>
            {
                if (!_viewModel.IsCommandPaletteOpen && OwnedWindows.Count == 0
                    && !CanTakeFocus(FocusManager?.GetFocusedElement()))
                {
                    UpdateLayout();
                    FocusSelectedContent();
                }
            },
            DispatcherPriority.Background);

    private bool IsFocusInUseElsewhere()
    {
        if (_viewModel.IsCommandPaletteOpen || OwnedWindows.Count > 0)
        {
            return true;
        }

        var focused = FocusManager?.GetFocusedElement();
        if (!CanTakeFocus(focused) || focused is not Visual visual)
        {
            return false;
        }

        return focused is TextBox
            || this.FindControl<Grid>("SidebarRoot")?.IsVisualAncestorOf(visual) == true
            || (_navigatingTabsByKeyboard && this.FindControl<ListBox>("TabList")?.IsVisualAncestorOf(visual) == true);
    }

    private GrepResultTabViewModel? _watchedSearch;
    private DocumentViewModel? _watchedPreview;

    private void WatchContentChanges()
    {
        if (_watchedSearch is not null)
        {
            _watchedSearch.PropertyChanged -= OnContentChanged;
        }

        if (_watchedPreview is not null)
        {
            _watchedPreview.PropertyChanged -= OnContentChanged;
        }

        _watchedSearch = _viewModel.SelectedGrep;
        _watchedPreview = _viewModel.SelectedDocument;
        if (_watchedSearch is not null)
        {
            _watchedSearch.PropertyChanged += OnContentChanged;
        }

        if (_watchedPreview is not null)
        {
            _watchedPreview.PropertyChanged += OnContentChanged;
        }
    }

    private void OnContentChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(GrepResultTabViewModel.IsSearching))
        {
            RequestContentFocusIfLost();
        }
        else if (args.PropertyName is nameof(DocumentViewModel.IsCsvPreview) or nameof(DocumentViewModel.IsMarkdownPreview))
        {
            RequestContentFocus();
            QueueViewUpdate();
        }
    }

    private void FocusSettingsSearch()
    {
        if (_settingsView is not { } view)
        {
            return;
        }

        if (view.IsLoaded)
        {
            view.FindControl<TextBox>("SettingsSearchBox")?.Focus();
            return;
        }

        view.Loaded += FocusOnce;

        void FocusOnce(object? sender, RoutedEventArgs args)
        {
            view.Loaded -= FocusOnce;
            if (_viewModel.IsSettingsSelected && !_viewModel.IsCommandPaletteOpen)
            {
                view.FindControl<TextBox>("SettingsSearchBox")?.Focus();
            }
        }
    }

    private void CommandPalette_KeyDown(object? sender, KeyEventArgs args)
    {
        switch (args.Key)
        {
            case Key.Escape:
                DismissCommandPalette(runSelected: false);
                args.Handled = true;
                break;
            case Key.Enter:
                DismissCommandPalette(runSelected: true);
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

    private void SearchPanel_TemplateApplied(object? sender, TemplateAppliedEventArgs args)
    {
        var close = _searchPanel.GetVisualDescendants().OfType<Button>()
            .Single(button => ReferenceEquals(button.Command, SearchCommands.CloseSearchPanel));
        Avalonia.Automation.AutomationProperties.SetAutomationId(close, "CloseSearchPanelButton");
        close.Command = new RelayCommand(_searchPanel.Close);
    }

    private void OpenSearch(bool replace)
    {
        ShowEditorForSearch();
        if (_searchPanel.IsOpened)
        {
            _searchPanel.Close();
        }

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
        _viewModel.StopMacro();
        if (!IsVisible || _closeConfirmed || _closeCheckInProgress)
        {
            return false;
        }

        _closeCheckInProgress = true;
        try
        {
            return await ConfirmAndPersistForCloseAsync(requireSuccessfulSave: true, commit: HoldInputForRestart);
        }
        finally
        {
            _closeCheckInProgress = false;
            SetSystemShutdownBlock(false);
        }
    }

    internal bool IsClosingInProgress => _closeCheckInProgress || _closeConfirmed;

    private async Task<bool> ConfirmAndPersistForCloseAsync(bool requireSuccessfulSave, Action commit)
    {
        var confirmation = new MainWindowViewModel.CloseConfirmation();
        var waited = new System.Diagnostics.Stopwatch();
        while (true)
        {
            if (!await _viewModel.CanCloseAsync(confirmation))
            {
                return false;
            }

            SaveWindowBounds();
            if (!await PersistWithForwardingStoppedAsync(requireSuccessfulSave, waited, confirmation))
            {
                return false;
            }

            if (_viewModel.IsCovered(confirmation))
            {
                commit();
                return true;
            }

            ForwardingReceiver?.ResumeAccepting();
        }
    }

    internal SingleInstanceCoordinator? ForwardingReceiver { get; set; } = Program.SingleInstance;

    internal Func<Task>? StoppingForwarding { get; set; }

    internal TimeSpan OpenBeforeCloseLimit { get; set; } = TimeSpan.FromSeconds(3);

    private async Task<bool> PersistWithForwardingStoppedAsync(
        bool requireSuccessfulSave,
        System.Diagnostics.Stopwatch waited,
        MainWindowViewModel.CloseConfirmation confirmation)
    {
        waited.Start();
        var receiver = ForwardingReceiver;
        if (receiver is not null)
        {
            await receiver.StopAcceptingAsync();
        }

        if (StoppingForwarding is { } stopping)
        {
            await stopping();
        }

        var persisted = false;
        try
        {
            var remaining = (_options.RestoreSession ? OpenBeforeCloseLimit : TimeSpan.Zero) - waited.Elapsed;
            var deadline = Task.Delay(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);
            Task drained;
            bool finished;
            do
            {
                DrainForwardedInbox();
                drained = _forwardedOpen;
                var opening = Task.WhenAll(_viewModel.WaitForInitializationAsync(), drained);
                finished = opening.IsCompleted || await Task.WhenAny(opening, deadline) == opening;
                persisted = await _viewModel.PersistSessionStateAsync(
                    requireSuccessfulSave, finished ? null : UnopenedForwardedPaths(), confirmation);
            }
            while (persisted && finished
                && (!_forwardedInbox.IsEmpty || !ReferenceEquals(drained, _forwardedOpen)));
        }
        finally
        {
            waited.Stop();
            if (!persisted)
            {
                receiver?.ResumeAccepting();
            }
        }

        return persisted;
    }

    private void HoldInputForRestart()
    {
        _viewModel.StopMacro();
        HoldInput();
    }

    internal void AbandonUpdateRestart()
    {
        if (_heldInput is null)
        {
            return;
        }

        ForwardingReceiver?.ResumeAccepting();
        ReleaseInput();
    }

    internal void KeepUnopenedFilesForRestart()
    {
        if (UnopenedForwardedPaths() is { Length: > 0 })
        {
            PersistForShutdown();
        }
    }

    private string[] UnopenedForwardedPaths()
        => [.. _openingArguments
            .Concat(_pendingForwardedArguments)
            .Concat(_forwardedInbox)
            .SelectMany(arguments => arguments)];

    private bool PersistForShutdown()
    {
        var persisted = _viewModel.PersistSessionStateForShutdown(UnopenedForwardedPaths());
        if (!persisted)
        {
            AppLogger.For<MainWindow>().Warn("システム終了時にセッションを保存できませんでした。");
        }

        return persisted;
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs args)
    {
        _tabMotion?.FinishAll();
        _viewModel.StopMacro();
        if (_closeConfirmed)
        {
            return;
        }

        var systemEnd = RequiresSynchronousShutdownPersistence(args.CloseReason);
        if (systemEnd && !WouldLoseContentOnSystemShutdown())
        {
            SaveWindowBounds();
            var receiver = ForwardingReceiver;
            receiver?.StopAccepting();
            if (PersistForShutdown() || !_viewModel.HoldsUnstoredContent)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (IsVisible)
                    {
                        receiver?.ResumeAccepting();
                    }
                });
                return;
            }

            receiver?.ResumeAccepting();
        }

        args.Cancel = true;
        if (systemEnd)
        {
            SetSystemShutdownBlock(true);
            BringToUserForShutdownConfirmation();
        }

        if (_closeCheckInProgress)
        {
            return;
        }

        _closeCheckInProgress = true;
        try
        {
            if (!systemEnd && _options.ConfirmOnExit &&
                !await _viewModel.ConfirmExitAsync())
            {
                return;
            }

            await ConfirmAndPersistForCloseAsync(
                requireSuccessfulSave: false,
                commit: () =>
                {
                    SetSystemShutdownBlock(false);
                    _closeConfirmed = true;
                    Close();
                });
        }
        finally
        {
            _closeCheckInProgress = false;
            SetSystemShutdownBlock(false);
        }
    }

    internal static bool RequiresSynchronousShutdownPersistence(WindowCloseReason reason)
        => reason == WindowCloseReason.OSShutdown
            || reason == WindowCloseReason.ApplicationShutdown && OperatingSystem.IsWindows();

    private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs args)
    {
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
