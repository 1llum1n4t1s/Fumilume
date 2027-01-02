using System.Runtime.CompilerServices;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Fumilume.Views;

namespace Fumilume.Services;

public sealed class EditorDialogService(Window owner) : IEditorDialogService
{
    public Task CopyTextAsync(string text)
        => (owner.Clipboard ?? throw new InvalidOperationException("クリップボードを利用できません。"))
            .SetTextAsync(text);

    private static readonly FilePickerFileType SupportedFileType = new("対応ファイル")
    {
        Patterns = SupportedFileTypes.All
            .Select(type => $"*{type.Extension}")
            .ToArray(),
    };

    private static readonly FilePickerFileType EditableFileType = new("テキスト・Markdownファイル")
    {
        Patterns = SupportedFileTypes.All
            .Where(type => type.IsEditable)
            .Select(type => $"*{type.Extension}")
            .ToArray(),
    };

    private bool UseAcrylic
        => (owner.DataContext as ViewModels.MainWindowViewModel)?.Options.UseAcrylic ?? true;

    private sealed class DialogTurns
    {
        public Task Last { get; set; } = Task.CompletedTask;
    }

    private static readonly ConditionalWeakTable<Window, DialogTurns> Turns = [];

    private async Task<T> InDialogTurnAsync<T>(Func<Task<T>> show, T cancelled)
    {
        var turns = Turns.GetOrCreateValue(owner);
        var previous = turns.Last;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        turns.Last = done.Task;
        try
        {
            if (!previous.IsCompleted)
            {
                await previous;
            }

            return owner.IsVisible ? await show() : cancelled;
        }
        finally
        {
            done.SetResult();
        }
    }

    internal static bool AreDialogsIdle(Window owner)
        => Turns.GetOrCreateValue(owner).Last.IsCompleted;

    private Task ShowWhileOwnerIsOpenAsync(Window dialog)
        => InDialogTurnAsync(
            async () =>
            {
                await dialog.ShowDialog(owner);
                return true;
            },
            false);

    public Task<IReadOnlyList<string>> PickOpenPathsAsync()
        => InDialogTurnAsync<IReadOnlyList<string>>(ShowOpenPickerAsync, []);

