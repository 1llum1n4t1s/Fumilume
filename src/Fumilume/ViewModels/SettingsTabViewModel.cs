using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Reflection;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Fumilume.Services;

namespace Fumilume.ViewModels;

public sealed partial class SettingsTabViewModel : WorkspaceTabViewModel
{
    private readonly Func<string, string, Task> _showErrorAsync;

    private bool _suppressAssociationApply;

    public SettingsTabViewModel(
        AppOptionsViewModel options,
        ICommand checkForUpdatesCommand,
        Func<string, string, Task> showErrorAsync,
        Func<WorkspaceTabViewModel, Task> closeAsync)
        : base(closeAsync)
    {
        Options = options;
        CheckForUpdatesCommand = checkForUpdatesCommand;
        _showErrorAsync = showErrorAsync;

        int[] presets = [2, 4, 8];
        IndentationSizeOptions = presets.Contains(options.IndentationSize)
            ? presets
            : [.. presets.Append(options.IndentationSize).Order()];

        Associations =
        [
            .. FileAssociationService.SupportedTypes
                .Select(type => new FileAssociationItemViewModel(type.Extension, type.Description)),
        ];
        if (IsFileAssociationAvailable)
        {
            LoadAssociationStatus();
        }
        foreach (var item in Associations)
        {
            item.PropertyChanged += OnAssociationChanged;
        }
    }

    public AppOptionsViewModel Options { get; }

    public ICommand CheckForUpdatesCommand { get; }

    public ObservableCollection<FileAssociationItemViewModel> Associations { get; }

    public bool IsFileAssociationAvailable => OperatingSystem.IsWindows();

    public override string TabTitle => "設定";

    public override string TabTooltip => "アプリの設定";

    public override bool IsSettingsTab => true;

    public IReadOnlyList<ThemeModeOption> ThemeModeOptions { get; } =
    [
        new("システムに合わせる", "System"),
        new("ライト", "Light"),
        new("ダーク", "Dark"),
    ];

    public IReadOnlyList<int> IndentationSizeOptions { get; }

    public string AppVersion => Version;

    [RelayCommand]
    private void SelectAllAssociations() => SetAllAssociations(true);

    [RelayCommand]
    private void DeselectAllAssociations() => SetAllAssociations(false);

    private void SetAllAssociations(bool isAssociated)
    {
        if (!IsFileAssociationAvailable)
        {
            return;
        }

        _suppressAssociationApply = true;
        foreach (var item in Associations)
        {
            item.IsAssociated = isAssociated;
        }

        _suppressAssociationApply = false;
        ApplyAssociations();
    }

    private void LoadAssociationStatus()
    {
        var status = FileAssociationService.GetCurrentAssociationStatus();
        _suppressAssociationApply = true;
        foreach (var item in Associations)
        {
            item.IsAssociated = status.GetValueOrDefault(item.Extension);
        }

        _suppressAssociationApply = false;
    }

    private void OnAssociationChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(FileAssociationItemViewModel.IsAssociated) &&
            !_suppressAssociationApply)
        {
            ApplyAssociations();
        }
    }

    private void ApplyAssociations()
    {
        if (!IsFileAssociationAvailable)
        {
            return;
        }

        var failures = FileAssociationService.ApplyAssociations(
            Associations.Where(item => item.IsAssociated).Select(item => item.Extension));
        if (failures.Count == 0)
        {
            return;
        }

        LoadAssociationStatus();
        _ = _showErrorAsync(
            "ファイルの関連付けを変更できません",
            $"次の拡張子を変更できませんでした。\n\n{string.Join(", ", failures)}");
    }

    private static readonly string Version = ReadInformationalVersion();

    private static string ReadInformationalVersion()
    {
        var assembly = typeof(SettingsTabViewModel).Assembly;
        var informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        if (string.IsNullOrWhiteSpace(informational))
        {
            return assembly.GetName().Version?.ToString(3) ?? "不明";
        }

        var plus = informational.IndexOf('+');
        return plus < 0 ? informational : informational[..plus];
    }
}

public sealed record ThemeModeOption(string DisplayName, string Value);
