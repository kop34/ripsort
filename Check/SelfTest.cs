using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static Listing;

/// <summary>Checks export layout, listing parsing and matching. Throws on the first failure.</summary>
internal static class SelfTest
{
    public static void Run()
    {
        Export();
        DiscHeadings();
        Releases();
        PlayAllProposal();
        MkvDuration();
        NameRules();
    }

    private static void MkvDuration()
    {
        // ID bytes, then a one-byte size (under 127 bytes of data), then the data.
        Func<string, byte[], byte[]> element = (id, data) => Convert.FromHexString(id)
            .Concat(new[] { (byte)(0x80 | data.Length) }).Concat(data).ToArray();
        Func<double, byte[]> bigEndian = value => BitConverter.GetBytes(value).Reverse().ToArray();
        var info = element("1549A966", element("5741", System.Text.Encoding.ASCII.GetBytes("Rip Sort self-test"))
            .Concat(element("2AD7B1", Convert.FromHexString("0F4240")))   // 1,000,000 ns per unit
            .Concat(element("4489", bigEndian(226048))).ToArray());     // 226,048 ms
        var file = element("1A45DFA3", element("4282", System.Text.Encoding.ASCII.GetBytes("matroska")))
            .Concat(Convert.FromHexString("1853806701FFFFFFFFFFFFFF"))      // segment of unknown size
            .Concat(element("114D9B74", new byte[10]))                       // seek head, skipped
            .Concat(info)
            .Concat(element("1F43B675", new byte[4])).ToArray();
        if (Mkv.ReadDuration(new MemoryStream(file)) != TimeSpan.FromMilliseconds(226048))
            throw new Exception("The MKV duration was not read from the segment info.");
        if (Mkv.ReadDuration(new MemoryStream(new byte[64])) != TimeSpan.Zero)
            throw new Exception("A file that is not Matroska did not report zero.");
    }

    private static void NameRules()
    {
        if (OperatingSystem.IsWindows() &&
            !Platform.InvalidNameChars.OrderBy(c => c).SequenceEqual(Path.GetInvalidFileNameChars().OrderBy(c => c)))
            throw new Exception("The file name rules no longer match Windows.");
        if (CleanExtraName("Into the Arena: Ali vs. Frazier?") != "Into the Arena - Ali vs. Frazier")
            throw new Exception("An extra name was not cleaned for Windows.");
    }

