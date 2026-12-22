namespace RalFsrHelper.Core;

/// <summary>The OptiScaler versions available to the user: local library plus the nightly downloaded by OptiScalerSource.</summary>
public static class OptiVersionCatalog
{
    public static List<OptiPackage> All()
    {
        var versions = LocalOptiSource.Scan();
        try
        {
            var downloaded = OptiScalerSource.Cached();
            if (downloaded is not null &&
                !versions.Any(v => string.Equals(v.Build, downloaded.Build, StringComparison.OrdinalIgnoreCase)))
                versions.Insert(0, downloaded);
        }
        catch (Exception ex)
        {
            Log.Warn("Couldn't read the downloaded OptiScaler version: " + ex.Message);
        }
        return versions;
    }

    public static OptiPackage? Find(string? build)
    {
        if (string.IsNullOrWhiteSpace(build)) return null;
        return All().FirstOrDefault(v => v.Build.Equals(build.Trim(), StringComparison.OrdinalIgnoreCase));
    }
}