    private async Task<IReadOnlyList<string>> ShowOpenPickerAsync()
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "ファイルを開く",
            AllowMultiple = true,
            FileTypeFilter = [FilePickerFileTypes.All, SupportedFileType],
        });

        return files
            .Select(file => file.TryGetLocalPath())
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Cast<string>()
            .ToArray();
    }

    public Task<string?> PickFolderPathAsync()
        => InDialogTurnAsync<string?>(ShowFolderPickerAsync, null);

    private async Task<string?> ShowFolderPickerAsync()
    {
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "フォルダを開く",
            AllowMultiple = false,
        });
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    internal Func<string, Task<string?>>? ChooseSavePath { get; set; }

    public Task<string?> PickSavePathAsync(string suggestedFileName)
        => InDialogTurnAsync<string?>(() => (ChooseSavePath ?? ShowSavePickerAsync)(suggestedFileName), null);

    private async Task<string?> ShowSavePickerAsync(string suggestedFileName)
    {
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = $"名前を付けて保存 - {suggestedFileName}",
            SuggestedFileName = suggestedFileName,
            DefaultExtension = "txt",
            FileTypeChoices = [EditableFileType, FilePickerFileTypes.All],
        });
        return file?.TryGetLocalPath();
    }

    public async Task<UnsavedDocumentDecision> ConfirmUnsavedAsync(string documentName)
        => await ConfirmUnsavedAsync(() => documentName, () => true) ?? UnsavedDocumentDecision.Cancel;

    public Task<UnsavedDocumentDecision?> ConfirmUnsavedAsync(Func<string> documentName, Func<bool> stillNeeded)
        => InDialogTurnAsync<UnsavedDocumentDecision?>(
            async () => stillNeeded() ? await ShowUnsavedAsync(documentName()) : null,
            UnsavedDocumentDecision.Cancel);

    private async Task<UnsavedDocumentDecision> ShowUnsavedAsync(string documentName)
    {
        var decision = UnsavedDocumentDecision.Cancel;
        var save = new Button { Content = "保存", IsDefault = true, MinWidth = 100 };
        var discard = new Button { Content = "保存しない", MinWidth = 104 };
        var cancel = new Button { Content = "キャンセル", IsCancel = true, MinWidth = 100 };
        var dialog = new AppDialogWindow(
            "変更の保存",
            UseAcrylic,
            CreateMessage($"{documentName} の変更を保存しますか？"),
            save,
            discard,
            cancel);

        save.Click += (_, _) =>
        {
            decision = UnsavedDocumentDecision.Save;
            dialog.Close();
        };
        discard.Click += (_, _) =>
        {
            decision = UnsavedDocumentDecision.Discard;
            dialog.Close();
        };
        cancel.Click += (_, _) => dialog.Close();

        await dialog.ShowDialog(owner);
        return decision;
    }

    public async Task ShowErrorAsync(string title, string message)
    {
        var close = new Button { Content = "閉じる", IsDefault = true, IsCancel = true, MinWidth = 100 };
        var dialog = new AppDialogWindow(title, UseAcrylic, CreateMessage(message), close);
        close.Click += (_, _) => dialog.Close();
        await ShowWhileOwnerIsOpenAsync(dialog);
    }

    public Task CheckForUpdatesAsync(bool manually)
        => UpdateService.CheckAsync(owner, manually);

    public Task<int?> PickLineNumberAsync(int currentLine, int maximumLine)
        => PickNumberAsync("指定行へ移動", "行番号", currentLine, maximumLine);

    public Task<int?> PickPageNumberAsync(int currentPage, int maximumPage)
        => PickNumberAsync("指定ページへ移動", "ページ番号", currentPage, maximumPage);

    private async Task<int?> PickNumberAsync(string title, string label, int current, int maximum)
    {
        var currentLine = current;
        var maximumLine = maximum;
        var input = new TextBox
        {
            Text = currentLine.ToString(System.Globalization.CultureInfo.CurrentCulture),
            Width = 140,
            HorizontalContentAlignment = HorizontalAlignment.Right,
        };
        AutomationProperties.SetName(input, label);
        var move = new Button { Content = "移動", IsDefault = true, MinWidth = 88 };
        var cancel = new Button { Content = "キャンセル", IsCancel = true, MinWidth = 88 };
        var dialog = new AppDialogWindow(
            title,
            UseAcrylic,
            new StackPanel
            {
                Spacing = 14,
                Children =
                {
                    CreateMessage($"{label}を入力してください（1～{maximumLine:N0}）"),
                    input,
                },
            },
            move,
            cancel)
        {
            Width = 380,
        };

        void UpdateMoveState()
            => move.IsEnabled = int.TryParse(input.Text, out var value) && value >= 1 && value <= maximumLine;

        int? selectedLine = null;
        input.TextChanged += (_, _) => UpdateMoveState();
        move.Click += (_, _) =>
        {
            if (int.TryParse(input.Text, out var value) && value >= 1 && value <= maximumLine)
            {
                selectedLine = value;
                dialog.Close();
            }
        };
        cancel.Click += (_, _) => dialog.Close();
        CloseOnEscapeAndSelectOnOpen(dialog, input);
        UpdateMoveState();

        await ShowWhileOwnerIsOpenAsync(dialog);
        return selectedLine;
    }

    public async Task<string?> PromptTextAsync(string title, string message, string initialText)
    {
        var input = new TextBox { Text = initialText, MinWidth = 300 };
        AutomationProperties.SetName(input, title);
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 88 };
        var cancel = new Button { Content = "キャンセル", IsCancel = true, MinWidth = 88 };
        var dialog = new AppDialogWindow(
            title,
            UseAcrylic,
            new StackPanel
            {
                Spacing = 14,
                Children = { CreateMessage(message), input },
            },
            ok,
            cancel)
        {
            Width = 440,
        };

        string? result = null;
        ok.Click += (_, _) =>
        {
            result = input.Text ?? string.Empty;
            dialog.Close();
        };
        cancel.Click += (_, _) => dialog.Close();
        CloseOnEscapeAndSelectOnOpen(dialog, input);

        await ShowWhileOwnerIsOpenAsync(dialog);
        return result;
    }

    public async Task<bool> ConfirmAsync(string title, string message)
        => await ConfirmAsync(title, message, () => true) == true;

    public Task<bool?> ConfirmAsync(string title, string message, Func<bool> stillNeeded)
        => InDialogTurnAsync<bool?>(
            async () => stillNeeded() ? await ShowConfirmationAsync(title, message) : null,
            false);

    private async Task<bool> ShowConfirmationAsync(string title, string message)
    {
        var yes = new Button { Content = "はい", IsDefault = true, MinWidth = 100 };
        var no = new Button { Content = "いいえ", IsCancel = true, MinWidth = 100 };
        var dialog = new AppDialogWindow(title, UseAcrylic, CreateMessage(message), yes, no)
        {
            Width = 440,
        };

        var accepted = false;
        yes.Click += (_, _) =>
        {
            accepted = true;
            dialog.Close();
        };
        no.Click += (_, _) => dialog.Close();

        await dialog.ShowDialog(owner);
        return accepted;
    }

    public async Task<bool> ConfirmDiscardUnseenAsync(int? count)
        => await ConfirmDiscardUnseenAsync(() => count, () => true) == true;

    public Task<bool?> ConfirmDiscardUnseenAsync(Func<int?> count, Func<bool> stillNeeded)
        => InDialogTurnAsync<bool?>(
            async () => stillNeeded() ? await ShowDiscardUnseenAsync(count()) : null,
            false);

    private async Task<bool> ShowDiscardUnseenAsync(int? count)
    {
        var discard = new Button { Content = "破棄して終了", MinWidth = 120 };
        var stay = new Button { Content = "終了をやめる", IsDefault = true, IsCancel = true, MinWidth = 120 };
        var remaining = count is { } known
            ? $"前回の書きかけが {known:N0} 件残っています。"
            : "前回の書きかけが残っています（件数は確認できません）。";
        const string guidance = "「設定」→「ファイル」の「前回開いていたタブを復元する」をオンにして起動し直すと"
            + "表示を試みますが、読み込めない場合があります。";
        var dialog = new AppDialogWindow(
            "前回の書きかけ",
            UseAcrylic,
            CreateMessage(
                $"{remaining}まだ画面に出していません。\n\n"
                + guidance),
            discard,
            stay)
        {
            Width = 440,
        };

        var accepted = false;
        discard.Click += (_, _) =>
        {
            accepted = true;
            dialog.Close();
        };
        stay.Click += (_, _) => dialog.Close();
        dialog.Opened += (_, _) => stay.Focus();

        await dialog.ShowDialog(owner);
        return accepted;
    }

    public async Task<GrepQuery?> PickGrepQueryAsync(GrepQuery initial)
    {
        var pattern = new TextBox { Text = initial.Pattern, PlaceholderText = "探す文字列" };
        var folder = new TextBox { Text = initial.Folder, PlaceholderText = @"例: C:\work" };
        var mask = new TextBox { Text = initial.FileMask, PlaceholderText = "*.txt;*.md" };
        var subfolders = new CheckBox { Content = "下のフォルダも探す", IsChecked = initial.IncludeSubfolders };
        var matchCase = new CheckBox { Content = "大文字と小文字を区別する", IsChecked = initial.MatchCase };
        var useRegex = new CheckBox { Content = "正規表現で探す", IsChecked = initial.UseRegex };
        var browse = new Button { Content = "参照…", MinWidth = 76 };
        AutomationProperties.SetName(pattern, "探す文字列");
        AutomationProperties.SetName(folder, "探すフォルダ");
        AutomationProperties.SetName(mask, "対象にするファイル");

        var search = new Button { Content = "検索", IsDefault = true, MinWidth = 88 };
        var cancel = new Button { Content = "キャンセル", IsCancel = true, MinWidth = 88 };
        var dialog = new AppDialogWindow(
            "フォルダから探す",
            UseAcrylic,
            new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    CreateFieldLabel("探す文字列"),
                    pattern,
                    CreateFieldLabel("探すフォルダ"),
                    new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                        Children = { folder, browse },
                    },
                    CreateFieldLabel("対象にするファイル（; で区切ります）"),
                    mask,
                    subfolders,
                    matchCase,
                    useRegex,
                },
            },
            search,
            cancel)
        {
            Width = 520,
        };

        Grid.SetColumn(browse, 1);
        browse.Margin = new Avalonia.Thickness(8, 0, 0, 0);
        browse.Click += async (_, _) =>
        {
            var picked = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "探すフォルダを選ぶ",
                AllowMultiple = false,
            });
            if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path)
            {
                folder.Text = path;
            }
        };

        void UpdateSearchState()
            => search.IsEnabled = !string.IsNullOrEmpty(pattern.Text) && !string.IsNullOrWhiteSpace(folder.Text);

        GrepQuery? result = null;
        pattern.TextChanged += (_, _) => UpdateSearchState();
        folder.TextChanged += (_, _) => UpdateSearchState();
        search.Click += (_, _) =>
        {
            if (string.IsNullOrEmpty(pattern.Text) || string.IsNullOrWhiteSpace(folder.Text))
            {
                return;
            }

            result = new GrepQuery(
                pattern.Text,
                folder.Text.Trim(),
                string.IsNullOrWhiteSpace(mask.Text) ? "*.*" : mask.Text.Trim(),
                subfolders.IsChecked == true,
                matchCase.IsChecked == true,
                useRegex.IsChecked == true);
            dialog.Close();
        };
        cancel.Click += (_, _) => dialog.Close();
        CloseOnEscapeAndSelectOnOpen(dialog, pattern);
        UpdateSearchState();

        await ShowWhileOwnerIsOpenAsync(dialog);
        return result;
    }

    private static void CloseOnEscapeAndSelectOnOpen(Window dialog, TextBox input)
    {
        dialog.AddHandler(
            InputElement.KeyDownEvent,
            (_, args) =>
            {
                if (args.Key == Key.Escape)
                {
                    args.Handled = true;
                    dialog.Close();
                }
            },
            RoutingStrategies.Tunnel);
        dialog.Opened += (_, _) =>
        {
            input.SelectAll();
            input.Focus();
        };
    }

    private static TextBlock CreateFieldLabel(string text)
        => new()
        {
            Text = text,
            FontSize = 12.5,
            Margin = new Avalonia.Thickness(0, 4, 0, 0),
        };

    private static TextBlock CreateMessage(string message)
        => new()
        {
            Text = message,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            FontSize = 14,
        };
}