    private static void Export()
    {
        string root = Path.Combine(Path.GetTempPath(), "DiscOrganizerTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string source = Path.Combine(root, "source.mkv");
            File.WriteAllText(source, "test");
            string discTwo = Directory.CreateDirectory(Path.Combine(root, "Disc 2")).FullName;
            string discThree = Directory.CreateDirectory(Path.Combine(root, "Disc 3")).FullName;
            string featurette = Path.Combine(discTwo, "source.mkv");
            string interview = Path.Combine(discThree, "source.mkv");
            File.WriteAllText(featurette, "featurette");
            File.WriteAllText(interview, "interview");
            var clips = new[] {
                new Clip { Path = source, Name = "source", Category = "Main feature" },
                new Clip { Path = featurette, Name = "Making of", Category = "featurettes" },
                new Clip { Path = interview, Name = "Cast interview", Category = "interviews" },
                new Clip { Path = source, Name = "Studio logo", Category = "Main feature", Skipped = true }
            };
            var plan = new ExportPlan(root, "Example (2001)", clips);
            long bytes;
            ulong? available;
            if (plan.Check(root, out bytes, out available).Count != 0 || bytes != 23 || !available.HasValue)
                throw new Exception("Export preflight did not report the expected size and available space.");
            var missing = new ExportPlan(root, "Missing", new[] { new Clip { Path = Path.Combine(root, "missing.mkv"), Name = "Missing" } });
            if (missing.Check(root, out bytes, out available).Count != 1)
                throw new Exception("Export preflight did not report the missing source.");
            plan.Copy(root, new Progress<string>());
            string movie = Path.Combine(root, "Example (2001)");
            if (File.ReadAllText(Path.Combine(movie, "Example (2001).mkv")) != "test" ||
                File.ReadAllText(Path.Combine(movie, "featurettes", "Making of.mkv")) != "featurette" ||
                File.ReadAllText(Path.Combine(movie, "interviews", "Cast interview.mkv")) != "interview" ||
                Directory.GetFiles(movie, "*.mkv", SearchOption.AllDirectories).Length != 3 || !clips.All(clip => File.Exists(clip.Path)))
                throw new Exception("Export verification failed.");
            if (plan.Check(root, out bytes, out available).Count != 3)
                throw new Exception("Expected the second export to report three collisions.");
            Func<string, string, string> single = (folder, label) => Path.GetFileName(new ExportPlan(root, folder,
                new[] { new Clip { Path = source, Name = label, Category = "Main feature" } }).Files[0].Value);
            if (single("Gladiator (2000)", "Disc 1 - source (2)") != "Gladiator (2000).mkv" ||
                single("Gladiator (2000)", "Extended Edition") != "Gladiator (2000) - Extended Edition.mkv" ||
                single("Gladiator (2000)", "Gladiator (2000) - Extended Edition") != "Gladiator (2000) - Extended Edition.mkv" ||
                single("Gladiator (2000) [imdbid-tt0172495]", "Gladiator (2000) - Extended Edition") !=
                    "Gladiator (2000) [imdbid-tt0172495] - Extended Edition.mkv" ||
                single("Gladiator (2000)", "gladiator (2000)") != "Gladiator (2000).mkv")
                throw new Exception("A single main feature did not keep its typed version label.");
            string versionFolder = "Clerks (1994) [imdbid-tt0109445]";
            var versions = new[] {
                new Clip { Path = source, Name = "01 Theatrical Cut", Category = "Main feature" },
                new Clip { Path = featurette, Name = "02 IFFM Cut", Category = "Main feature" },
                clips[2]
            };
            var versionPlan = new ExportPlan(root, versionFolder, versions);
            versionPlan.Copy(root, new Progress<string>());
            string versionDestination = Path.Combine(root, versionFolder);
            if (File.ReadAllText(Path.Combine(versionDestination, versionFolder + " - 01 Theatrical Cut.mkv")) != "test" ||
                File.ReadAllText(Path.Combine(versionDestination, versionFolder + " - 02 IFFM Cut.mkv")) != "featurette" ||
                !File.Exists(Path.Combine(versionDestination, "interviews", "Cast interview.mkv")))
                throw new Exception("Multiple-version export verification failed.");
            versions[1].Name = "01 theatrical cut";
            try { new ExportPlan(root, versionFolder, versions); }
            catch (IOException) { return; }
            throw new Exception("Expected duplicate version labels to report a collision.");
        }
        finally { Directory.Delete(root, true); }
    }

    private static void DiscHeadings()
    {
        const string listing = @"DISC ONE
* The Film - Extended Version part 1 (101:18)
DISC TWO:
* The Film - Extended Version part 2 (117:29)
**DISC THREE - ""The Appendices Part One - From Book to Vision""** \
Introduction (by Peter Jackson) (1:17)
New Zealand as Middle-Earth:
\- Weathertop (1:21)
DISC FOUR - ""The Appendices Part Two - From Vision to Reality""
Introduction (by Elijah Wood) (0:28)
Disc 5: Bonus Features
Trailer (2:00)";
        var entries = ParseExtraTimes(listing, 0, new Dictionary<Tuple<int, string, int>, List<int>>(),
            new Dictionary<int, int>());
        var expected = new[] {
            Tuple.Create(1, 6078, "The Film - Extended Version part 1"),
            Tuple.Create(2, 7049, "The Film - Extended Version part 2"),
            Tuple.Create(3, 77, "Introduction (by Peter Jackson)"),
            Tuple.Create(3, 81, "New Zealand as Middle-Earth - Weathertop"),
            Tuple.Create(4, 28, "Introduction (by Elijah Wood)"),
            Tuple.Create(5, 120, "Trailer")
        };
        if (!entries.SequenceEqual(expected))
            throw new Exception("Timed extras were not parsed under the expected disc headings.");
    }

