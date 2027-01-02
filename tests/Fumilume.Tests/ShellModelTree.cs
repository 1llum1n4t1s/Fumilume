using Fumilume.Services;

namespace Fumilume.Tests;

internal sealed record ModelCopy(string Path, bool IsCut);

internal sealed class ModelReference(string path, bool guardsContent)
{
    public bool GuardsContent { get; } = guardsContent;

    public string? Path { get; set; } = path;
}

internal sealed class ModelTree
{
    private readonly List<ModelReference> _references = [];
    private readonly List<Action> _operations = [];
    private int _created;

    public ModelTree(string root)
    {
        Directories = [.. Directory.GetDirectories(root, "*", SearchOption.AllDirectories)];
        Directories.Add(root);
        Files = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.ReadAllText);
        Root = root;
    }

    private string Root { get; }

    public HashSet<string> Directories { get; }

    public Dictionary<string, string> Files { get; }

    public ModelReference Refer(string path, bool guardsContent = true)
    {
        var reference = new ModelReference(path, guardsContent);
        _references.Add(reference);
        return reference;
    }

    public void Run()
    {
        _operations.ForEach(operation => operation());
        Directories.Remove(Root);
    }

    public void Rename(ModelReference item) => _operations.Add(() =>
    {
        if (item.Path is not { } path || !Exists(path))
        {
            return;
        }

        var target = Path.Combine(Path.GetDirectoryName(path)!, "r" + Path.GetFileName(path));
        if (!Exists(target))
        {
            Move(path, target);
        }
    });

    public void Delete(ModelReference item) => _operations.Add(() =>
    {
        if (item.Path is not { } path || !Exists(path))
        {
            return;
        }

        foreach (var file in Files.Keys.Where(file => IsAtOrUnder(file, path)).ToArray())
        {
            Files.Remove(file);
        }

        Directories.RemoveWhere(directory => IsAtOrUnder(directory, path));
        _references.Where(reference => reference.Path is { } held && IsAtOrUnder(held, path)).ToList()
            .ForEach(reference => reference.Path = null);
    });

    public void Paste(ModelReference into, ModelReference from, bool move) => _operations.Add(() =>
    {
        if (into.Path is not { } folder || from.Path is not { } source || !Directories.Contains(folder))
        {
            return;
        }

        var inPlace = Path.GetDirectoryName(source) == folder;
        if (move && inPlace || IsAtOrUnder(folder, source) || !Exists(source))
        {
            return;
        }

        var isDirectory = Directories.Contains(source);
        var name = Path.GetFileName(source);
        var target = Path.Combine(folder, name);
        if (Exists(target))
        {
            if (!inPlace)
            {
                return;
            }

            for (var number = 1; Exists(target); number++)
            {
                target = Path.Combine(folder, FileNameRules.GetCopyName(name, number, isDirectory));
            }
        }

        if (move)
        {
            Move(source, target);
        }
        else
        {
            Copy(source, target);
            Arrive(source, target);
        }
    });

    public void Create(ModelReference into) => _operations.Add(() =>
    {
        if (into.Path is not { } folder || !Directories.Contains(folder))
        {
            return;
        }

        var target = Path.Combine(folder, $"made{_created++}.txt");
        if (!Exists(target))
        {
            Files[target] = string.Empty;
        }
    });

    private void Arrive(string source, string target)
    {
        foreach (var reference in _references)
        {
            if (reference.GuardsContent && reference.Path is { } held && IsAtOrUnder(target, held) && !IsAtOrUnder(source, held))
            {
                reference.Path = null;
            }
        }
    }

    private bool Exists(string path) => Files.ContainsKey(path) || Directories.Contains(path);

    private static bool IsAtOrUnder(string path, string folder)
        => path == folder || path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    private void Copy(string source, string target)
    {
        foreach (var file in Files.Keys.Where(file => IsAtOrUnder(file, source)).ToArray())
        {
            Files[target + file[source.Length..]] = Files[file];
        }

        foreach (var directory in Directories.Where(directory => IsAtOrUnder(directory, source)).ToArray())
        {
            Directories.Add(target + directory[source.Length..]);
        }
    }

    private void Move(string source, string target)
    {
        Copy(source, target);
        foreach (var file in Files.Keys.Where(file => IsAtOrUnder(file, source)).ToArray())
        {
            Files.Remove(file);
        }

        Directories.RemoveWhere(directory => IsAtOrUnder(directory, source));
        foreach (var reference in _references)
        {
            if (reference.Path is { } held && IsAtOrUnder(held, source))
            {
                reference.Path = null;
            }
        }

        Arrive(source, target);
    }
}
