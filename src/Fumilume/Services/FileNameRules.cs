using System.Runtime.InteropServices;
using System.Text;

namespace Fumilume.Services;

public readonly record struct PathResolution(string FullPath, string? UnusableName);

public static partial class FileNameRules
{
    private const string WindowsInvalidChars = "\\/:*?\"<>|";

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static string Normalize(string input) => input.Trim();

    public static string? Validate(string input) => Validate(input, OperatingSystem.IsWindows());

    public static string? Validate(string input, bool windowsRules)
    {
        var name = Normalize(input);
        if (name.Length == 0)
        {
            return "ファイル名またはフォルダ名を入力してください。";
        }

        if (name is "." or ".." || HasInvalidChar(name, windowsRules))
        {
            return InvalidNameMessage(name);
        }

        if (windowsRules && (name.EndsWith('.') || name.EndsWith(' ') || IsReservedDeviceName(name)))
        {
            return InvalidNameMessage(name);
        }

        return null;
    }

    public static string ExistsMessage(string name)
        => $"「{name}」というファイルまたはフォルダは、この場所に既にあります。別の名前を指定してください。";

    private static string InvalidNameMessage(string name)
        => $"「{name}」はファイル名またはフォルダ名として使えません。別の名前を指定してください。";

    private static bool HasInvalidChar(string name, bool windowsRules)
    {
        foreach (var c in name)
        {
            if (c < ' ' || (windowsRules ? WindowsInvalidChars.Contains(c) : c is '/' or ':'))
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsReservedDeviceName(string name)
        => ReservedDeviceNames.Contains(name.Split('.')[0].TrimEnd());

    public static string? FindUnusableName(string path)
        => OperatingSystem.IsWindows() ? Resolve(path).UnusableName : null;

    public static string? FindUnusableNameInChain(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        if (path.Length == 0 || path.Contains('\0'))
        {
            return path;
        }

        for (var current = path; current is { Length: > 0 }; current = Path.GetDirectoryName(current))
        {
            if (FindUnusableName(current, windowsRules: true) is { } name)
            {
                return name;
            }
        }

        return !path.StartsWith(@"\\?\", StringComparison.Ordinal)
            && IsForeignDevice(NormalizeWithoutExpandingShortNames(path))
                ? Path.GetFileName(path)
                : null;
    }

    public static PathResolution Resolve(string input, string? baseDirectory = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new(baseDirectory is null ? Path.GetFullPath(input) : Path.GetFullPath(input, baseDirectory), null);
        }

        if (input.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return new(input, null);
        }

        var target = baseDirectory is null ? input : Rebase(input, baseDirectory);
        if (target.Length == 0 || target.Contains('\0'))
        {
            return new(target, target);
        }

        try
        {
            if (FindUnusableName(target, windowsRules: true) is { } unusable)
            {
                var refused = new[] { Qualify(target), NormalizeWithoutExpandingShortNames(target) }
                    .FirstOrDefault(IsRefused);
                return new(refused ?? @"\\.\Fumilume.Unusable\" + unusable, unusable);
            }

            var full = NormalizeWithoutExpandingShortNames(target);
            if (IsForeignDevice(full))
            {
                return new(full, Path.GetFileName(full));
            }

            if (full.Contains('~'))
            {
                full = ExpandShortNames(full);
            }

            return string.Equals(NormalizeWithoutExpandingShortNames(full), full, StringComparison.Ordinal)
                ? new(full, null)
                : new(full, Path.GetFileName(Path.TrimEndingDirectorySeparator(full)));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return new(target, Path.GetFileName(target));
        }
    }

    private static bool IsRefused(string path)
        => FindUnusableName(path, windowsRules: true) is not null
            || IsForeignDevice(NormalizeWithoutExpandingShortNames(path));

    private static string Rebase(string input, string baseDirectory)
    {
        var unified = input.Replace('/', '\\');
        if (unified.Length == 0 || Path.IsPathFullyQualified(unified))
        {
            return input;
        }

        var root = Path.GetPathRoot(baseDirectory) ?? string.Empty;
        if (unified.StartsWith('\\'))
        {
            return root.TrimEnd('\\') + unified;
        }

        if (unified.Length >= 2 && unified[1] == ':')
        {
            return root.StartsWith(unified[..2], StringComparison.OrdinalIgnoreCase)
                ? Path.Join(baseDirectory, unified[2..])
                : input;
        }

        return Path.Join(baseDirectory, unified);
    }

    private static bool IsForeignDevice(string full)
    {
        if (!full.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            return false;
        }

        var device = full[4..];
        return !(device.Length >= 3 && device[1] == ':' && device[2] == '\\'
            || device.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase)
            || device.StartsWith("Volume{", StringComparison.OrdinalIgnoreCase));
    }

    private static string ExpandShortNames(string path)
    {
        var (literal, prefix) = path.StartsWith(@"\\.\", StringComparison.Ordinal) ? (@"\\?\" + path[4..], @"\\.\")
            : path.StartsWith(@"\\", StringComparison.Ordinal) ? (@"\\?\UNC\" + path[2..], @"\\")
            : (@"\\?\" + path, string.Empty);
        var expanded = ExpandLiteral(literal);
        var literalPrefix = prefix == @"\\" ? @"\\?\UNC\" : @"\\?\";
        return prefix + expanded[literalPrefix.Length..];
    }

    private static string ExpandLiteral(string path)
    {
        var buffer = new char[path.Length + 260];
        while (true)
        {
            var length = GetLongPathName(path, buffer, (uint)buffer.Length);
            if (length == 0)
            {
                var parent = Path.GetDirectoryName(path);
                return parent is { Length: > 0 } && parent.Contains('~')
                    ? Path.Join(ExpandLiteral(parent), Path.GetFileName(path))
                    : path;
            }

            if (length < buffer.Length)
            {
                return new string(buffer, 0, (int)length);
            }

            buffer = new char[length];
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetLongPathNameW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetLongPathName(string path, [Out] char[] buffer, uint capacity);

    public static string? FindUnusableName(string path, bool windowsRules)
    {
        if (!windowsRules
            || path.Length == 0
            || path.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            var target = Path.TrimEndingDirectorySeparator(path);
            var expected = ResolveDotSegments(Qualify(target));
            var actual = Path.TrimEndingDirectorySeparator(NormalizeWithoutExpandingShortNames(target));
            return string.Equals(expected, actual, StringComparison.Ordinal)
                ? null
                : FirstRewrittenName(expected, actual);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Path.GetFileName(path);
        }
    }

    private static string NormalizeWithoutExpandingShortNames(string path)
    {
        if (!OperatingSystem.IsWindows() || path.Contains('\0'))
        {
            return Path.GetFullPath(path);
        }

        var buffer = new char[path.Length + 260];
        while (true)
        {
            var length = GetFullPathName(path, (uint)buffer.Length, buffer, 0);
            if (length == 0)
            {
                throw new ArgumentException(null, nameof(path));
            }

            if (length < buffer.Length)
            {
                return new string(buffer, 0, (int)length);
            }

            buffer = new char[length];
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetFullPathNameW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetFullPathName(string path, uint capacity, [Out] char[] buffer, nint filePart);

    internal static string Qualify(string path)
    {
        var unified = path.Replace('/', '\\');
        if (Path.IsPathFullyQualified(unified))
        {
            return unified;
        }

        if (unified.Length >= 2 && unified[1] == ':')
        {
            return NormalizeWithoutExpandingShortNames(unified[..2] + ".").TrimEnd('\\') + '\\' + unified[2..];
        }

        var current = CurrentDirectoryAsTheSystemHoldsIt();
        return unified.StartsWith('\\')
            ? Path.GetPathRoot(current + '\\')!.TrimEnd('\\') + unified
            : current + '\\' + unified;
    }

    private static string CurrentDirectoryAsTheSystemHoldsIt()
    {
        var current = NormalizeWithoutExpandingShortNames(".");
        if (current.StartsWith(@"\\?\UNC\", StringComparison.Ordinal))
        {
            current = @"\\" + current[8..];
        }
        else if (current.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            current = current[4..];
        }

        return current.TrimEnd('\\');
    }

    private static string ResolveDotSegments(string path)
    {
        var root = Path.GetPathRoot(path) ?? string.Empty;
        var names = new List<string>();
        foreach (var name in SplitBelowRoot(path))
        {
            if (name is not (".." or "."))
            {
                names.Add(name);
            }
            else if (name == ".." && names.Count > 0)
            {
                names.RemoveAt(names.Count - 1);
            }
        }

        return Path.TrimEndingDirectorySeparator(root.TrimEnd('\\') + '\\' + string.Join('\\', names));
    }

    private static string[] SplitBelowRoot(string path)
        => path[(Path.GetPathRoot(path)?.Length ?? 0)..].Split('\\', StringSplitOptions.RemoveEmptyEntries);

    private static string FirstRewrittenName(string expected, string actual)
    {
        var expectedNames = SplitBelowRoot(expected);
        var actualNames = SplitBelowRoot(actual);
        if (expectedNames.Length == 0)
        {
            return expected;
        }

        if (!string.Equals(Path.GetPathRoot(expected), Path.GetPathRoot(actual), StringComparison.Ordinal))
        {
            return expectedNames[^1];
        }

        return expectedNames.Where((name, index) => index >= actualNames.Length || name != actualNames[index])
            .FirstOrDefault() ?? expectedNames[^1];
    }

    public static string UnusableNameMessage(string name)
        => $"「{name}」: この名前は扱えません。Windows が末尾の「.」や空白、デバイス名を別の対象として解釈し、取り違えるおそれがあるため、何も変更していません。";

    public static bool IsSameOrDescendant(string path, string ancestor)
    {
        var p = NormalizePath(path);
        var a = NormalizePath(ancestor);
        if (string.Equals(p, a, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var prefix = a.EndsWith(Path.DirectorySeparatorChar) ? a : a + Path.DirectorySeparatorChar;
        return p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    public static bool ArePathsEqual(string left, string right)
        => string.Equals(NormalizePath(left), NormalizePath(right), StringComparison.OrdinalIgnoreCase);

    public static bool IsFileSystemRoot(string path)
    {
        var normalized = NormalizePath(path);
        var root = Path.GetPathRoot(normalized);
        return !string.IsNullOrEmpty(root)
            && string.Equals(normalized.TrimEnd(Path.DirectorySeparatorChar), root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
    }

    internal static string NormalizePath(string path)
    {
        var full = path;
        try
        {
            full = NormalizeWithoutExpandingShortNames(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
        }

        if (full.Length <= 1)
        {
            return full;
        }

        var root = Path.GetPathRoot(full) ?? string.Empty;
        var trimmed = full.TrimEnd(Path.DirectorySeparatorChar);
        return trimmed.Length < root.Length ? root : trimmed;
    }

    public static string? ToFileUri(string path)
    {
        if (!Path.IsPathFullyQualified(path))
        {
            return null;
        }

        try
        {
            var absolute = new Uri(path, UriKind.Absolute).AbsoluteUri;
            return EscapeNonAscii(absolute);
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    private static string EscapeNonAscii(string uri)
    {
        if (uri.All(c => c < 0x80))
        {
            return uri;
        }

        var builder = new StringBuilder(uri.Length * 2);
        var buffer = new byte[4];
        foreach (var rune in uri.EnumerateRunes())
        {
            if (rune.Value < 0x80)
            {
                builder.Append((char)rune.Value);
                continue;
            }

            var length = rune.EncodeToUtf8(buffer);
            for (var i = 0; i < length; i++)
            {
                builder.Append('%').Append(buffer[i].ToString("X2"));
            }
        }

        return builder.ToString();
    }

    public static string ToQuotedPath(string path) => $"\"{path}\"";

    public static string? ToMarkdownLink(string title, string path)
    {
        var uri = ToFileUri(path);
        if (uri is null)
        {
            return null;
        }

        var escapedTitle = title.Replace("\\", "\\\\").Replace("[", "\\[").Replace("]", "\\]");
        var escapedUri = uri.Replace("(", "%28").Replace(")", "%29");
        return $"[{escapedTitle}]({escapedUri})";
    }

    public static string GetCopyName(string leafName, int number, bool isDirectory)
    {
        var extension = isDirectory ? string.Empty : Path.GetExtension(leafName);
        if (extension.Length == leafName.Length)
        {
            extension = string.Empty;
        }

        var stem = leafName[..^extension.Length];
        var suffix = number <= 1 ? " のコピー" : $" のコピー {number}";
        return stem + suffix + extension;
    }
}
