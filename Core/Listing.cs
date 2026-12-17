using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

/// <summary>
/// Reading an extras listing and matching it to clips by runtime. No UI: both the app and the eval use it.
/// </summary>
public static class Listing
{
    public static string SuggestCategory(string name)
    {
        const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        if (Regex.IsMatch(name, @"\b(?:making[ -]of|behind[ -]the[ -]scenes)\b", options)) return "behind the scenes";
        if (Regex.IsMatch(name, @"\b(?:deleted|extended|alternate) scenes?\b", options)) return "deleted scenes";
        if (Regex.IsMatch(name, @"\b(?:trailers?|teasers?)\b", options)) return "trailers";
        if (Regex.IsMatch(name, @"\b(?:interviews?|Q\s*&\s*A|questions and answers)\b", options)) return "interviews";
        if (Regex.IsMatch(name, @"\bfeaturettes?\b", options)) return "featurettes";
        if (Regex.IsMatch(name, @"\bshort (?:film|from)\b|\bshort films?\b", options)) return "shorts";
        if (Regex.IsMatch(name, @"\b(?:music videos?|MTV spots?|TV spots?|outtakes?|bloopers?)\b", options)) return "clips";
        return "extras";
    }

    public static string CleanExtraName(string name)
    {
        foreach (char invalid in Path.GetInvalidFileNameChars())
            name = name.Replace(invalid.ToString(), invalid == ':' ? " -" : "");
        return name.Trim().TrimEnd('.');
    }

    public static string DisplayRuntime(double seconds)
    {
        return TimeSpan.FromSeconds(seconds).ToString(@"hh\:mm\:ss\.f");
    }

    public static string FormatSize(ulong bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.0") + " KiB";
        if (bytes < 1024 * 1024 * 1024) return (bytes / (1024.0 * 1024)).ToString("0.0") + " MiB";
        return (bytes / (1024.0 * 1024 * 1024)).ToString("0.0") + " GiB";
    }

    /// <summary>
    /// The automatic pass over one listing: parse it against the clips (in their disc folders), then match by
    /// runtime. Clips are the ones eligible for matching; Picked and Candidates hold indexes into that list.
    /// </summary>
    public static MatchResult AutoMatch(string listing, int defaultDisc, IList<Clip> clips)
    {
        var discs = clips.Select(clip => clip.Disc).ToList();
        var seconds = clips.Select(clip => clip.Seconds).ToList();
        var result = new MatchResult();
        result.Entries = ParseForClips(listing, defaultDisc, result.Groups, result.Introductions, discs, seconds);
        List<List<int>> candidates;
        result.Picked = MatchByRuntime(result.Entries, result.Groups.OrderBy(group => group.Key.Item3).Select(group => group.Value).ToList(),
            discs, seconds, clips.Select(clip => clip.Title).ToList(), out candidates);
        result.Candidates = candidates;
        return result;
    }

    /// <summary>A release's fit to the clips, as ScoreRelease counts it, for preselecting a release.</summary>
    public static int ScoreRelease(string listing, int defaultDisc, IList<Clip> clips)
    {
        var discs = clips.Select(clip => clip.Disc).ToList();
        var seconds = clips.Select(clip => clip.Seconds).ToList();
        var entries = ParseForClips(listing, defaultDisc, new Dictionary<Tuple<int, string, int>, List<int>>(),
            new Dictionary<int, int>(), discs, seconds);
        return ScoreRelease(entries, discs, seconds);
    }

    private static readonly Regex SpecLabel = new Regex(
        @"^(?:(?:Subtitles|Aspect Ratio|Picture Format|TV System|Soundtrack\(s\)|Audio|Video|Case type|Notes|Packaging|" +
        @"Disc Size|Running time|Region coding|Chapters):|Have you spotted a mistake\b|Return to top of page\b)",
        RegexOptions.IgnoreCase);

