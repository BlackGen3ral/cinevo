using System.IO;

namespace Cinevo;

internal static class WebProfiles
{
    public static string Sessions(string dataDirectory) => Path.GetFullPath(Path.Combine(dataDirectory, "web-sessions"));

    public static void CleanAbandoned(string dataDirectory)
    {
        var root = Path.GetFullPath(dataDirectory);
        var sessions = Sessions(root);
        var cutoff = DateTime.UtcNow.AddHours(-1);
        try
        {
            var legacy = new DirectoryInfo(Path.Combine(root, "web-profile"));
            if (legacy.Exists && legacy.LastWriteTimeUtc < cutoff) TryRemove(root, legacy.FullName);
            if (!IsOrdinaryDirectory(sessions) || !IsOrdinaryDirectory(root)) return;
            foreach (var profile in new DirectoryInfo(sessions).EnumerateDirectories())
                if (Guid.TryParseExact(profile.Name, "N", out _) && profile.LastWriteTimeUtc < cutoff)
                    TryRemove(root, profile.FullName);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static async Task RemoveClosedAsync(string dataDirectory, string profile)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            if (await Task.Run(() => TryRemove(dataDirectory, profile)).ConfigureAwait(false)) return;
            await Task.Delay(250).ConfigureAwait(false);
        }
    }

    private static bool IsOrdinaryDirectory(string path)
    {
        var directory = new DirectoryInfo(path);
        return directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) == 0;
    }

    private static bool TryRemove(string dataDirectory, string profile)
    {
        var root = Path.GetFullPath(dataDirectory);
        profile = Path.GetFullPath(profile);
        var parent = Path.GetDirectoryName(profile);
        var legacy = string.Equals(profile, Path.Combine(root, "web-profile"), StringComparison.OrdinalIgnoreCase);
        if (!legacy && (!string.Equals(parent, Sessions(root), StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParseExact(Path.GetFileName(profile), "N", out _))) return false;
        try
        {
            if (!Directory.Exists(profile)) return true;
            if (!IsOrdinaryDirectory(root) || !IsOrdinaryDirectory(parent!) || !IsOrdinaryDirectory(profile)) return false;
            // Chromium holds this file open while a Windows profile is active.
            try { using var browserLock = File.Open(Path.Combine(profile, "lockfile"), FileMode.Open, FileAccess.Read, FileShare.None); }
            catch (FileNotFoundException) { }
            Directory.Delete(profile, recursive: true);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
