using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

/// <summary>
/// What the last applied match started from: the pasted text, the release and preferred countries it used, the
/// names it listed and what the automatic pass picked. The dev build writes these out as a test case.
/// </summary>
public sealed class MatchRecord
{
    public string Listing, Release, Prefer;
    public HashSet<string> ListedNames;
    public Dictionary<Clip, string> AutoMatch;
}

public static class TestCase
{
    /// <summary>
    /// Writes the current rip as a tests/cases folder next to the rip folder, named "(movie) - test case":
    /// listing.txt (the last pasted text), clips.txt (file, runtime, disc), expected.txt (the clips as they stand now, the "after") and before.txt
    /// (what the automatic pass picked). Review expected.txt, then move the folder into tests/cases. last is null when nothing was matched.
    /// </summary>
    public static string Save(string movie, IList<Clip> clips, int discFolders, MatchRecord last)
    {
        if (clips.Count == 0) throw new InvalidOperationException("Open a rip folder first.");
        movie = movie.Trim();
        string name = string.Join("", movie.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var rows = clips.OrderBy(clip => clip.LoadOrder).ToList();
        // Beside the (first) rip folder, e.g. C:\video\Gladiator next to C:\video\GLADIATOR_D1.
        string rip = Path.GetDirectoryName(rows[0].Path);
        string folder = Path.Combine(Path.GetDirectoryName(rip) ?? rip, (name.Length > 0 ? name : "Rip") + " - test case");
        Directory.CreateDirectory(folder);
        Func<Clip, string> fileOf = clip => Path.GetFileName(clip.Path);
        bool multiDisc = discFolders > 1;
        Func<Clip, string> discOf = clip => clip.Disc > 0 ? clip.Disc.ToString() : "1";
        if (multiDisc && rows.GroupBy(fileOf, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
            throw new InvalidOperationException("Two disc folders hold files with the same name, which a test case cannot tell apart.");

        File.WriteAllText(Path.Combine(folder, "listing.txt"), last == null ? "" : last.Listing ?? "");

        var lengths = new List<string> {
            "# " + movie + ". Saved by Rip Sort Dev on " + DateTime.Now.ToString("yyyy-MM-dd") + ".",
            "# Lengths as Windows reports them." + (multiDisc ? " The third column is the disc folder's load order." : "")
        };
        lengths.AddRange(rows.Select(clip => fileOf(clip) + "\t" + clip.Duration.ToString(@"hh\:mm\:ss\.fff")
            + (multiDisc ? "\t" + discOf(clip) : "")));
        File.WriteAllLines(Path.Combine(folder, "clips.txt"), lengths);

        var listedNames = last == null ? null : last.ListedNames;
        var expected = new List<string> {
            "# The rows as they stood when saved: \"main\" = main feature, \"-\" = skipped or not from the listing.",
            "# A third column marks names to check: typed by hand, or not exactly as listed."
        };
        if (last == null) expected.Add("# No listing was matched in this session, so listing.txt is empty.");
        else
        {
            if (!string.IsNullOrEmpty(last.Prefer)) expected.Add("prefer\t" + last.Prefer);
            if (last.Release != null) expected.Add("release\t" + last.Release);
        }
        foreach (var clip in rows.OrderBy(clip => clip.Category == "Main feature" ? 0 : 1))
        {
            string value = (clip.Name ?? "").Trim();
            string original = Path.GetFileNameWithoutExtension(clip.Path);
            string line;
            if (clip.Category == "Main feature") line = "main";
            else if (clip.Skipped || value.Length == 0 || value == original
                || Regex.IsMatch(value, @"^Disc \d+ - " + Regex.Escape(original) + @"(?: \(\d+\))?$")) line = "-";
            else if (listedNames != null && listedNames.Contains(value)) line = value;
            else
            {
                string fragment = Regex.Replace(value, @" - Play All$", "");
                bool listed = listedNames != null && listedNames.Any(listedName =>
                    listedName.IndexOf(fragment, StringComparison.OrdinalIgnoreCase) >= 0);
                line = listed ? fragment + "\tcheck: named " + value : "-\tcheck: named by hand " + value;
            }
            expected.Add(fileOf(clip) + "\t" + line);
        }
        File.WriteAllLines(Path.Combine(folder, "expected.txt"), expected);

        var before = new List<string> { "# What the automatic pass picked before review. Not read by the eval." };
        before.AddRange(rows.Select(clip => {
            string auto;
            return fileOf(clip) + "\t" + (last != null && last.AutoMatch != null && last.AutoMatch.TryGetValue(clip, out auto) ? auto : "-");
        }));
        File.WriteAllLines(Path.Combine(folder, "before.txt"), before);
        return folder;
    }
}