    /// <summary>
    /// Splits a whole DVDCompare page, as copied with Ctrl+A, into its releases: heading and Extras text.
    /// Returns an empty list when the text has no "Extras:" sections, so a bare extras listing is used as is.
    /// </summary>
    public static List<Tuple<string, string>> SplitReleases(string page)
    {
        var lines = Regex.Split(System.Net.WebUtility.HtmlDecode(page ?? ""), @"\r\n|\n|\r")
            .Select(raw => Regex.Replace(raw, @"\[([^\]]*)\]\([^)]*\)", "$1").Trim()).ToList();
        var releases = new List<Tuple<string, string>>();
        for (int i = 0; i < lines.Count; i++)
        {
            if (!lines[i].Equals("Extras:", StringComparison.OrdinalIgnoreCase)) continue;
            // The heading is the nearest line above that follows a blank line and reads "Region Country - Company".
            string heading = "Release " + (releases.Count + 1);
            for (int up = i - 1; up > 0 && i - up < 40; up--)
            {
                if (lines[up].Equals("Extras:", StringComparison.OrdinalIgnoreCase) || SpecLabel.IsMatch(lines[up])) break;
                if (lines[up].Contains(" - ") && !lines[up].StartsWith("-") && lines[up - 1].Length == 0)
                {
                    // Add the edition line(s) between heading and "Extras:", so that releases from the same company
                    // read apart: "R2 United Kingdom - Universal Pictures - 3 Disc Extended Special Edition".
                    // Stop at the first label such as "Commentaries:", which can come before "Extras:".
                    var edition = lines.Skip(up + 1).Take(i - up - 1).TakeWhile(line => line.Length > 0 && !line.EndsWith(":")).ToList();
                    heading = string.Join(" - ", new[] { lines[up] }.Concat(edition));
                    break;
                }
            }
            var extras = new List<string>();
            for (int down = i + 1; down < lines.Count && !SpecLabel.IsMatch(lines[down]); down++)
                extras.Add(lines[down]);
            releases.Add(Tuple.Create(heading, string.Join(Environment.NewLine, extras)));
        }
        return releases;
    }

    /// <summary>
    /// The release to preselect: the best score, and among releases tied on it the one whose heading names the
    /// earliest preferred country (e.g. "United Kingdom, Scandinavia"), else the first listed.
    /// </summary>
    public static int PickRelease(IList<string> headings, IList<int> scores, IList<string> preferred)
    {
        int best = scores.Max();
        var tied = Enumerable.Range(0, scores.Count).Where(index => scores[index] == best).ToList();
        foreach (string country in preferred ?? new string[0])
            foreach (int index in tied)
                if (headings[index].IndexOf(country, StringComparison.OrdinalIgnoreCase) >= 0) return index;
        return tied[0];
    }

    public static List<string> ParsePreferred(string text)
    {
        return (text ?? "").Split(',', ';', '\n').Select(item => item.Trim()).Where(item => item.Length > 0).ToList();
    }

    /// <summary>
    /// How well a release's timed entries fit the clips: entries with a clip within two seconds, minus those without.
    /// </summary>
    public static int ScoreRelease(List<Tuple<int, int, string>> entries, IList<int> clipDiscs, IList<double> clipSeconds)
    {
        int fit = entries.Count(entry => Enumerable.Range(0, clipSeconds.Count)
            .Any(clip => clipDiscs[clip] == entry.Item1 && Math.Abs(clipSeconds[clip] - entry.Item2) <= 2));
        return fit - (entries.Count - fit);
    }

