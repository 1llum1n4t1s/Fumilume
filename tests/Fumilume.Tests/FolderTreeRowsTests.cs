using Fumilume.Services;
using Fumilume.ViewModels;

namespace Fumilume.Tests;

public sealed class FolderTreeRowsTests
{
    private sealed class Model
    {
        public FolderTreeRows Rows { get; } = new();

        public FolderTreeNode Create(FolderTreeEntry entry, FolderTreeNode? parent)
            => new(entry, parent, Rows.OnExpansionChanged);
    }

    [Fact]
    public void RowsFollowTheTreeThroughRandomChanges()
    {
        for (var seed = 0; seed < 40; seed++)
        {
            var random = new Random(seed);
            var model = new Model();
            for (var step = 0; step < 200; step++)
            {
                var folders = All(model.Rows.Roots).Where(node => node.CanExpand).ToArray();
                var operation = random.Next(12);
                if (folders.Length == 0 || operation == 0)
                {
                    model.Rows.Reset();
                    model.Rows.AddRoot(model.Create(new($"r{step}", $"r{step}", true, false), null));
                }
                else if (operation == 1)
                {
                    model.Rows.Merge(null, Entries(random, "", model.Rows.Roots), model.Create);
                }
                else
                {
                    var folder = folders[random.Next(folders.Length)];
                    if (operation < 6) folder.IsExpanded = !folder.IsExpanded;
                    else model.Rows.Merge(folder, Entries(random, folder.FullPath, folder.Children), model.Create);
                }

                var expected = Visible(model.Rows.Roots).ToArray();
                Assert.True(expected.SequenceEqual(model.Rows), $"seed={seed} step={step} operation={operation}");
            }
        }
    }

    [Fact]
    public void OneRemovalOrInsertionRaisesOneNotificationAndKeepsTheOtherNodes()
    {
        var model = new Model();
        var root = model.Create(new("root", "root", true, false), null);
        model.Rows.AddRoot(root);
        root.IsExpanded = true;
        var entries = Enumerable.Range(0, 100)
            .Select(index => new FolderTreeEntry($"root/{index:D3}", $"{index:D3}", false, false)).ToArray();
        var original = model.Rows.Merge(root, entries, model.Create);
        var notifications = 0;
        model.Rows.CollectionChanged += (_, _) => notifications++;

        var removed = model.Rows.Merge(root, entries[1..], model.Create);
        Assert.Equal(1, notifications);
        Assert.True(original[1..].SequenceEqual(removed));

        var added = model.Rows.Merge(root, entries, model.Create);
        Assert.Equal(2, notifications);
        Assert.True(original[1..].SequenceEqual(added[1..]));
        Assert.True(Visible(model.Rows.Roots).SequenceEqual(model.Rows));
    }

    [Fact]
    public void AnExpandedFolderLeavesAndArrivesWithItsDescendants()
    {
        var model = new Model();
        var root = model.Create(new("root", "root", true, false), null);
        model.Rows.AddRoot(root);
        root.IsExpanded = true;
        FolderTreeEntry[] entries = [new("root/a", "a", true, false), new("root/c", "c", false, false)];
        var folder = model.Rows.Merge(root, entries, model.Create)[0];
        folder.IsExpanded = true;
        model.Rows.Merge(folder, [new("root/a/x", "x", false, false)], model.Create);

        model.Rows.Merge(root, [entries[0], new("root/b", "b", false, false), entries[1]], model.Create);
        Assert.Equal(["root", "a", "x", "b", "c"], model.Rows.Select(node => node.Name));

        model.Rows.Merge(root, entries[1..], model.Create);
        Assert.Equal(["root", "c"], model.Rows.Select(node => node.Name));
    }

    private static FolderTreeEntry[] Entries(Random random, string parent, IEnumerable<FolderTreeNode> current)
    {
        var entries = current.Where(node => !node.IsPlaceholder && random.Next(5) != 0)
            .Select(node => new FolderTreeEntry(node.FullPath, node.Name, node.IsDirectory, node.IsReparsePoint))
            .ToList();
        for (var count = random.Next(4); count > 0; count--)
        {
            var name = $"n{random.Next(12)}";
            var path = $"{parent}/{name}";
            if (entries.Any(entry => entry.FullPath == path)) continue;
            entries.Insert(random.Next(entries.Count + 1), new(path, name, random.Next(3) != 0, false));
        }

        if (entries.Count > 1 && random.Next(8) == 0)
        {
            (entries[0], entries[^1]) = (entries[^1], entries[0]);
        }

        return [.. entries];
    }

    private static IEnumerable<FolderTreeNode> All(IEnumerable<FolderTreeNode> nodes)
        => nodes.SelectMany(node => All(node.Children).Prepend(node));

    private static IEnumerable<FolderTreeNode> Visible(IEnumerable<FolderTreeNode> nodes)
        => nodes.SelectMany(node => node.CanExpand && node.IsExpanded
            ? Visible(node.Children).Prepend(node)
            : [node]);
}
