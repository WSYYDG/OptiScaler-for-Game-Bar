using System.Text.Json;

namespace RalFsrHelper.Core;

/// <summary>
/// A "take over this manual OptiScaler when the game closes" request. There is no install manifest yet in that case,
/// so the request lives in the helper data folder until the watcher applies it after the game exits.
/// </summary>
public sealed class ManualTakeoverRequest
{
    public string ExeDir { get; set; } = "";
    public string ExeName { get; set; } = "";
    public string GameName { get; set; } = "";
    public string GameKey { get; set; } = "";
    public string Source { get; set; } = "";
    public string Mode { get; set; } = "standard";
    public string Build { get; set; } = "";
    public string Api { get; set; } = "";
    public bool BackupOld { get; set; } = true;

    private static readonly object Gate = new();
    private static string FilePath => Path.Combine(AppPaths.Root, "pending-takeovers.json");

    public static List<ManualTakeoverRequest> Load()
    {
        lock (Gate)
        {
            try
            {
                if (!File.Exists(FilePath)) return new List<ManualTakeoverRequest>();
                return JsonSerializer.Deserialize<List<ManualTakeoverRequest>>(File.ReadAllText(FilePath))
                       ?? new List<ManualTakeoverRequest>();
            }
            catch (Exception ex)
            {
                Log.Warn($"Pending takeover list unreadable: {ex.Message}");
                return new List<ManualTakeoverRequest>();
            }
        }
    }

    public static ManualTakeoverRequest? Find(string exeDir) =>
        Load().FirstOrDefault(r => r.ExeDir.Equals(exeDir, StringComparison.OrdinalIgnoreCase));

    /// <summary>Adds or replaces the request for this exe folder.</summary>
    public static void Schedule(ManualTakeoverRequest request)
    {
        lock (Gate)
        {
            var list = Load();
            list.RemoveAll(r => r.ExeDir.Equals(request.ExeDir, StringComparison.OrdinalIgnoreCase));
            list.Add(request);
            Save(list);
        }
    }

    public static void Remove(string exeDir)
    {
        lock (Gate)
        {
            var list = Load();
            if (list.RemoveAll(r => r.ExeDir.Equals(exeDir, StringComparison.OrdinalIgnoreCase)) > 0) Save(list);
        }
    }

    private static void Save(List<ManualTakeoverRequest> list)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Root);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(list));
        }
        catch (Exception ex)
        {
            Log.Warn($"Couldn't save pending takeover list: {ex.Message}");
        }
    }
}