    /// <summary>
    /// Automatic matching pass. An entry gets a clip when it is the only clip left within two seconds (or 1.5 seconds
    /// closer than any other) and fits no other open entry, or when a listed group lines up with exactly one run of consecutive MakeMKV title numbers.
    /// Repeats until nothing changes, since each match removes a clip from the other entries' candidates.
    /// Returns the clip index per entry, or -1.
    /// </summary>
    public static int[] MatchByRuntime(List<Tuple<int, int, string>> entries, IList<List<int>> groups,
        IList<int> clipDiscs, IList<double> clipSeconds, IList<int> clipTitles, out List<List<int>> candidates)
    {
        // A play-all is wanted whole. Listings often time it from another release or region, so it may be off by
        // up to 2%.
        var playAlls = FindPlayAlls(clipDiscs, clipSeconds, clipTitles);
        candidates = entries.Select(entry => Enumerable.Range(0, clipSeconds.Count)
            .Where(clip => clipDiscs[clip] == entry.Item1 &&
                Math.Abs(clipSeconds[clip] - entry.Item2) <= (playAlls.ContainsKey(clip) ? Math.Max(2, entry.Item2 * 0.02) : 2))
            .ToList()).ToList();
        var picked = Enumerable.Repeat(-1, entries.Count).ToArray();
        var taken = new HashSet<int>();
        var fits = candidates;
        // A listed group of three or more where most parts fit no clip is not on these discs, as with trailers for
        // other films: a part that happens to fit a clip is only matched as part of a run.
        var sparse = new HashSet<int>(groups.Where(group => group.Count >= 3 &&
            group.Count(entry => fits[entry].Count > 0) * 2 < group.Count).SelectMany(group => group));
        Func<int, List<int>> open = entry => fits[entry].Where(clip => !taken.Contains(clip)).ToList();
        bool changed = true;
        while (changed)
        {
            changed = false;
            var openLists = Enumerable.Range(0, entries.Count).Select(entry => picked[entry] >= 0 ? new List<int>() : open(entry)).ToList();
            for (int i = 0; i < entries.Count; i++)
            {
                if (openLists[i].Count == 0) continue;
                // Several clips fit: take the closest when every other is at least 1.5 seconds farther off.
                var byDistance = openLists[i].OrderBy(c => Math.Abs(clipSeconds[c] - entries[i].Item2)).ToList();
                if (byDistance.Count > 1 && Math.Abs(clipSeconds[byDistance[1]] - entries[i].Item2) <
                        Math.Abs(clipSeconds[byDistance[0]] - entries[i].Item2) + 1.5) continue;
                int clip = byDistance[0];
                // A clip that fits several entries goes to one that is at least two seconds closer than the rest.
                double distance = Math.Abs(clipSeconds[clip] - entries[i].Item2);
                if (taken.Contains(clip) || sparse.Contains(i) || Enumerable.Range(0, entries.Count).Any(other => other != i &&
                        openLists[other].Contains(clip) && Math.Abs(clipSeconds[clip] - entries[other].Item2) < distance + 2))
                    continue;
                picked[i] = clip;
                taken.Add(clip);
                changed = true;
            }
            foreach (var group in groups.Where(group => group.Count > 1 && group.Any(entry => picked[entry] < 0)))
            {
                var runs = new List<int[]>();
                foreach (int first in open(group[0]).Concat(picked[group[0]] >= 0 ? new[] { picked[group[0]] } : new int[0]))
                {
                    if (clipTitles[first] < 0) continue;
                    var run = new int[group.Count];
                    bool whole = true;
                    for (int k = 0; k < group.Count && whole; k++)
                    {
                        int entry = group[k];
                        int clip = Enumerable.Range(0, clipTitles.Count).Where(index =>
                            clipTitles[index] == clipTitles[first] + k && clipDiscs[index] == clipDiscs[first])
                            .DefaultIfEmpty(-1).First();
                        whole = clip >= 0 && (picked[entry] == clip || (picked[entry] < 0 && open(entry).Contains(clip)));
                        run[k] = clip;
                    }
                    if (whole) runs.Add(run);
                }
                if (runs.Count != 1) continue;
                for (int k = 0; k < group.Count; k++)
                {
                    if (picked[group[k]] >= 0) continue;
                    picked[group[k]] = runs[0][k];
                    taken.Add(runs[0][k]);
                    changed = true;
                }
            }
        }
        return picked;
    }

