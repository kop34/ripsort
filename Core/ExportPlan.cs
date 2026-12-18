using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

public sealed class ExportPlan
{
    public readonly List<KeyValuePair<string, string>> Files = new List<KeyValuePair<string, string>>();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceEx(string directory, out ulong available, out ulong total, out ulong free);

    public List<string> Check(string root, out long bytes, out ulong? available)
    {
        bytes = 0;
        available = null;
        var issues = new List<string>();
        foreach (var file in Files)
        {
            try { bytes += new FileInfo(file.Key).Length; }
            catch (IOException) { issues.Add("Source unavailable: " + file.Key); }
            catch (UnauthorizedAccessException) { issues.Add("Source inaccessible: " + file.Key); }
            string destination = file.Value;
            while (destination != null)
            {
                if (File.Exists(destination) || (destination == file.Value && Directory.Exists(destination)))
                {
                    issues.Add("Destination is already in use: " + destination);
                    break;
                }
                if (Directory.Exists(destination)) break;
                destination = Path.GetDirectoryName(destination);
            }
        }
        string directory = root;
        while (directory != null && !Directory.Exists(directory))
            directory = Path.GetDirectoryName(directory);
        if (directory == null) issues.Add("Destination drive or share is unavailable: " + root);
        else
        {
            available = FreeSpace(directory);
            if (available < (ulong)bytes) issues.Add("There is insufficient space at the destination.");
        }
        return issues;
    }

    /// <summary>Space the user can write to at an existing folder, or null when it cannot be read.</summary>
    private static ulong? FreeSpace(string directory)
    {
        // GetDiskFreeSpaceEx also takes \\server\share paths, which DriveInfo does not.
        if (OperatingSystem.IsWindows())
        {
            ulong usable, total, free;
            return GetDiskFreeSpaceEx(directory.TrimEnd('\\') + "\\", out usable, out total, out free) ? usable : (ulong?)null;
        }
        try { return (ulong)new DriveInfo(directory).AvailableFreeSpace; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (ArgumentException) { return null; }
    }

    public ExportPlan(string root, string movie, IEnumerable<Clip> clips)
    {
        ValidateName(movie);
        var selected = clips.Where(clip => !clip.Skipped).ToList();
        if (selected.Count == 0) throw new InvalidOperationException("Select at least one clip to export.");
        bool multipleVersions = selected.Count(clip => clip.Category == "Main feature") > 1;
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string movieFolder = Path.Combine(root, movie);
        foreach (Clip clip in selected)
        {
            bool main = clip.Category == "Main feature";
            string name = main ? VersionLabel(movie, clip, multipleVersions) : clip.Name.Trim();
            if (main && multipleVersions && name.Length == 0)
                throw new InvalidOperationException("Enter a version label for each main feature.");
            if (main) name = name.Length == 0 ? movie : movie + " - " + name;
            ValidateName(name);
            string folder = main ? movieFolder : Path.Combine(movieFolder, clip.Category);
            string destination = Path.Combine(folder, name + ".mkv");
            if (!destinations.Add(destination))
                throw new IOException("Two clips have the same destination. Choose a different name.\n\n" + destination);
            Files.Add(new KeyValuePair<string, string>(clip.Path, destination));
        }
    }

    // The label a main feature adds after "Movie (Year) - ". A typed label is kept, with any leading movie
    // title removed so "Gladiator (2000) - Extended Edition" is not doubled. A lone main feature whose name
    // is still the ripped file name gets no label; multiple versions keep every label to stay distinct.
    internal static string VersionLabel(string movie, Clip clip, bool multipleVersions)
    {
        string label = (clip.Name ?? "").Trim();
        string title = Regex.Replace(movie, @"\s*\[[^\]]*\]", "").Trim();
        foreach (string prefix in new[] { movie.Trim(), title })
        {
            if (prefix.Length == 0 || !label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            label = label.Substring(prefix.Length).TrimStart(' ', '-', '–').Trim();
            break;
        }
        if (multipleVersions) return label;
        string stem = Regex.Escape(Path.GetFileNameWithoutExtension(clip.Path ?? ""));
        bool untouched = Regex.IsMatch(label, @"^(?:Disc \d+ - )?" + stem + @"(?: \(\d+\))?$", RegexOptions.IgnoreCase);
        return untouched ? "" : label;
    }

    private static void ValidateName(string name)
    {
        string[] reserved = { "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$" };
        string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        bool device = stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) &&
            "123456789¹²³".Contains(stem[3]);
        if (string.IsNullOrWhiteSpace(name) || name.EndsWith(".") ||
            name.IndexOfAny(Platform.InvalidNameChars) >= 0 || reserved.Contains(stem) || device)
            throw new InvalidOperationException("Enter a valid Windows file or folder name.\n\n" + name);
    }

    public void Copy(string root, IProgress<string> progress)
    {
        string staging = Path.Combine(root, ".rip-sort-" + Guid.NewGuid().ToString("N"));
        var completed = new List<string>();
        Directory.CreateDirectory(staging);
        try
        {
            for (int i = 0; i < Files.Count; i++)
            {
                progress.Report(string.Format("Copying {0} of {1} — {2}", i + 1, Files.Count, Path.GetFileName(Files[i].Key)));
                File.Copy(Files[i].Key, Path.Combine(staging, i.ToString()), false);
            }
            for (int i = 0; i < Files.Count; i++)
            {
                string destination = Files[i].Value;
                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                File.Move(Path.Combine(staging, i.ToString()), destination);
                completed.Add(destination);
            }
        }
        catch (Exception error)
        {
            var remaining = new List<string>();
            foreach (string destination in completed)
            {
                try { File.Delete(destination); }
                catch (IOException) { remaining.Add(destination); }
                catch (UnauthorizedAccessException) { remaining.Add(destination); }
            }
            if (remaining.Count > 0)
                throw new IOException(error.Message + "\n\nThese exported files could not be rolled back:\n" + string.Join("\n", remaining), error);
            throw;
        }
        finally
        {
            try { Directory.Delete(staging, true); }
            catch (IOException) { progress.Report("Temporary copies may remain in " + staging); }
            catch (UnauthorizedAccessException) { progress.Report("Temporary copies may remain in " + staging); }
        }
    }

}
