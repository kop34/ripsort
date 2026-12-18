using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

public enum Review { Apply, Leave, Stop }

/// <summary>
/// One match for the user to confirm: a combined file with an introduction, a Play All compilation, or a listed
/// entry the automatic pass left open. On Apply, the UI names the candidate the user picked.
/// </summary>
public sealed class Proposal
{
    public string Title, Details, SuggestedName;
    /// <summary>The apply button's text, or null for the default.</summary>
    public string ApplyLabel;
    /// <summary>The runtime the candidates are compared with, in seconds.</summary>
    public double Expected;
    /// <summary>Closest first.</summary>
    public List<Clip> Candidates;
    /// <summary>Applying it marks other clips Skip.</summary>
    public bool Compilation;
}

/// <summary>
/// The steps after the automatic runtime pass. They work on the clips themselves, so any UI can show them.
/// </summary>
public static class MatchGuide
{
    /// <summary>The automatic pass's picks that matching may name, per entry, or null.</summary>
    public static Clip[] InitialChoices(MatchResult match, IList<Clip> eligible)
    {
        var choices = new Clip[match.Entries.Count];
        for (int i = 0; i < choices.Length; i++)
            if (match.Picked[i] >= 0 && eligible[match.Picked[i]].CanNameMatch(match.Entries[i].Item1))
                choices[i] = eligible[match.Picked[i]];
        return choices;
    }

    /// <summary>Names and categorizes the clips chosen for each entry.</summary>
    public static void ApplyChoices(MatchResult match, Clip[] choices)
    {
        for (int i = 0; i < choices.Length; i++)
        {
            if (choices[i] == null) continue;
            choices[i].Name = match.Entries[i].Item3;
            choices[i].Category = Listing.SuggestCategory(match.Entries[i].Item3);
        }
    }

    /// <summary>
    /// Offers, one at a time: files that combine a video with its listed introduction, Play All compilations of a
    /// listed group, then entries still unmatched that have a clip within six seconds. clips is every loaded clip in
    /// display order. review shows a proposal and, on Apply, names the chosen candidate; the clips that a combined file
    /// or compilation stands in for are then marked Skipped here. Stop ends the review.
    /// </summary>
    public static async Task GuideRemaining(IList<Clip> clips, MatchResult match, Clip[] choices, Func<Proposal, Task<Review>> review)
    {
        var entries = match.Entries;
        Func<int, List<Clip>> onDisc = disc => clips.Where(clip => clip.Disc == disc && clip.Seconds > 0).ToList();
        var handled = new HashSet<int>();
        foreach (var note in match.Introductions.OrderBy(item => item.Key))
        {
            var entry = entries[note.Key];
            var rows = onDisc(entry.Item1);
            int combined = entry.Item2 + note.Value;
            var candidates = rows.Where(row => row.CanNameMatch(entry.Item1) && !choices.Contains(row) &&
                Math.Abs(row.Seconds - combined) <= 6 &&
                !entries.Any(other => other.Item1 == entry.Item1 && Math.Abs(row.Seconds - other.Item2) <= 2))
                .OrderBy(row => Math.Abs(row.Seconds - combined)).ToList();
            if (candidates.Count == 0) continue;

            var covered = new List<Clip>();
            foreach (int seconds in new[] { entry.Item2, note.Value })
            {
                // Any competing listing or nearby rip leaves the standalone file for manual review.
                var nearby = rows.Where(row => row.CanCover && !candidates.Contains(row) &&
                    Math.Abs(row.Seconds - seconds) < 3).ToList();
                var standalone = seconds == entry.Item2 && choices[note.Key] != null
                    ? choices[note.Key] : nearby.Count == 1 ? nearby[0] : null;
                if (standalone != null && standalone.CanCover && !covered.Contains(standalone) &&
                    !choices.Where((row, index) => index != note.Key).Contains(standalone) &&
                    !entries.Where((other, index) => index != note.Key && other.Item1 == entry.Item1)
                        .Any(other => Math.Abs(standalone.Seconds - other.Item2) <= 6))
                    covered.Add(standalone);
            }
            string details = "Disc " + entry.Item1 + " · " + Listing.DisplayRuntime(entry.Item2) + " video + " +
                Listing.DisplayRuntime(note.Value) + " introduction = " + Listing.DisplayRuntime(combined) + "." +
                Environment.NewLine + (covered.Count == 0
                    ? "No standalone files could be identified confidently. Choosing the combined file will skip zero clips."
                    : "These standalone clips will be marked Skip:" + Environment.NewLine +
                        string.Join(Environment.NewLine, covered.Select(Describe)));
            var decision = await review(new Proposal {
                Title = "Possible video with introduction", Details = details,
                SuggestedName = entry.Item3 + " (with introduction)", Expected = combined, Candidates = candidates,
                Compilation = true,
                ApplyLabel = covered.Count > 0 ? "Use combined file and skip listed clips" : "Use combined file"
            });
            if (decision == Review.Stop) return;
            if (decision != Review.Apply) continue;
            foreach (var row in covered) row.Skipped = true;
            handled.Add(note.Key);
        }
        foreach (var group in match.Groups.Where(item => item.Value.Count > 1).OrderBy(item => item.Key.Item3))
        {
            int disc = group.Key.Item1;
            var rows = onDisc(disc);
            var members = FindGroupClips(group.Value, entries, rows, choices);
            if (members == null || members.Any(row => !row.CanCover)) continue;
            if (choices.Where((row, index) => row != null && !group.Value.Contains(index)).Any(members.Contains)) continue;
            double combined = members.Sum(row => row.Seconds);
            double longestMember = members.Max(row => row.Seconds);
            var candidates = rows.Where(row => !members.Contains(row) && !choices.Contains(row) && row.CanNameMatch(disc)
                && row.Seconds > longestMember && Math.Abs(row.Seconds - combined) <= 10
                && !entries.Any(entry => entry.Item1 == disc && Math.Abs(row.Seconds - entry.Item2) <= 6))
                .OrderBy(row => Math.Abs(row.Seconds - combined)).ToList();
            if (candidates.Count == 0) continue;
            string details = "Disc " + disc + " · Individual clips total " + Listing.DisplayRuntime(combined) +
                ". If you use the compilation, these clips will be marked Skip:" + Environment.NewLine +
                string.Join(Environment.NewLine, members.Select(Describe));
            var decision = await review(new Proposal {
                Title = "Possible Play All compilation", Details = details,
                SuggestedName = Listing.CleanExtraName(group.Key.Item2 + " - Play All"), Expected = combined,
                Candidates = candidates, Compilation = true
            });
            if (decision == Review.Stop) return;
            if (decision != Review.Apply) continue;
            foreach (var row in members) row.Skipped = true;
            foreach (int index in group.Value) handled.Add(index);
        }

        for (int i = 0; i < entries.Count; i++)
        {
            if (handled.Contains(i) || choices[i] != null) continue;
            var entry = entries[i];
            var rows = onDisc(entry.Item1);
            if (rows.Any(row => row.Name == entry.Item3 && Math.Abs(row.Seconds - entry.Item2) <= 6))
                continue;
            var candidates = rows
                .Where(row => !choices.Contains(row) && row.CanNameMatch(entry.Item1)
                    && Math.Abs(row.Seconds - entry.Item2) <= 6)
                .OrderBy(row => Math.Abs(row.Seconds - entry.Item2)).ToList();
            if (candidates.Count == 0) continue;
            string details = "Disc " + entry.Item1 + " · Listed runtime " + Listing.DisplayRuntime(entry.Item2) +
                Environment.NewLine + entry.Item3;
            if (await review(new Proposal {
                    Title = "Review remaining matches", Details = details, SuggestedName = entry.Item3,
                    Expected = entry.Item2, Candidates = candidates
                }) == Review.Stop) return;
        }
    }

