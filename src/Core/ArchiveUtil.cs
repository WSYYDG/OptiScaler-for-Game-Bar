using SharpCompress.Archives;

namespace RalFsrHelper.Core;

public static class ArchiveUtil
{
    private const int MaxEntries = 20000;
    private const long MaxEntryBytes = 512L << 20;
    private const long MaxTotalBytes = 1L << 30;

    /// <summary>
    /// Extracts a .7z or .zip without needing 7-Zip installed. Each entry is written by hand after checking that its
    /// path stays inside the destination, so a crafted archive can't write elsewhere (zip slip). This deliberately
    /// avoids SharpCompress's WriteToDirectory helpers, which were the subject of GHSA-6c8g-7p36-r338.
    /// </summary>
    public static void ExtractAll(string archivePath, string destination)
    {
        var root = Path.GetFullPath(destination);
        Directory.CreateDirectory(root);
        var rootWithSlash = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;

        using var archive = ArchiveFactory.OpenArchive(archivePath);
        var count = 0;
        long total = 0;
        foreach (var entry in archive.Entries)
        {
            if (++count > MaxEntries)
                throw new InvalidDataException("The archive contains too many files.");
            if (entry.IsDirectory || string.IsNullOrEmpty(entry.Key)) continue;

            var target = Path.GetFullPath(Path.Combine(root, entry.Key.Replace('\\', '/').TrimStart('/')));
            if (!target.StartsWith(rootWithSlash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"The archive contains an unsafe path: {entry.Key}");

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input = entry.OpenEntryStream();
            using var output = File.Create(target);
            var buffer = new byte[81920];
            long entryBytes = 0;
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                entryBytes += read;
                total += read;
                if (entryBytes > MaxEntryBytes || total > MaxTotalBytes)
                    throw new InvalidDataException("The archive expands to more data than this helper accepts.");
                output.Write(buffer, 0, read);
            }
        }
    }

    public static bool IsArchive(string path) =>
        path.EndsWith(".7z", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
}
