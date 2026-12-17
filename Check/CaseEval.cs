using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

/// <summary>
/// Scores the matcher against real rips in tests/cases. Each case folder holds listing.txt (the pasted page),
/// clips.txt (file name, tab, h:mm:ss) and expected.txt (file name, tab, a fragment of the listed name,
/// "main" or "-"). Prints a report; it measures, so a low score does not fail the build.
/// </summary>
internal static class CaseEval
{
    public static int Run(string root)
    {
        int right = 0, total = 0;
        foreach (string folder in Directory.GetDirectories(root).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            var score = RunCase(folder);
            right += score.Item1;
            total += score.Item2;
        }
        Console.WriteLine();
        Console.WriteLine("TOTAL  {0}/{1} files correct", right, total);
        return 0;
    }

    private static Tuple<int, int> RunCase(string folder)
    {
        Console.WriteLine("== " + Path.GetFileName(folder));
        string listing = File.ReadAllText(Path.Combine(folder, "listing.txt"));
        var lengths = ReadPairs(Path.Combine(folder, "clips.txt"));
        // An optional third column in clips.txt is the disc folder's load order, as the app numbers it.
        var folderOf = ReadPairs(Path.Combine(folder, "clips.txt"), 2);
        var expected = ReadPairs(Path.Combine(folder, "expected.txt"));

        var clips = new List<Clip>();
        foreach (var length in lengths)
        {
            // The user marks the main feature by hand before matching, so it is not a candidate here.
            string want;
            if (expected.TryGetValue(length.Key, out want) && want == "main") continue;
            string disc;
            clips.Add(new Clip {
                Path = length.Key, Name = Path.GetFileNameWithoutExtension(length.Key),
                Source = "Disc " + (folderOf.TryGetValue(length.Key, out disc) ? int.Parse(disc) : 1) + " / " + length.Key,
                Duration = TimeSpan.Parse(length.Value)
            });
        }
        int defaultDisc = clips.Select(clip => clip.Disc).Distinct().Count() == 1 ? 1 : 0;
        var releases = Listing.SplitReleases(listing);
        if (releases.Count > 0)
        {
            var scores = releases.Select(item => Listing.ScoreRelease(item.Item2, defaultDisc, clips)).ToList();
            // An optional "prefer" line in expected.txt stands in for the user's preferred countries.
            string prefer;
            expected.TryGetValue("prefer", out prefer);
            var chosen = releases[Listing.PickRelease(releases.Select(item => item.Item1).ToList(), scores,
                Listing.ParsePreferred(prefer))];
            string wantRelease;
            expected.TryGetValue("release", out wantRelease);
            bool releaseOk = wantRelease == null || chosen.Item1.StartsWith(wantRelease, StringComparison.OrdinalIgnoreCase);
            Console.WriteLine("   {0} releases; picked {1}{2}", releases.Count, chosen.Item1,
                releaseOk ? "" : "  (WRONG, want " + wantRelease + ")");
            listing = chosen.Item2;
        }
        var match = Listing.AutoMatch(listing, defaultDisc, clips);
        var entries = match.Entries;
        Console.WriteLine("   parsed {0} timed entries; {1} auto-matched", entries.Count, match.Picked.Count(index => index >= 0));

        var matchedName = new Dictionary<string, string>();
        for (int i = 0; i < entries.Count; i++)
            if (match.Picked[i] >= 0) matchedName[clips[match.Picked[i]].Path] = entries[i].Item3;

        int right = 0, total = 0;
        foreach (var item in expected.Where(item => item.Value != "main" && item.Key != "release" && item.Key != "prefer"))
        {
            total++;
            string got;
            matchedName.TryGetValue(item.Key, out got);
            bool ok = item.Value == "-" ? got == null
                : got != null && got.IndexOf(item.Value, StringComparison.OrdinalIgnoreCase) >= 0;
            if (ok) { right++; continue; }
            Console.WriteLine("   {0,-14} want {1,-32} got {2}", item.Key,
                item.Value == "-" ? "(unmatched)" : item.Value, got ?? "(unmatched)");
        }
        foreach (var entry in entries.Where(entry => Regex.IsMatch(entry.Item3, @"Play All|^\d+\.|\b\d+ -\d")))
            Console.WriteLine("   name issue: " + entry.Item3);
        Console.WriteLine("   score {0}/{1}", right, total);
        return Tuple.Create(right, total);
    }

    private static Dictionary<string, string> ReadPairs(string path, int column = 1)
    {
        var pairs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in File.ReadAllLines(path))
        {
            if (line.Trim().Length == 0 || line.TrimStart().StartsWith("#")) continue;
            var parts = line.Split('\t');
            if (parts.Length > column) pairs[parts[0].Trim()] = parts[column].Trim();
        }
        return pairs;
    }
}