    /// <summary>
    /// Finds play-alls: a clip whose length is the sum of a run of two or more clips on the same disc with
    /// consecutive MakeMKV title numbers, where the play-all's own title number is next to the run. Explorer
    /// truncates each length to whole seconds, so the sum may fall short by up to a second per chapter, but it
    /// may not exceed the play-all by more than a second. Returns play-all clip → its chapter clips.
    /// </summary>
    public static Dictionary<int, List<int>> FindPlayAlls(IList<int> clipDiscs, IList<double> clipSeconds, IList<int> clipTitles)
    {
        var found = new Dictionary<int, List<int>>();
        foreach (var disc in Enumerable.Range(0, clipSeconds.Count).Where(clip => clipTitles[clip] >= 0).GroupBy(clip => clipDiscs[clip]))
        {
            var ordered = disc.OrderBy(clip => clipTitles[clip]).ToList();
            for (int start = 0; start < ordered.Count; start++)
            {
                double sum = clipSeconds[ordered[start]];
                for (int end = start + 1; end < ordered.Count && clipTitles[ordered[end]] == clipTitles[ordered[end - 1]] + 1; end++)
                {
                    sum += clipSeconds[ordered[end]];
                    var run = ordered.GetRange(start, end - start + 1);
                    if (sum < 60) continue;
                    int before = clipTitles[ordered[start]] - 1, after = clipTitles[ordered[end]] + 1;
                    foreach (int whole in ordered.Where(clip => (clipTitles[clip] == before || clipTitles[clip] == after) &&
                        !found.ContainsKey(clip) && sum - clipSeconds[clip] <= 1 && clipSeconds[clip] - sum <= run.Count + 2))
                        found[whole] = run;
                }
            }
        }
        return found;
    }

    /// <summary>
    /// Parses a listing against the loaded clips: works out which listed disc each loaded disc folder holds, then
    /// numbers the entries by folder. Entries on listed discs with no loaded folder are left out.
    /// </summary>
    public static List<Tuple<int, int, string>> ParseForClips(string listing, int defaultDisc,
        Dictionary<Tuple<int, string, int>, List<int>> groups, Dictionary<int, int> introductions,
        IList<int> clipDiscs, IList<double> clipSeconds)
    {
        var listed = ParseExtraTimes(listing, defaultDisc, new Dictionary<Tuple<int, string, int>, List<int>>(),
            new Dictionary<int, int>());
        return ParseExtraTimes(listing, defaultDisc, groups, introductions, MapDiscs(listed, clipDiscs, clipSeconds));
    }

    /// <summary>
    /// Pairs each loaded disc folder with at most one listed disc so that the most listed runtimes have a clip within
    /// two seconds; ties keep folders on the disc of the same number. Lets a lone disc three, or discs added out of
    /// order, match the right part of the listing. Returns listed disc → folder disc.
    /// </summary>
    public static Dictionary<int, int> MapDiscs(List<Tuple<int, int, string>> entries, IList<int> clipDiscs, IList<double> clipSeconds)
    {
        var listedDiscs = entries.Select(entry => entry.Item1).Where(disc => disc > 0).Distinct().OrderBy(disc => disc).ToList();
        var folders = clipDiscs.Where(disc => disc > 0).Distinct().OrderBy(disc => disc).ToList();
        var fits = new Dictionary<Tuple<int, int>, int>();
        foreach (int listed in listedDiscs)
            foreach (int folder in folders)
                fits[Tuple.Create(listed, folder)] = entries.Count(entry => entry.Item1 == listed &&
                    Enumerable.Range(0, clipSeconds.Count).Any(clip => clipDiscs[clip] == folder && Math.Abs(clipSeconds[clip] - entry.Item2) <= 2));
        var best = new Dictionary<int, int>();
        long bestScore = -1;
        var current = new Dictionary<int, int>();
        Action<int, long> search = null;
        search = (index, score) => {
            if (index == folders.Count)
            {
                if (score > bestScore) { bestScore = score; best = new Dictionary<int, int>(current); }
                return;
            }
            int folder = folders[index];
            search(index + 1, score);
            foreach (int listed in listedDiscs.Where(disc => !current.ContainsKey(disc)))
            {
                current[listed] = folder;
                search(index + 1, score + fits[Tuple.Create(listed, folder)] * 1000L + (listed == folder ? 1 : 0));
                current.Remove(listed);
            }
        };
        search(0, 0);
        return best;
    }