    private static void Releases()
    {
        // A whole page as copied from a browser: jump links, then releases, then a cuts summary.
        const string page = @"    [R2 Denmark - Swedish Film](https://example.invalid/#1)
    [R2 United Kingdom - Entertainment In Video](https://example.invalid/#2)


    R2 Denmark - Swedish Film
    Commentaries:
    Audio commentary with the director - and a guest
    Extras:
    Deleted scenes
    Theatrical trailer
    Subtitles:
    Danish


    R2 United Kingdom - Entertainment In Video
    Extras:
    Deleted Scenes (Play All - 4:03):
    - 1. - Alternate Beginning (2:32)
    - 10. Taking Diego Down (1:31)
    Theatrical trailer (2:10)
    Cast and Crew:
    - Johnny Depp - George Jung (4 text pages)
    Aspect Ratio:
    2.35:1

    CUTS:
        R2 United Kingdom- Entertainment In Video - No cuts (118:20 PAL)";
        var releases = SplitReleases(page);
        if (releases.Count != 2 || releases[0].Item1 != "R2 Denmark - Swedish Film" ||
            releases[1].Item1 != "R2 United Kingdom - Entertainment In Video")
            throw new Exception("Releases were not split from a pasted page.");
        var edition = SplitReleases("\n    R2 United Kingdom - Universal Pictures\n    3 Disc Extended Special Edition\n    Extras:\n    Trailer (1:00)\n");
        if (edition.Count != 1 || edition[0].Item1 != "R2 United Kingdom - Universal Pictures - 3 Disc Extended Special Edition")
            throw new Exception("The edition line was not added to the release name.");
        if (PickRelease(new[] { "R2 Germany - Universal", "R2 United Kingdom - Universal", "R2 Scandinavia - Universal" },
                new[] { 5, 5, 5 }, ParsePreferred("Scandinavia, United Kingdom")) != 2 ||
            PickRelease(new[] { "R2 Germany - Universal", "R2 Scandinavia - Universal" }, new[] { 6, 5 }, new[] { "Scandinavia" }) != 0)
            throw new Exception("Preferred countries did not break ties, or overrode a better fit.");
        var groups = new Dictionary<Tuple<int, string, int>, List<int>>();
        var uk = ParseExtraTimes(releases[1].Item2, 1, groups, new Dictionary<int, int>());
        var expected = new[] {
            Tuple.Create(1, 152, "Deleted Scenes - Alternate Beginning"),
            Tuple.Create(1, 91, "Deleted Scenes - Taking Diego Down"),
            Tuple.Create(1, 130, "Theatrical trailer")
        };
        if (!uk.SequenceEqual(expected) || groups.Count != 1)
            throw new Exception("Play All headings or chapter numbers were not cleaned from extra names.");
        if (ParseExtraTimes(releases[0].Item2, 1, groups, new Dictionary<int, int>()).Count != 0)
            throw new Exception("A release without runtimes produced timed entries.");

        // Each group member has two clips of its runtime; only titles 1 and 2 are consecutive.
        List<List<int>> candidates;
        var picked = MatchByRuntime(uk, groups.Values.ToList(), new[] { 1, 1, 1, 1, 1 },
            new double[] { 152, 152, 91, 91, 130 }, new[] { 1, 9, 2, 5, 20 }, out candidates);
        if (!picked.SequenceEqual(new[] { 0, 2, 4 }))
            throw new Exception("Title-number runs did not resolve clips with the same runtime.");
    }

    private static void PlayAllProposal()
    {
        // Three listed deleted scenes, ripped as titles 1-3, and title 4 that plays them all.
        const string listing = "Deleted Scenes:\n- Car Park (1:40)\n- Rooftop (2:05)\n- Ending (0:55)\n";
        var clips = new[] { 100, 125, 55, 281 }.Select((seconds, index) => new Clip {
            Path = Path.Combine(Path.GetTempPath(), "title_t0" + (index + 1) + ".mkv"),
            Source = "Disc 1 / title_t0" + (index + 1) + ".mkv",
            Duration = TimeSpan.FromSeconds(seconds),
            Name = "title_t0" + (index + 1)
        }).ToList();
        var match = AutoMatch(listing, 1, clips);
        var choices = MatchGuide.InitialChoices(match, clips);
        if (!choices.SequenceEqual(clips.Take(3)))
            throw new Exception("The listed scenes were not matched to their own clips.");
        MatchGuide.ApplyChoices(match, choices);
        var proposals = new List<Proposal>();
        MatchGuide.GuideRemaining(clips, match, choices, proposal => {
            proposals.Add(proposal);
            proposal.Candidates[0].Name = proposal.SuggestedName;
            return System.Threading.Tasks.Task.FromResult(Review.Apply);
        }).GetAwaiter().GetResult();
        if (proposals.Count != 1 || proposals[0].Title != "Possible Play All compilation" ||
            proposals[0].Candidates.Count != 1 || clips[3].Name != "Deleted Scenes - Play All" ||
            !clips.Take(3).All(clip => clip.Skipped) || clips[3].Skipped || clips[0].Name != "Deleted Scenes - Car Park")
            throw new Exception("The Play All compilation was not offered, or did not skip its scenes.");
    }
}
