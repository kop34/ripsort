using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

/// <summary>What differs between Windows and macOS: default folder, file name rules and the VLC player.</summary>
public static class Platform
{
    /// <summary>
    /// Characters a Windows file name cannot hold. Used on every OS, since exports often land on a NAS or a Windows
    /// Jellyfin server; macOS itself only rules out '/' and NUL.
    /// </summary>
    public static readonly char[] InvalidNameChars =
        "\"<>|:*?\\/".Concat(Enumerable.Range(0, 32).Select(code => (char)code)).ToArray();

    /// <summary>Where rips are looked for and movies exported to, until the user picks a folder.</summary>
    public static string DefaultFolder
    {
        get
        {
            return OperatingSystem.IsWindows() ? @"C:\video"
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Movies");
        }
    }

    /// <summary>VLC in its standard install folders, or null.</summary>
    public static string FindVlc()
    {
        if (OperatingSystem.IsWindows())
            return new[] {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            }.Where(folder => !string.IsNullOrEmpty(folder))
             .Select(folder => Path.Combine(folder, "VideoLAN", "VLC", "vlc.exe")).FirstOrDefault(File.Exists);
        string app = Path.Combine("VLC.app", "Contents", "MacOS", "VLC");
        return new[] {
            Path.Combine("/Applications", app),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications", app)
        }.FirstOrDefault(File.Exists);
    }

    /// <summary>Starts a new VLC window playing the file from the given second.</summary>
    public static void PlayInVlc(string vlc, string path, int seconds)
    {
        var start = new ProcessStartInfo(vlc) { UseShellExecute = false };
        foreach (string argument in new[] { "--no-one-instance", "--no-one-instance-when-started-from-file",
            "--no-started-from-file", "--start-time=" + seconds, path })
            start.ArgumentList.Add(argument);
        using (Process.Start(start)) { }
    }
}