    private static string Describe(Clip clip)
    {
        return clip.Source + "  " + Listing.DisplayRuntime(clip.Seconds) + "  " + clip.Name;
    }

    private static List<Clip> FindGroupClips(List<int> indices, List<Tuple<int, int, string>> entries,
        List<Clip> rows, Clip[] choices)
    {
        var options = indices.Select(index => rows.Where(row => row.CanCover
            && Math.Abs(row.Seconds - entries[index].Item2) < 3
            && (choices[index] == null || choices[index] == row)).ToList()).ToList();
        if (options.Any(list => list.Count == 0)) return null;
        var pool = options.SelectMany(list => list).Distinct().ToList();
        if (pool.Count == indices.Count)
        {
            var assigned = new Dictionary<Clip, int>();
            for (int index = 0; index < options.Count; index++)
                if (!AssignGroupClip(index, options, assigned, new HashSet<Clip>())) return null;
            return pool;
        }
        // MakeMKV's consecutive title numbers can distinguish neighboring groups with similar runtimes.
        var byTitle = pool.Where(row => row.Title >= 0).GroupBy(row => row.Title)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.First());
        var runs = new List<List<Clip>>();
        foreach (int start in byTitle.Keys)
        {
            var run = new List<Clip>();
            for (int i = 0; i < options.Count; i++)
            {
                Clip row;
                if (!byTitle.TryGetValue(start + i, out row) || !options[i].Contains(row)) break;
                run.Add(row);
            }
            if (run.Count == options.Count) runs.Add(run);
        }
        return runs.Count == 1 ? runs[0] : null;
    }

    private static bool AssignGroupClip(int index, List<List<Clip>> options,
        Dictionary<Clip, int> assigned, HashSet<Clip> visited)
    {
        foreach (var row in options[index])
        {
            if (!visited.Add(row)) continue;
            int previous;
            if (assigned.TryGetValue(row, out previous) && !AssignGroupClip(previous, options, assigned, visited)) continue;
            assigned[row] = index;
            return true;
        }
        return false;
    }
}
