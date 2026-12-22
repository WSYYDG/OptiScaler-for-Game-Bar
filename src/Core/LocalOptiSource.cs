namespace RalFsrHelper.Core;

/// <summary>
/// Locally supplied OptiScaler packages. One folder per version under AppPaths.OptiVersions, for example
/// versions\Juij-20261214\OptiScaler.dll (a full package, never a single loose DLL). No network access.
/// </summary>
public static class LocalOptiSource
{
    public static string Root => AppPaths.OptiVersions;

    /// <summary>Every folder that contains OptiScaler.dll at its top or one level below, newest first.</summary>
    public static List<OptiPackage> Scan()
    {
        var result = new List<OptiPackage>();
        try
        {
            if (!Directory.Exists(Root)) return result;
            foreach (var dir in Directory.GetDirectories(Root))
            {
                var root = FindPackageRoot(dir);
                if (root is null) continue;
                result.Add(new OptiPackage(Path.GetFileName(dir), root));
            }
            return result
                .OrderByDescending(p => Directory.GetLastWriteTimeUtc(Path.Combine(Root, p.Build)))
                .ThenBy(p => p.Build, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            Log.Warn("Couldn't scan the local OptiScaler versions: " + ex.Message);
            return result;
        }
    }

    /// <summary>The selected folder when it exists, otherwise a sane default; null when the library is empty.</summary>
    public static OptiPackage? Select(string? build)
    {
        var versions = Scan();
        if (versions.Count == 0) return null;
        if (!string.IsNullOrWhiteSpace(build))
        {
            var wanted = versions.FirstOrDefault(p => p.Build.Equals(build.Trim(), StringComparison.OrdinalIgnoreCase));
            if (wanted is not null) return wanted;
        }
        return versions[0];
    }

    /// <summary>The folder holding OptiScaler.dll, at the top of the package or one level down.</summary>
    private static string? FindPackageRoot(string dir)
    {
        if (File.Exists(Path.Combine(dir, "OptiScaler.dll"))) return dir;
        try
        {
            foreach (var sub in Directory.GetDirectories(dir))
                if (File.Exists(Path.Combine(sub, "OptiScaler.dll"))) return sub;
        }
        catch (Exception ex)
        {
            Log.Warn($"Couldn't read OptiScaler package {dir}: {ex.Message}");
        }
        return null;
    }
}
