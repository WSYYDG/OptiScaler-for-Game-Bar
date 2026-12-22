namespace RalFsrHelper.Core;

/// <summary>
/// Merges OptiScaler.ini key by key instead of keeping or replacing the whole file. The baseline is the raw ini that
/// came with the package originally installed; current is what the game has now; next is the new package's raw ini.
/// A key the player changed from the old default keeps the player's value. An unchanged key takes the new default.
/// </summary>
public static class IniThreeWayMerge
{
    public readonly record struct MergeResult(string Text, int KeptUser, int AdoptedNew, int AddedNew, int RemovedOld);

    public static MergeResult Merge(string baseline, string current, string next)
    {
        var old = Read(baseline);
        var now = Read(current);
        var fresh = Read(next);
        var lines = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var section = "";
        var kept = 0;
        var adopted = 0;
        var added = 0;

        foreach (var raw in next.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var trimmed = raw.Trim().TrimStart('\uFEFF');
            if (IsSection(trimmed, out var name))
            {
                section = name;
                lines.Add(raw);
                continue;
            }
            if (!TryKey(trimmed, out var key, out var newValue))
            {
                lines.Add(raw);
                continue;
            }

            var id = Id(section, key);
            seen.Add(id);
            string chosen;
            if (now.TryGetValue(id, out var currentValue))
            {
                if (old.TryGetValue(id, out var oldValue) &&
                    string.Equals(oldValue, currentValue, StringComparison.Ordinal))
                {
                    chosen = newValue;
                    adopted++;
                }
                else
                {
                    chosen = currentValue;
                    kept++;
                }
            }
            else if (old.ContainsKey(id))
            {
                // The player deliberately removed this key. Don't silently turn it back on.
                continue;
            }
            else
            {
                chosen = newValue;
                added++;
            }

            var eq = raw.IndexOf('=');
            var prefix = eq >= 0 ? raw[..(eq + 1)].TrimEnd() : key + "=";
            lines.Add(prefix + " " + chosen);
        }

        var removed = old.Keys.Count(k => !fresh.ContainsKey(k));
        return new MergeResult(string.Join("\n", lines), kept, adopted, added, removed);
    }

    private static Dictionary<string, string> Read(string text)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var section = "";
        foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            if (IsSection(line, out var name)) section = name;
            else if (TryKey(line, out var key, out var value)) values[Id(section, key)] = value;
        }
        return values;
    }

    private static string Id(string section, string key) => section + "\0" + key;

    private static bool IsSection(string line, out string name)
    {
        name = "";
        if (line.Length < 3 || line[0] != '[' || line[^1] != ']') return false;
        name = line[1..^1].Trim();
        return true;
    }

    private static bool TryKey(string line, out string key, out string value)
    {
        key = value = "";
        if (line.Length == 0 || line[0] == ';' || line[0] == '#') return false;
        var eq = line.IndexOf('=');
        if (eq <= 0) return false;
        key = line[..eq].Trim();
        value = line[(eq + 1)..].Trim();
        return key.Length > 0;
    }
}
