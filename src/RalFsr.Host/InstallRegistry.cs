using System.Text.Json;
using RalFsrHelper.Core;

namespace RalFsrHelper.Host;

/// <summary>Remembers which game folders the widget installed into, so they can be removed later without the game running.</summary>
public static class InstallRegistry
{
    /// <summary>
    /// HostService commands and the watcher's background work take this gate. They both read-modify-write the same
    /// manifests and install docs, so one shared gate is simpler and safer than a lock per call site.
    /// </summary>
    public static readonly object FileGate = new();

    private static string FilePath => Path.Combine(AppPaths.Root, "installs.json");

    /// <summary>The raw list exactly as stored. Read errors are thrown: write paths must never overwrite the list with
    /// an empty/partial replacement just because one manifest could not be read.</summary>
    private static List<string> ReadRaw()
    {
        if (!File.Exists(FilePath)) return new List<string>();
        return JsonSerializer.Deserialize<List<string>>(File.ReadAllText(FilePath)) ?? new List<string>();
    }

    public static List<string> Load()
    {
        try
        {
            // Drop entries whose install record is gone (removed by hand, game uninstalled).
            return ReadRaw().Where(d => InstallManifest.TryLoad(d) is not null)
                       .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch
        {
            return new();
        }
    }

    public static void Add(string exeDir)
    {
        lock (FileGate)
        {
            // Base the write on the unfiltered list: a manifest that is briefly locked must not permanently delete
            // its game from installs.json just because another game is being added.
            var list = ReadRaw();
            if (!list.Contains(exeDir, StringComparer.OrdinalIgnoreCase)) list.Add(exeDir);
            Save(list);
        }
    }

    public static void Remove(string exeDir)
    {
        lock (FileGate)
        {
            var list = ReadRaw();
            list.RemoveAll(d => d.Equals(exeDir, StringComparison.OrdinalIgnoreCase));
            Save(list);
        }
    }

    private static void Save(List<string> list)
    {
        AppPaths.Ensure();
        AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(list));
    }
}
