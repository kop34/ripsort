using System;
using System.IO;
using System.Text.RegularExpressions;

/// <summary>One ripped MKV and how the user has classified it.</summary>
public sealed class Clip
{
    /// <summary>The categories a clip can have, in the order the app lists them. The rest are Jellyfin extras folders.</summary>
    public static readonly string[] Categories = {
        "Main feature", "extras", "behind the scenes", "deleted scenes", "interviews",
        "scenes", "samples", "shorts", "featurettes", "clips", "other", "trailers"
    };

    public string Path;
    /// <summary>Where the clip came from, as listed: "Disc 2 / title_t03.mkv".</summary>
    public string Source;
    public TimeSpan Duration;
    public string Name;
    public string Category = "extras";
    public bool Skipped;
    public int LoadOrder;

    public double Seconds { get { return Duration.TotalSeconds; } }

    /// <summary>The disc folder's number in load order, from Source, or 0.</summary>
    public int Disc
    {
        get
        {
            var disc = Regex.Match(Source ?? "", @"^Disc (\d+) / ");
            return disc.Success ? int.Parse(disc.Groups[1].Value) : 0;
        }
    }

    /// <summary>MakeMKV's title number from a name such as "title_t03", or -1.</summary>
    public int Title
    {
        get
        {
            var match = Regex.Match(System.IO.Path.GetFileNameWithoutExtension(Path ?? ""), @"_t(\d+)$", RegexOptions.IgnoreCase);
            int value;
            return int.TryParse(match.Groups[1].Value, out value) ? value : -1;
        }
    }

    /// <summary>Whether a compilation or combined file may stand in for this clip, marking it Skip.</summary>
    public bool CanCover { get { return Category != "Main feature" && !Skipped; } }

    /// <summary>Whether matching may name this clip: an uncategorized extra still named after its file.</summary>
    public bool CanNameMatch(int disc)
    {
        string original = System.IO.Path.GetFileNameWithoutExtension(Path);
        string current = Name ?? "";
        string generated = "Disc " + disc + " - " + original;
        return !Skipped && Category == "extras" &&
            (current == original || Regex.IsMatch(current, "^" + Regex.Escape(generated) + @"(?: \(\d+\))?$"));
    }
}
