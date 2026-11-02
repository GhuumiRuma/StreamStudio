using System.Text;

namespace StreamStudio.Core.Obs;

/// <summary>One value Stream Studio changed in an OBS .ini file, with what it was before (null = it wasn't there).</summary>
public sealed record IniChange(string Section, string Key, string? OldValue, string? NewValue);

/// <summary>
/// An OBS-style .ini file (libobs config): <c>[Section]</c> headers and <c>key=value</c> lines, case-sensitive.
/// Edits keep everything else exactly as it was: comments, unknown lines, order, the UTF-8 BOM and the line endings.
/// </summary>
public sealed class IniDocument
{
    private readonly List<string> _lines;

    private IniDocument(List<string> lines, bool hasBom, string newLine)
    {
        _lines = lines;
        HasBom = hasBom;
        NewLine = newLine;
    }

    public bool HasBom { get; }

    public string NewLine { get; }

    public static IniDocument Parse(string text, bool hasBom = true)
    {
        if (text.Length > 0 && text[0] == '\uFEFF')
        {
            text = text[1..];
            hasBom = true;
        }

        var newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return new IniDocument(lines, hasBom, newLine);
    }

    public static IniDocument Load(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        var hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var text = new UTF8Encoding(false).GetString(bytes, hasBom ? 3 : 0, bytes.Length - (hasBom ? 3 : 0));
        return Parse(text, hasBom);
    }

    /// <summary>Writes the file atomically (a temporary file, then a swap), so OBS never sees half a file.</summary>
    public void Save(string path)
    {
        var temp = path + ".streamstudio.tmp";
        File.WriteAllText(temp, ToText(), new UTF8Encoding(HasBom));
        File.Move(temp, path, overwrite: true);
    }

    public string ToText()
    {
        var builder = new StringBuilder();
        foreach (var line in _lines) builder.Append(line).Append(NewLine);
        return builder.ToString();
    }

    public bool HasSection(string section) => FindSection(section) >= 0;

    public string? Get(string section, string key)
    {
        var at = FindKey(section, key);
        return at < 0 ? null : ValueOf(_lines[at]);
    }

    /// <summary>Every key in a section, in file order.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Keys(string section)
    {
        var result = new List<KeyValuePair<string, string>>();
        for (var start = FindSection(section); start >= 0; start = FindSection(section, start + 1))
        {
            for (var i = start + 1; i < _lines.Count && !IsSectionHeader(_lines[i], out _); i++)
            {
                if (TrySplit(_lines[i], out var k, out var v)) result.Add(new(k, v));
            }
        }

        return result;
    }

    /// <summary>Sets a value (replacing it in place, or adding it at the end of its section). Returns the change, or null when it was already that value.</summary>
    public IniChange? Set(string section, string key, string value)
    {
        var at = FindKey(section, key);
        if (at >= 0)
        {
            var old = ValueOf(_lines[at]);
            if (string.Equals(old, value, StringComparison.Ordinal)) return null;
            _lines[at] = key + "=" + value;
            return new IniChange(section, key, old, value);
        }

        var start = FindSection(section);
        if (start < 0)
        {
            if (_lines.Count > 0 && _lines[^1].Trim().Length > 0) _lines.Add(string.Empty);
            _lines.Add("[" + section + "]");
            _lines.Add(key + "=" + value);
            return new IniChange(section, key, null, value);
        }

        var insert = start + 1;
        for (var i = start + 1; i < _lines.Count && !IsSectionHeader(_lines[i], out _); i++)
        {
            if (_lines[i].Trim().Length > 0) insert = i + 1;
        }

        _lines.Insert(insert, key + "=" + value);
        return new IniChange(section, key, null, value);
    }

    /// <summary>Removes a value (every copy of it). Returns the change, or null when it wasn't there.</summary>
    public IniChange? Remove(string section, string key)
    {
        string? old = null;
        var removed = false;
        for (var start = FindSection(section); start >= 0; start = FindSection(section, start + 1))
        {
            for (var i = start + 1; i < _lines.Count && !IsSectionHeader(_lines[i], out _);)
            {
                if (TrySplit(_lines[i], out var k, out var v) && string.Equals(k, key, StringComparison.Ordinal))
                {
                    old ??= v;
                    removed = true;
                    _lines.RemoveAt(i);
                }
                else
                {
                    i++;
                }
            }
        }

        return removed ? new IniChange(section, key, old, null) : null;
    }

    /// <summary>Puts a value back the way it was before a change (removing it when it didn't exist).</summary>
    public void Revert(IniChange change)
    {
        if (change.OldValue is null) Remove(change.Section, change.Key);
        else Set(change.Section, change.Key, change.OldValue);
    }

    private int FindSection(string section, int from = 0)
    {
        for (var i = from; i < _lines.Count; i++)
        {
            if (IsSectionHeader(_lines[i], out var name) && string.Equals(name, section, StringComparison.Ordinal)) return i;
        }

        return -1;
    }

    private int FindKey(string section, string key)
    {
        for (var start = FindSection(section); start >= 0; start = FindSection(section, start + 1))
        {
            for (var i = start + 1; i < _lines.Count && !IsSectionHeader(_lines[i], out _); i++)
            {
                if (TrySplit(_lines[i], out var k, out _) && string.Equals(k, key, StringComparison.Ordinal)) return i;
            }
        }

        return -1;
    }

    private static bool IsSectionHeader(string line, out string name)
    {
        var trimmed = line.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '[' && trimmed[^1] == ']')
        {
            name = trimmed[1..^1].Trim();
            return true;
        }

        name = string.Empty;
        return false;
    }

    private static bool TrySplit(string line, out string key, out string value)
    {
        var trimmed = line.TrimStart();
        var equals = trimmed.IndexOf('=', StringComparison.Ordinal);
        if (equals <= 0 || trimmed[0] is ';' or '#')
        {
            key = value = string.Empty;
            return false;
        }

        key = trimmed[..equals].Trim();
        value = trimmed[(equals + 1)..].Trim();
        return key.Length > 0;
    }

    private static string ValueOf(string line) => TrySplit(line, out _, out var value) ? value : string.Empty;
}