    public static List<Tuple<int, int, string>> ParseExtraTimes(string listing, int disc,
        Dictionary<Tuple<int, string, int>, List<int>> groups, Dictionary<int, int> introductions,
        IDictionary<int, int> discMap = null)
    {
        string[] discNames = { "ONE", "TWO", "THREE", "FOUR", "FIVE", "SIX", "SEVEN", "EIGHT", "NINE", "TEN" };
        var entries = new List<Tuple<int, int, string>>();
        string group = "", untimed = "";
        int groupStart = 0;
        foreach (string raw in Regex.Split(System.Net.WebUtility.HtmlDecode(listing), @"\r\n|\n|\r"))
        {
            string line = raw.Trim().TrimEnd('\\', ' ').Trim('*').Trim();
            var heading = Regex.Match(line, @"^DISC\s+([A-Z]+|\d+)\s*(?:[-\u2013\u2014:].*)?$", RegexOptions.IgnoreCase);
            if (heading.Success)
            {
                string number = heading.Groups[1].Value;
                if (!int.TryParse(number, out disc)) disc = Array.IndexOf(discNames, number.ToUpperInvariant()) + 1;
                int folder;
                if (discMap != null) disc = discMap.TryGetValue(disc, out folder) ? folder : 0;
                group = untimed = "";
                continue;
            }
            bool nested = line.StartsWith("-") || line.StartsWith(@"\-");
            line = line.TrimStart('\\', '-', '*', ' ');
            if (!nested) group = "";
            if (line.EndsWith(":"))
            {
                // "Deleted Scenes (Play All - 26:03):" names the group; the Play All runtime is not part of it.
                group = Regex.Replace(line.TrimEnd(':'), @"\s*\(\s*Play All\b[^()]*\)\s*$", "", RegexOptions.IgnoreCase);
                groupStart = entries.Count;
                continue;
            }
            // Chapter numbers such as "1. - Alternate Beginning" or "10. Taking Diego Down".
            line = Regex.Replace(line, @"^\d{1,3}\.\s*(?:-\s*)?(?=\S)", "");
            // The runtime ends the line or precedes another bracket, or an optional track as in
            // "Blood Vision (2:16) with optional Ridley Scott commentary".
            var time = Regex.Match(line, @"\((?:(\d{1,2}):)?(\d{1,3}):([0-5]\d)\)(?=\s*(?:\(|$|with\s+optional\b))",
                RegexOptions.IgnoreCase);
            // An untimed line followed by "- " parts also names a group, as "Bonus trailers" does.
            if (nested && group.Length == 0 && untimed.Length > 0)
            {
                group = untimed;
                groupStart = entries.Count;
            }
            if (!nested) untimed = time.Success ? "" : line;
            if (disc <= 0 || !time.Success) continue;
            int hours;
            int.TryParse(time.Groups[1].Value, out hours);
            int seconds = hours * 3600 + int.Parse(time.Groups[2].Value) * 60 + int.Parse(time.Groups[3].Value);
            string name = line.Substring(0, time.Index).Trim();
            if (name.Length == 0) continue;
            if (nested && group.Length > 0) name = group + " - " + name;
            name = CleanExtraName(name);
            if (name.Length == 0) continue;
            if (nested && group.Length > 0)
            {
                var key = Tuple.Create(disc, group, groupStart);
                if (!groups.ContainsKey(key)) groups.Add(key, new List<int>());
                groups[key].Add(entries.Count);
            }
            var intro = Regex.Match(line.Substring(time.Index + time.Length),
                @"\(\s*with\b[^()]*\bintro(?:duction)?\b[^()]*?\b(\d{1,3})[:.]([0-5]\d)\s*\)",
                RegexOptions.IgnoreCase);
            if (intro.Success)
                introductions.Add(entries.Count, int.Parse(intro.Groups[1].Value) * 60 + int.Parse(intro.Groups[2].Value));
            entries.Add(Tuple.Create(disc, seconds, name));
        }
        return entries;
    }
}

public sealed class MatchResult
{
    /// <summary>Timed entries: disc folder, listed seconds, name.</summary>
    public List<Tuple<int, int, string>> Entries;
    /// <summary>Listed groups (disc, group name, first entry) → their entry indexes.</summary>
    public readonly Dictionary<Tuple<int, string, int>, List<int>> Groups = new Dictionary<Tuple<int, string, int>, List<int>>();
    /// <summary>Entry index → seconds of the introduction the listing says plays before it.</summary>
    public readonly Dictionary<int, int> Introductions = new Dictionary<int, int>();
    /// <summary>Clip index per entry, or -1.</summary>
    public int[] Picked;
    /// <summary>Clip indexes within two seconds, per entry.</summary>
    public List<List<int>> Candidates;
}
