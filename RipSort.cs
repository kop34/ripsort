using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using System.Xml.Linq;

[assembly: System.Reflection.AssemblyTitle("Rip Sort")]
[assembly: System.Reflection.AssemblyProduct("Rip Sort")]

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--self-test")
        {
            ExportPlan.SelfTest();
            Organizer.SelfTestDiscHeadings();
            return;
        }
        if (args.Length == 2 && args[0] == "--eval")
        {
            Environment.ExitCode = CaseEval.Run(args[1]);
            return;
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new Organizer());
    }
}

internal sealed class Clip
{
    public string Path;
    public TimeSpan Duration;
    public string Name;
    public string Category = "extras";
    public bool Skipped;
    public int LoadOrder;
}

internal sealed class ExportPlan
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
            ulong usable, total, free;
            if (GetDiskFreeSpaceEx(directory.TrimEnd('\\') + "\\", out usable, out total, out free))
            {
                available = usable;
                if (usable < (ulong)bytes) issues.Add("There is insufficient space at the destination.");
            }
        }
        return issues;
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
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || reserved.Contains(stem) || device)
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

    public static void SelfTest()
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
}

internal sealed class Organizer : Form
{
    private const string DefaultRipFolder = @"C:\video";
    private static readonly Color Canvas = Color.FromArgb(16, 17, 19);
    private static readonly Color Surface = Color.FromArgb(32, 33, 36);
    private static readonly Color Border = Color.FromArgb(57, 58, 61);
    private static readonly Color Ink = Color.FromArgb(243, 240, 233);
    private static readonly Color Gold = Color.FromArgb(218, 169, 48);
    private static readonly Color Selected = Color.FromArgb(82, 61, 23);
    private static readonly Color SkippedInk = Color.FromArgb(150, 150, 150);
    private const int SkipColumn = 4;
    private static readonly Dictionary<Keys, string> CategoryShortcuts = new Dictionary<Keys, string> {
        { Keys.F, "featurettes" }, { Keys.M, "Main feature" }, { Keys.E, "extras" },
        { Keys.B, "behind the scenes" }, { Keys.D, "deleted scenes" }, { Keys.O, "other" },
        { Keys.I, "interviews" }, { Keys.N, "scenes" }, { Keys.A, "samples" }, { Keys.H, "shorts" },
        { Keys.C, "clips" }, { Keys.T, "trailers" }
    };
    private readonly TextBox movie = new TextBox { Dock = DockStyle.Fill };
    private readonly DataGridView grid = new DataGridView {
        Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false, RowHeadersVisible = false, MultiSelect = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, BackgroundColor = Color.White,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
    };
    private readonly Label status = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Button open = new Button { Text = "Open rip folder", AutoSize = true };
    private readonly Button addDisc = new Button { Text = "Add disc folder", AutoSize = true, Enabled = false };
    private readonly Button matchExtras = new Button { Text = "Match pasted extras", AutoSize = true, Enabled = false };
    private readonly Button categorize = new Button { Text = "Auto-categorize", AutoSize = true, Enabled = false };
    private readonly Button resume = new Button { Text = "Resume draft", AutoSize = true };
    private readonly Button reset = new Button { Text = "Reset", AutoSize = true, Enabled = false, Anchor = AnchorStyles.Top | AnchorStyles.Right };
    private readonly HashSet<string> discFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private readonly Button export = new Button { Text = "Review and export", AutoSize = true, Enabled = false };
    private readonly FlowLayoutPanel playback = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
    private readonly string vlc = new[] {
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
    }.Where(folder => !string.IsNullOrEmpty(folder))
     .Select(folder => Path.Combine(folder, "VideoLAN", "VLC", "vlc.exe")).FirstOrDefault(File.Exists);
    private string sourceFolder;
    private bool busy;
    private readonly string draftPath;
    private Guid draftId = Guid.NewGuid();
    private string DraftDirectory { get { return Path.Combine(Path.GetDirectoryName(draftPath), "movies"); } }
    private string ExportPreference { get { return Path.Combine(Path.GetDirectoryName(draftPath), "export-folder.txt"); } }
    private string PreferredReleases { get { return Path.Combine(Path.GetDirectoryName(draftPath), "preferred-countries.txt"); } }
    private readonly Timer draftTimer = new Timer { Interval = 700 };
    // What the last applied match started from: the pasted text, the release and preferred countries it used, the
    // names it listed and what the automatic pass picked. The dev build writes these out as a test case.
    private string lastListing, lastRelease, lastPrefer;
    private HashSet<string> lastListedNames;
    private Dictionary<Clip, string> lastAutoMatch;

    public Organizer(string draftFile = null)
    {
        // Keep the existing storage location so drafts and export preferences carry over.
        draftPath = draftFile ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "JellyfinDiscOrganizer", "draft.xml");
        Text = "Rip Sort";
        ClientSize = new Size(1000, 575);
        MinimumSize = new Size(720, 410);
        StartPosition = FormStartPosition.CenterScreen;
        // Open maximized; restoring falls back to the centered size above.
        WindowState = FormWindowState.Maximized;
        Font = new Font("Segoe UI", 10);
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Canvas;
        ForeColor = Ink;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        var logo = new PictureBox { Image = Icon.ToBitmap(), SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(56, 56) };
        using (var logoStream = typeof(Organizer).Assembly.GetManifestResourceStream("DiscLogo"))
        {
            if (logoStream != null)
            {
                using (var image = Image.FromStream(logoStream))
                {
                    logo.Image.Dispose();
                    logo.Image = new Bitmap(image);
                }
            }
        }
        logo.Disposed += delegate { logo.Image.Dispose(); };
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, RowCount = 1,
            Margin = new Padding(0, 0, 0, 8) };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.Controls.Add(logo, 0, 0);
        header.Controls.Add(new Label { Text = Text, AutoSize = true, Font = new Font(Font.FontFamily, 19, FontStyle.Bold),
            ForeColor = Gold, Margin = new Padding(8, 13, 0, 0) }, 1, 0);
        StyleButton(reset, false);
        reset.ForeColor = Color.FromArgb(181, 179, 174);
        header.Controls.Add(reset, 2, 0);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 1, RowCount = 7 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        toolbar.Controls.Add(open);
        toolbar.Controls.Add(addDisc);
        toolbar.Controls.Add(resume);
        toolbar.Controls.Add(matchExtras);
        toolbar.Controls.Add(categorize);
        toolbar.Controls.Add(export);
#if DEV
        var saveCase = new Button { Text = "Save test case", AutoSize = true };
        StyleButton(saveCase, false);
        saveCase.Click += delegate {
            try { status.Text = "Test case saved to " + SaveTestCase(); }
            catch (Exception error) { ShowError(error); }
        };
        toolbar.Controls.Add(saveCase);
#endif
        StyleButton(open, false);
        StyleButton(addDisc, false);
        StyleButton(resume, false);
        StyleButton(matchExtras, false);
        StyleButton(categorize, false);
        StyleButton(export, true);
        var title = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 };
        title.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        title.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        title.Controls.Add(new Label { Text = "Movie folder", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        title.Controls.Add(movie, 1, 0);
        movie.BackColor = Surface;
        movie.ForeColor = Ink;
        movie.BorderStyle = BorderStyle.FixedSingle;
        grid.BackgroundColor = Canvas;
        grid.GridColor = Border;
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
        grid.ColumnHeadersHeight = 34;
        grid.RowTemplate.Height = 29;
        grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle {
            BackColor = Surface, ForeColor = Gold, SelectionBackColor = Surface, SelectionForeColor = Gold
        };
        grid.DefaultCellStyle = new DataGridViewCellStyle {
            BackColor = Color.FromArgb(24, 25, 28), ForeColor = Ink, SelectionBackColor = Selected, SelectionForeColor = Ink
        };
        grid.AlternatingRowsDefaultCellStyle.BackColor = Surface;

        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Disc / Source file", ReadOnly = true, FillWeight = 38 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Runtime", ReadOnly = true, FillWeight = 13 });
        var category = new DataGridViewComboBoxColumn { HeaderText = "Category", FillWeight = 22, FlatStyle = FlatStyle.Flat,
            SortMode = DataGridViewColumnSortMode.Automatic };
        category.Items.AddRange("Main feature", "extras", "behind the scenes", "deleted scenes", "interviews",
            "scenes", "samples", "shorts", "featurettes", "clips", "other", "trailers");
        grid.Columns.Add(category);
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Extra name / version label",
            ToolTipText = "For multiple main features, enter a unique version label for each cut.",
            FillWeight = 27 });
        grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Skip", Width = 56,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None, SortMode = DataGridViewColumnSortMode.Automatic });

        var shortcuts = CategoryShortcuts.Select(item => item.Key + " " + item.Value).ToArray();
        var shortcutGuide = new Label { AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(5),
            BackColor = Surface, BorderStyle = BorderStyle.FixedSingle,
            Text = "Clip list shortcuts   ·   Space plays from start   ·   S toggles Skip\n" +
                string.Join("   ·   ", shortcuts.Take(6)) + "\n" + string.Join("   ·   ", shortcuts.Skip(6)) };

        playback.Controls.Add(new Label { Text = "Play selected clip", AutoSize = true, Padding = new Padding(0, 7, 5, 0) });
        AddPlaybackButton("Start", 0);
        AddPlaybackButton("25%", 0.25);
        AddPlaybackButton("50%", 0.5);
        AddPlaybackButton("75%", 0.75);
        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(toolbar, 0, 1);
        layout.Controls.Add(title, 0, 2);
        layout.Controls.Add(grid, 0, 3);
        layout.Controls.Add(playback, 0, 4);
        layout.Controls.Add(shortcutGuide, 0, 5);
        layout.Controls.Add(status, 0, 6);
        Controls.Add(layout);

        open.Click += delegate { OpenFolder(false); };
        addDisc.Click += delegate { OpenFolder(true); };
        resume.Click += delegate { ResumeDraft(); };
        reset.Click += delegate { ResetMovie(); };
        matchExtras.Click += delegate { MatchExtras(); };
        categorize.Click += delegate { CategorizeExtras(); };
        export.Click += async delegate { await Export(); };
        grid.SortCompare += delegate(object sender, DataGridViewSortCompareEventArgs args) {
            if (args.Column.Index != 1) return;
            var first = (Clip)grid.Rows[args.RowIndex1].Tag;
            var second = (Clip)grid.Rows[args.RowIndex2].Tag;
            args.SortResult = first.Duration.CompareTo(second.Duration);
            args.Handled = true;
        };
        grid.CellMouseClick += delegate(object sender, DataGridViewCellMouseEventArgs args) {
            if (args.Button != MouseButtons.Left || args.RowIndex < 0) return;
            var cell = grid.Rows[args.RowIndex].Cells[args.ColumnIndex];
            if (cell != grid.CurrentCell || cell.ReadOnly || args.ColumnIndex == SkipColumn) return;
            if (!grid.IsCurrentCellInEditMode && !grid.BeginEdit(true)) return;
            var editor = grid.EditingControl as TextBox;
            if (editor != null) editor.SelectAll();
            var dropdown = grid.EditingControl as ComboBox;
            if (dropdown != null) dropdown.DroppedDown = true;
        };
        grid.CellDoubleClick += delegate(object sender, DataGridViewCellEventArgs args) {
            if (args.RowIndex >= 0 && args.ColumnIndex == 0) Play(0);
        };
        grid.SelectionChanged += delegate { UpdatePlayback(); };
        grid.CurrentCellDirtyStateChanged += delegate {
            if (grid.IsCurrentCellDirty && (grid.CurrentCell is DataGridViewComboBoxCell || grid.CurrentCell is DataGridViewCheckBoxCell))
                grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        grid.CellFormatting += delegate(object sender, DataGridViewCellFormattingEventArgs args) {
            if (args.RowIndex < 0 || !IsSkipped(grid.Rows[args.RowIndex])) return;
            args.CellStyle.ForeColor = SkippedInk;
            args.CellStyle.SelectionForeColor = SkippedInk;
        };
        status.Text = "Open a folder containing the MKV files from one DVD.";
        try { RestoreDraft(); }
        catch (Exception error) { status.Text = "Could not restore draft. " + error.Message; }
        movie.TextChanged += delegate { ScheduleDraftSave(); };
        grid.CellValueChanged += delegate(object sender, DataGridViewCellEventArgs args) {
            if (args.RowIndex >= 0 && args.ColumnIndex == SkipColumn) grid.InvalidateRow(args.RowIndex);
            ScheduleDraftSave();
        };
        draftTimer.Tick += delegate {
            draftTimer.Stop();
            try { SaveDraft(); }
            catch (Exception error) { status.Text = "Could not save draft. " + error.Message; }
        };
        FormClosing += CloseWithDraft;
        Disposed += delegate { draftTimer.Dispose(); };
        UpdatePlayback();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (grid.Focused && grid.CurrentRow != null && (!grid.IsCurrentCellInEditMode || grid.CurrentCell is DataGridViewCheckBoxCell))
        {
            if (keyData == Keys.Space)
            {
                Play(0);
                return true;
            }
            if (keyData == Keys.S)
            {
                grid.CurrentRow.Cells[SkipColumn].Value = !IsSkipped(grid.CurrentRow);
                return true;
            }
            string category;
            if (CategoryShortcuts.TryGetValue(keyData, out category))
            {
                grid.CurrentRow.Cells[2].Value = category;
                return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void ScheduleDraftSave()
    {
        draftTimer.Stop();
        draftTimer.Start();
    }

    private void ResetMovie()
    {
        if (MessageBox.Show(this, "Clear this movie and discard its saved draft? Your MKVs and other movie drafts will stay on disk.",
            "Reset current movie", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        try
        {
            if (Directory.Exists(DraftDirectory))
                File.Delete(Path.Combine(DraftDirectory, draftId.ToString("N") + ".xml"));
            if (Directory.Exists(Path.GetDirectoryName(draftPath))) File.Delete(draftPath);
            grid.CancelEdit();
            grid.Rows.Clear();
            discFolders.Clear();
            movie.Clear();
            draftTimer.Stop();
            draftId = Guid.NewGuid();
            sourceFolder = null;
            SetBusy(false);
            UpdatePlayback();
            status.Text = "Current movie cleared. Open a rip folder to start again.";
        }
        catch (Exception error) { ShowError(error); }
    }

    private void SaveDraft()
    {
        if (grid.Rows.Count == 0) return;
        var draft = new XElement("draft", new XAttribute("movie", movie.Text), new XAttribute("id", draftId),
            new XAttribute("lastFolder", sourceFolder ?? ""),
            grid.Rows.Cast<DataGridViewRow>().OrderBy(row => ((Clip)row.Tag).LoadOrder).Select(row => {
                var clip = (Clip)row.Tag;
                return new XElement("clip",
                    new XAttribute("path", clip.Path),
                    new XAttribute("source", Convert.ToString(row.Cells[0].Value)),
                    new XAttribute("ticks", clip.Duration.Ticks),
                    new XAttribute("category", Convert.ToString(row.Cells[2].Value)),
                    new XAttribute("skipped", IsSkipped(row)),
                    new XAttribute("name", Convert.ToString(row.Cells[3].Value)));
            }));
        WriteDraft(draftPath, draft);
    }

    private static void WriteDraft(string path, XElement draft)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            draft.Save(temporary);
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        finally { File.Delete(temporary); }
    }

    private void RestoreDraft()
    {
        if (File.Exists(draftPath)) LoadDraft(XElement.Load(draftPath));
    }

    private void ArchiveDraft()
    {
        if (grid.Rows.Count == 0) return;
        if (!grid.EndEdit()) throw new InvalidOperationException("Finish editing the current clip first.");
        SaveDraft();
        WriteDraft(Path.Combine(DraftDirectory, draftId.ToString("N") + ".xml"), XElement.Load(draftPath));
    }

    private void ResumeDraft()
    {
        try
        {
            if (!Directory.Exists(DraftDirectory))
            {
                status.Text = "Other movie drafts appear here after you open a new movie.";
                return;
            }
            using (var dialog = new Form { Text = "Resume draft", StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(610, 340), Font = Font, BackColor = Canvas, ForeColor = Ink, Icon = Icon })
            {
                var list = new ListBox { Dock = DockStyle.Fill, BackColor = Surface, ForeColor = Ink, DisplayMember = "Key" };
                foreach (string path in Directory.GetFiles(DraftDirectory, "*.xml").OrderByDescending(File.GetLastWriteTime))
                {
                    if (Path.GetFileNameWithoutExtension(path) == draftId.ToString("N")) continue;
                    try
                    {
                        XElement draft = XElement.Load(path);
                        var clip = draft.Element("clip");
                        if (clip == null) continue;
                        string label = (string)draft.Attribute("movie") + "  ·  " + Path.GetDirectoryName((string)clip.Attribute("path"));
                        list.Items.Add(new KeyValuePair<string, XElement>(label, draft));
                    }
                    catch (System.Xml.XmlException) { }
                }
                if (list.Items.Count == 0)
                {
                    status.Text = "There are no other saved movie drafts.";
                    return;
                }
                var button = new Button { Text = "Resume selected movie", Dock = DockStyle.Bottom, AutoSize = true, DialogResult = DialogResult.OK };
                StyleButton(button, true);
                list.SelectedIndex = 0;
                dialog.Controls.Add(list);
                dialog.Controls.Add(button);
                dialog.AcceptButton = button;
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                ArchiveDraft();
                LoadDraft(((KeyValuePair<string, XElement>)list.SelectedItem).Value);
                SaveDraft();
            }
        }
        catch (Exception error) { ShowError(error); }
    }

    private void LoadDraft(XElement draft)
    {
        var categories = ((DataGridViewComboBoxColumn)grid.Columns[2]).Items;
        var clips = draft.Elements("clip").Select(entry => {
            string path = (string)entry.Attribute("path");
            string category = (string)entry.Attribute("category");
            bool legacySkip = category == "Skip";
            if (legacySkip) category = "extras";
            if (string.IsNullOrEmpty(Path.GetDirectoryName(path)) || !Path.IsPathRooted(path) ||
                category == null || !categories.Contains(category))
                throw new InvalidDataException("The saved draft contains an invalid clip.");
            return new KeyValuePair<string, Clip>((string)entry.Attribute("source"), new Clip {
                Path = path,
                Duration = TimeSpan.FromTicks((long)entry.Attribute("ticks")),
                Category = category,
                Skipped = legacySkip || ((bool?)entry.Attribute("skipped") ?? false),
                Name = (string)entry.Attribute("name") ?? ""
            });
        }).ToList();
        if (clips.Count == 0) return;
        if (!Guid.TryParse((string)draft.Attribute("id"), out draftId)) draftId = Guid.NewGuid();
        grid.Rows.Clear();
        discFolders.Clear();
        sourceFolder = (string)draft.Attribute("lastFolder");
        movie.Text = (string)draft.Attribute("movie") ?? "";
        foreach (var entry in clips)
        {
            discFolders.Add(Path.GetDirectoryName(entry.Value.Path));
            AddClipRow(entry.Key, entry.Value);
        }
        export.Enabled = true;
        addDisc.Enabled = true;
        matchExtras.Enabled = true;
        categorize.Enabled = true;
        reset.Enabled = true;
        UpdatePlayback();
        int missing = clips.Count(entry => !File.Exists(entry.Value.Path));
        status.Text = missing == 0
            ? string.Format("Restored draft with {0} clips from {1} disc folder(s).", clips.Count, discFolders.Count)
            : string.Format("Draft restored. {0} source files are unavailable. Reconnect the drive or restore the files before exporting.", missing);
    }

    private void CloseWithDraft(object sender, FormClosingEventArgs args)
    {
        if (busy) { args.Cancel = true; return; }
        if (!grid.EndEdit()) { args.Cancel = true; return; }
        try { SaveDraft(); }
        catch (Exception error)
        {
            if (args.CloseReason == CloseReason.WindowsShutDown) return;
            args.Cancel = MessageBox.Show(this, "Could not save your latest edits. Close anyway?\n\n" + error.Message,
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes;
        }
    }

    private void AddClipRow(string source, Clip clip)
    {
        clip.LoadOrder = grid.Rows.Count;
        int row = grid.Rows.Add(source, clip.Duration > TimeSpan.Zero
            ? clip.Duration.ToString(@"hh\:mm\:ss") : "Unknown", clip.Category, clip.Name, clip.Skipped);
        grid.Rows[row].Tag = clip;
    }

    private void AddPlaybackButton(string label, double fraction)
    {
        var button = new Button { Text = label, AutoSize = true, Tag = fraction };
        StyleButton(button, false);
        button.Click += delegate { Play(fraction); };
        playback.Controls.Add(button);
    }

    private static void StyleButton(Button button, bool primary)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.BackColor = primary ? Gold : Surface;
        button.ForeColor = primary ? Canvas : Ink;
        button.FlatAppearance.BorderColor = primary ? Gold : Border;
        button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(239, 195, 75) : Selected;
        button.Padding = new Padding(6, 2, 6, 2);
        button.UseVisualStyleBackColor = false;
    }

    private void UpdatePlayback()
    {
        Clip clip = grid.CurrentRow == null ? null : grid.CurrentRow.Tag as Clip;
        foreach (Button button in playback.Controls.OfType<Button>())
            button.Enabled = vlc != null && clip != null && ((double)button.Tag == 0 || clip.Duration > TimeSpan.Zero);
    }

    private void OpenFolder(bool append)
    {
        string startingFolder = Directory.Exists(sourceFolder) ? sourceFolder : DefaultRipFolder;
        if (append) startingFolder = Path.GetDirectoryName(startingFolder) ?? startingFolder;
        string picked = FolderPicker.Pick(this, append ? "Add a disc folder containing MakeMKV rips"
            : "Select a folder containing MakeMKV rips", startingFolder, false);
        if (picked == null) return;
        try
        {
            string folder = picked;
            if (append && discFolders.Contains(folder))
                throw new IOException("This disc folder is already loaded.");
            var paths = Directory.GetFiles(folder).Where(path => string.Equals(Path.GetExtension(path), ".mkv", StringComparison.OrdinalIgnoreCase)).ToList();
            if (paths.Count == 0) throw new IOException("This folder contains no MKV files.");
            var clips = ReadClips(folder, paths).OrderByDescending(clip => clip.Duration).ThenBy(clip => clip.Name).ToList();
            if (!append)
            {
                ArchiveDraft();
                draftId = Guid.NewGuid();
                movie.Text = new DirectoryInfo(folder).Name;
                grid.Rows.Clear();
                discFolders.Clear();
            }
            grid.EndEdit();
            sourceFolder = folder;
            discFolders.Add(folder);
            string discLabel = "Disc " + discFolders.Count;
            var usedNames = new HashSet<string>(grid.Rows.Cast<DataGridViewRow>()
                .Select(row => Convert.ToString(row.Cells[3].Value).Trim()), StringComparer.OrdinalIgnoreCase);
            foreach (Clip clip in clips)
            {
                string name = clip.Name;
                for (int suffix = 2; !usedNames.Add(clip.Name); suffix++)
                    clip.Name = discLabel + " - " + name + (suffix == 2 ? "" : " (" + (suffix - 1) + ")");
                AddClipRow(discLabel + " / " + Path.GetFileName(clip.Path), clip);
            }
            export.Enabled = true;
            addDisc.Enabled = true;
            matchExtras.Enabled = true;
            categorize.Enabled = true;
            reset.Enabled = true;
            ScheduleDraftSave();
            UpdatePlayback();
            status.Text = vlc == null ? "VLC was not found in the standard install folders. Export is still available."
                : string.Format("{0} clips from {1} disc folder(s). Choose the main feature and categorize the extras.", grid.Rows.Count, discFolders.Count);
        }
        catch (Exception error) { ShowError(error); }
    }

    private static IEnumerable<Clip> ReadClips(string folder, List<string> paths)
    {
        var clips = paths.Select(path => new Clip { Path = path, Name = Path.GetFileNameWithoutExtension(path) }).ToList();
        Type shellType = Type.GetTypeFromProgID("Shell.Application");
        if (shellType == null) return clips;
        dynamic shell = null;
        dynamic directory = null;
        try
        {
            shell = Activator.CreateInstance(shellType);
            directory = shell.NameSpace(folder);
            if (directory == null) return clips;
            foreach (Clip clip in clips)
            {
                dynamic item = null;
                try
                {
                    item = directory.ParseName(Path.GetFileName(clip.Path));
                    if (item == null) continue;
                    object value = item.ExtendedProperty("System.Media.Duration");
                    if (value is ulong && (ulong)value <= long.MaxValue)
                        clip.Duration = TimeSpan.FromTicks((long)(ulong)value);
                    else if (value is long)
                        clip.Duration = TimeSpan.FromTicks((long)value);
                }
                catch (COMException) { }
                finally { if (item != null) Marshal.ReleaseComObject(item); }
            }
        }
        catch (COMException) { }
        finally
        {
            if (directory != null) Marshal.ReleaseComObject(directory);
            if (shell != null) Marshal.ReleaseComObject(shell);
        }
        return clips;
    }

    private void Play(double fraction)
    {
        if (grid.CurrentRow != null) PlayClip(grid.CurrentRow.Tag as Clip, fraction);
    }

    private void PlayClip(Clip clip, double fraction)
    {
        if (vlc == null || clip == null) return;
        int seconds = (int)(clip.Duration.TotalSeconds * fraction);
        try
        {
            string arguments = "--no-one-instance --no-one-instance-when-started-from-file --no-started-from-file" +
                " --start-time=" + seconds + " \"" + clip.Path + "\"";
            using (Process.Start(new ProcessStartInfo(vlc, arguments) {
                UseShellExecute = false
            })) { }
        }
        catch (Exception error) { ShowError(error); }
    }

    private async Task Export()
    {
        if (!grid.EndEdit() || grid.Rows.Count == 0) return;
        var clips = grid.Rows.Cast<DataGridViewRow>().Select(row => (Clip)row.Tag).OrderBy(clip => clip.LoadOrder).ToList();
        string defaultName = new DirectoryInfo(Path.GetDirectoryName(clips[0].Path)).Name;
        if (string.Equals(movie.Text.Trim(), defaultName, StringComparison.OrdinalIgnoreCase) &&
            MessageBox.Show(this, "The movie folder still uses the first rip folder's name:\n\n" +
                movie.Text.Trim() + "\n\nAre you sure you want to continue with this name?",
                "Confirm movie folder name", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            movie.Focus();
            movie.SelectAll();
            return;
        }
        foreach (DataGridViewRow row in grid.Rows)
        {
            var clip = (Clip)row.Tag;
            clip.Category = (string)row.Cells[2].Value;
            clip.Skipped = IsSkipped(row);
            clip.Name = Convert.ToString(row.Cells[3].Value);
        }
        try
        {
            string root = File.Exists(ExportPreference) ? File.ReadAllText(ExportPreference).Trim() : DefaultRipFolder;
            if (string.IsNullOrWhiteSpace(root)) root = DefaultRipFolder;
            ExportPlan plan;
            if (!Confirm(clips, ref root, out plan)) return;
#if DEV
            string caseFolder = SaveTestCase();
            // What the export actually writes, after any last edits in Review export. Not read by the eval.
            File.WriteAllLines(Path.Combine(caseFolder, "export.txt"),
                new[] { "# The final export: source file, tab, destination under the export folder. Not read by the eval." }
                .Concat(plan.Files.Select(file => Path.GetFileName(file.Key) + "\t" + file.Value.Substring(root.Length).TrimStart('\\'))));
#endif
            Directory.CreateDirectory(Path.GetDirectoryName(ExportPreference));
            File.WriteAllText(ExportPreference, root);
            SetBusy(true);
            string warning = "";
            status.Text = "Preparing export...";
            var progress = new Progress<string>(message => {
                if (message.StartsWith("Temporary")) warning = message;
                status.Text = message;
            });
            await Task.Run(() => plan.Copy(root, progress));
            status.Text = string.Format("Exported {0} files to {1}. {2}", plan.Files.Count, root, warning);
#if DEV
            status.Text += " Test case saved to " + caseFolder;
#endif
        }
        catch (Exception error)
        {
            status.Text = "Export stopped.";
            ShowError(error);
        }
        finally { SetBusy(false); }
    }

#if DEV
    /// <summary>
    /// Writes the current rip as a tests/cases folder next to the rip folder, named "(movie) - test case":
    /// listing.txt (the last pasted text), clips.txt (file, runtime, disc), expected.txt (the rows as they stand now, the "after") and before.txt
    /// (what the automatic pass picked). Review expected.txt, then move the folder into tests/cases.
    /// </summary>
    private string SaveTestCase()
    {
        grid.EndEdit();
        if (grid.Rows.Count == 0) throw new InvalidOperationException("Open a rip folder first.");
        string name = string.Join("", movie.Text.Trim().Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var rows = grid.Rows.Cast<DataGridViewRow>().OrderBy(row => ((Clip)row.Tag).LoadOrder).ToList();
        // Beside the (first) rip folder, e.g. C:\video\Gladiator next to C:\video\GLADIATOR_D1.
        string rip = Path.GetDirectoryName(((Clip)rows[0].Tag).Path);
        string folder = Path.Combine(Path.GetDirectoryName(rip) ?? rip, (name.Length > 0 ? name : "Rip") + " - test case");
        Directory.CreateDirectory(folder);
        Func<DataGridViewRow, string> fileOf = row => Path.GetFileName(((Clip)row.Tag).Path);
        bool multiDisc = discFolders.Count > 1;
        Func<DataGridViewRow, string> discOf = row => {
            var disc = Regex.Match(Convert.ToString(row.Cells[0].Value), @"^Disc (\d+) / ");
            return disc.Success ? disc.Groups[1].Value : "1";
        };
        if (multiDisc && rows.GroupBy(fileOf, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
            throw new InvalidOperationException("Two disc folders hold files with the same name, which a test case cannot tell apart.");

        File.WriteAllText(Path.Combine(folder, "listing.txt"), lastListing ?? "");

        var clips = new List<string> {
            "# " + movie.Text.Trim() + ". Saved by Rip Sort Dev on " + DateTime.Now.ToString("yyyy-MM-dd") + ".",
            "# Lengths as Windows reports them." + (multiDisc ? " The third column is the disc folder's load order." : "")
        };
        clips.AddRange(rows.Select(row => fileOf(row) + "\t" + ((Clip)row.Tag).Duration.ToString(@"hh\:mm\:ss\.fff")
            + (multiDisc ? "\t" + discOf(row) : "")));
        File.WriteAllLines(Path.Combine(folder, "clips.txt"), clips);

        var expected = new List<string> {
            "# The rows as they stood when saved: \"main\" = main feature, \"-\" = skipped or not from the listing.",
            "# A third column marks names to check: typed by hand, or not exactly as listed."
        };
        if (lastListing == null) expected.Add("# No listing was matched in this session, so listing.txt is empty.");
        if (!string.IsNullOrEmpty(lastPrefer)) expected.Add("prefer\t" + lastPrefer);
        if (lastRelease != null) expected.Add("release\t" + lastRelease);
        foreach (var row in rows.OrderBy(row => (string)row.Cells[2].Value == "Main feature" ? 0 : 1))
        {
            var clip = (Clip)row.Tag;
            string value = Convert.ToString(row.Cells[3].Value).Trim();
            string original = Path.GetFileNameWithoutExtension(clip.Path);
            string line;
            if ((string)row.Cells[2].Value == "Main feature") line = "main";
            else if (IsSkipped(row) || value.Length == 0 || value == original
                || Regex.IsMatch(value, @"^Disc \d+ - " + Regex.Escape(original) + @"(?: \(\d+\))?$")) line = "-";
            else if (lastListedNames != null && lastListedNames.Contains(value)) line = value;
            else
            {
                string fragment = Regex.Replace(value, @" - Play All$", "");
                bool listed = lastListedNames != null && lastListedNames.Any(listedName =>
                    listedName.IndexOf(fragment, StringComparison.OrdinalIgnoreCase) >= 0);
                line = listed ? fragment + "\tcheck: named " + value : "-\tcheck: named by hand " + value;
            }
            expected.Add(fileOf(row) + "\t" + line);
        }
        File.WriteAllLines(Path.Combine(folder, "expected.txt"), expected);

        var before = new List<string> { "# What the automatic pass picked before review. Not read by the eval." };
        before.AddRange(rows.Select(row => {
            string auto;
            return fileOf(row) + "\t" + (lastAutoMatch != null && lastAutoMatch.TryGetValue((Clip)row.Tag, out auto) ? auto : "-");
        }));
        File.WriteAllLines(Path.Combine(folder, "before.txt"), before);
        return folder;
    }

#endif
    private void MatchExtras()
    {
        if (!grid.EndEdit()) return;
        using (var dialog = new Form { Text = "Match pasted extras", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(1000, 560), Font = Font, BackColor = Canvas, ForeColor = Ink, Icon = Icon })
        {
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 5 };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            // MaxLength 0 lifts the default 32,767-character limit, which cut whole DVDCompare pages short and
            // dropped every release after the first half of the page.
            var input = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical,
                BackColor = Surface, ForeColor = Ink, MaxLength = 0 };
            var description = new Label { AutoSize = true, Text = "Paste the Extras listing, or a whole DVDCompare page (Ctrl+A, Ctrl+C). " +
                "Each loaded disc folder is matched to the listed disc whose runtimes it fits." };
            var releaseRow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Visible = false, WrapContents = false };
            var releaseLabel = new Label { Text = "Release to match:", AutoSize = true, Margin = new Padding(0, 6, 6, 0) };
            // Pages list a dozen or more releases; show them all rather than the default eight.
            var release = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 820, DropDownWidth = 1100,
                MaxDropDownItems = 40, IntegralHeight = false, DropDownHeight = 800 };
            releaseRow.Controls.Add(releaseLabel);
            releaseRow.Controls.Add(release);
            // Countries the user's discs usually come from. Among releases that fit equally well, these win.
            var preferRow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false };
            var preferLabel = new Label { Text = "Preferred countries:", AutoSize = true, Margin = new Padding(0, 6, 6, 0) };
            var prefer = new TextBox { Width = 360, BackColor = Surface, ForeColor = Ink,
                Text = File.Exists(PreferredReleases) ? File.ReadAllText(PreferredReleases).Trim() : "" };
            var preferHint = new Label { Text = "e.g. United Kingdom, Scandinavia", AutoSize = true, ForeColor = SkippedInk,
                Margin = new Padding(6, 6, 0, 0) };
            preferRow.Controls.Add(preferLabel);
            preferRow.Controls.Add(prefer);
            preferRow.Controls.Add(preferHint);
            var action = new Button { Text = "Find matches", AutoSize = true };
            StyleButton(action, true);
            preferRow.Margin = new Padding(0, 0, 0, 8);
            layout.Controls.Add(preferRow, 0, 0);
            layout.Controls.Add(description, 0, 1);
            layout.Controls.Add(input, 0, 2);
            layout.Controls.Add(releaseRow, 0, 3);
            layout.Controls.Add(action, 0, 4);
            dialog.Controls.Add(layout);

            int defaultDisc = discFolders.Count == 1 ? 1 : 0;
            var eligible = grid.Rows.Cast<DataGridViewRow>().Where(row => !IsSkipped(row) && RuntimeSeconds(row) > 0).ToList();
            var clipDiscs = eligible.Select(row => {
                var disc = Regex.Match(Convert.ToString(row.Cells[0].Value), @"^Disc (\d+) / ");
                return disc.Success ? int.Parse(disc.Groups[1].Value) : 0;
            }).ToList();
            var clipSeconds = eligible.Select(RuntimeSeconds).ToList();
            var releases = new List<Tuple<string, string>>();
            Action refreshReleases = delegate {
                releases = SplitReleases(input.Text);
                release.Items.Clear();
                releaseRow.Visible = releases.Count > 0;
                if (releases.Count == 0) return;
                // Releases often share disc content, so the best runtime fit may be another country's listing.
                var scores = releases.Select(item => {
                    var listed = ParseExtraTimes(item.Item2, defaultDisc, new Dictionary<Tuple<int, string, int>, List<int>>(),
                        new Dictionary<int, int>());
                    var map = MapDiscs(listed, clipDiscs, clipSeconds);
                    var timed = ParseExtraTimes(item.Item2, defaultDisc, new Dictionary<Tuple<int, string, int>, List<int>>(),
                        new Dictionary<int, int>(), map);
                    int fit = timed.Count(entry => Enumerable.Range(0, clipSeconds.Count).Any(clip =>
                        clipDiscs[clip] == entry.Item1 && Math.Abs(clipSeconds[clip] - entry.Item2) <= 2));
                    // Say so when a loaded folder matched a different listed disc, e.g. disc three opened on its own.
                    string moved = string.Join(", ", map.Where(pair => pair.Key != pair.Value).OrderBy(pair => pair.Value)
                        .Select(pair => string.Format("your disc {0} = listed disc {1}", pair.Value, pair.Key)));
                    release.Items.Add(item.Item1 + (listed.Count == 0 ? "  ·  no runtimes"
                        : string.Format("  ·  {0} timed, {1} fit your clips", timed.Count, fit))
                        + (fit > 0 && moved.Length > 0 ? "  ·  " + moved : ""));
                    return ScoreRelease(timed, clipDiscs, clipSeconds);
                }).ToList();
                release.SelectedIndex = PickRelease(releases.Select(item => item.Item1).ToList(), scores, ParsePreferred(prefer.Text));
            };
            input.TextChanged += delegate { refreshReleases(); };
            prefer.TextChanged += delegate {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(PreferredReleases));
                    File.WriteAllText(PreferredReleases, prefer.Text.Trim());
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                if (releases.Count > 0) refreshReleases();
            };
            action.Click += delegate {
                var groups = new Dictionary<Tuple<int, string, int>, List<int>>();
                var introductions = new Dictionary<int, int>();
                string listing = releases.Count > 0 && release.SelectedIndex >= 0 ? releases[release.SelectedIndex].Item2 : input.Text;
                var entries = ParseForClips(listing, defaultDisc, groups, introductions, clipDiscs, clipSeconds);
                if (entries.Count == 0)
                {
                    description.Text = releases.Count > 0
                        ? "This release lists no runtimes. Choose a release with runtimes and the same extras."
                        : "No timed entries found. Include disc headings for a multi-disc listing.";
                    return;
                }
                List<List<int>> candidateIndexes;
                int[] picked = MatchByRuntime(entries, groups.OrderBy(group => group.Key.Item3).Select(group => group.Value).ToList(),
                    clipDiscs, clipSeconds, eligible.Select(TitleNumber).ToList(), out candidateIndexes);
                var candidates = candidateIndexes.Select(list => list.Select(index => eligible[index]).ToList()).ToList();
                var choices = new DataGridViewRow[entries.Count];
                for (int i = 0; i < entries.Count; i++)
                    if (picked[i] >= 0 && CanNameMatch(eligible[picked[i]], entries[i].Item1))
                        choices[i] = eligible[picked[i]];
                if (ReviewMatches(dialog, entries, candidates, choices))
                {
                    lastListing = input.Text;
                    lastRelease = releases.Count > 0 && release.SelectedIndex >= 0 ? releases[release.SelectedIndex].Item1 : null;
                    lastPrefer = prefer.Text.Trim();
                    lastListedNames = new HashSet<string>(entries.Select(entry => entry.Item3));
                    lastAutoMatch = new Dictionary<Clip, string>();
                    for (int i = 0; i < entries.Count; i++)
                        if (picked[i] >= 0) lastAutoMatch[(Clip)eligible[picked[i]].Tag] = entries[i].Item3;
                    for (int i = 0; i < choices.Length; i++)
                    {
                        if (choices[i] == null) continue;
                        choices[i].Cells[3].Value = entries[i].Item3;
                        choices[i].Cells[2].Value = SuggestCategory(entries[i].Item3);
                    }
                    GuideRemainingMatches(dialog, entries, groups, choices, introductions);
                    status.Text = "Match review complete. Review your selections before exporting.";
                    dialog.Close();
                }
            };
            dialog.ShowDialog(this);
        }
    }

    private static bool CanNameMatch(DataGridViewRow row, int disc)
    {
        string original = Path.GetFileNameWithoutExtension(((Clip)row.Tag).Path);
        string current = (string)row.Cells[3].Value ?? "";
        string generated = "Disc " + disc + " - " + original;
        return !IsSkipped(row) && (string)row.Cells[2].Value == "extras" &&
            (current == original || Regex.IsMatch(current, "^" + Regex.Escape(generated) + @"(?: \(\d+\))?$"));
    }

    private void CategorizeExtras()
    {
        if (!grid.EndEdit()) return;
        int changed = 0;
        foreach (DataGridViewRow row in grid.Rows)
        {
            if (IsSkipped(row) || (string)row.Cells[2].Value != "extras") continue;
            string category = SuggestCategory(Convert.ToString(row.Cells[3].Value));
            if (category == "extras") continue;
            row.Cells[2].Value = category;
            changed++;
        }
        status.Text = changed == 0 ? "No uncategorized extras had a recognizable category."
            : string.Format("Categorized {0} extras. You can adjust any category in the list.", changed);
    }

    internal static string SuggestCategory(string name)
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

    private void GuideRemainingMatches(Form owner, List<Tuple<int, int, string>> entries,
        Dictionary<Tuple<int, string, int>, List<int>> groups, DataGridViewRow[] choices, Dictionary<int, int> introductions)
    {
        var handled = new HashSet<int>();
        foreach (var note in introductions.OrderBy(item => item.Key))
        {
            var entry = entries[note.Key];
            var rows = RowsOnDisc(entry.Item1).ToList();
            int combined = entry.Item2 + note.Value;
            var candidates = rows.Where(row => CanNameMatch(row, entry.Item1) && !choices.Contains(row) &&
                Math.Abs(RuntimeSeconds(row) - combined) <= 6 &&
                !entries.Any(other => other.Item1 == entry.Item1 && Math.Abs(RuntimeSeconds(row) - other.Item2) <= 2))
                .OrderBy(row => Math.Abs(RuntimeSeconds(row) - combined)).ToList();
            if (candidates.Count == 0) continue;

            var covered = new List<DataGridViewRow>();
            foreach (int seconds in new[] { entry.Item2, note.Value })
            {
                // Any competing listing or nearby rip leaves the standalone file for manual review.
                var nearby = rows.Where(row => CanCover(row) && !candidates.Contains(row) &&
                    Math.Abs(RuntimeSeconds(row) - seconds) < 3).ToList();
                var standalone = seconds == entry.Item2 && choices[note.Key] != null
                    ? choices[note.Key] : nearby.Count == 1 ? nearby[0] : null;
                if (standalone != null && CanCover(standalone) && !covered.Contains(standalone) &&
                    !choices.Where((row, index) => index != note.Key).Contains(standalone) &&
                    !entries.Where((other, index) => index != note.Key && other.Item1 == entry.Item1)
                        .Any(other => Math.Abs(RuntimeSeconds(standalone) - other.Item2) <= 6))
                    covered.Add(standalone);
            }
            string details = "Disc " + entry.Item1 + " · " + DisplayRuntime(entry.Item2) + " video + " +
                DisplayRuntime(note.Value) + " introduction = " + DisplayRuntime(combined) + "." +
                Environment.NewLine + (covered.Count == 0
                    ? "No standalone files could be identified confidently. Choosing the combined file will skip zero clips."
                    : "These standalone clips will be marked Skip:" + Environment.NewLine +
                        string.Join(Environment.NewLine, covered.Select(row => row.Cells[0].Value + "  " +
                            DisplayRuntime(RuntimeSeconds(row)) + "  " + row.Cells[3].Value)));
            var decision = ReviewOneMatch(owner, "Possible video with introduction", details,
                entry.Item3 + " (with introduction)", combined, candidates, true, covered.Count > 0 ? "Use combined file and skip listed clips" : "Use combined file");
            if (decision == DialogResult.Cancel) return;
            if (decision != DialogResult.Yes) continue;
            foreach (var row in covered) row.Cells[SkipColumn].Value = true;
            handled.Add(note.Key);
        }
        foreach (var group in groups.Where(item => item.Value.Count > 1).OrderBy(item => item.Key.Item3))
        {
            int disc = group.Key.Item1;
            var rows = RowsOnDisc(disc).ToList();
            var members = FindGroupClips(group.Value, entries, rows, choices);
            if (members == null || members.Any(row => !CanCover(row))) continue;
            if (choices.Where((row, index) => row != null && !group.Value.Contains(index)).Any(members.Contains)) continue;
            double combined = members.Sum(row => RuntimeSeconds(row));
            double longestMember = members.Max(row => RuntimeSeconds(row));
            var candidates = rows.Where(row => !members.Contains(row) && !choices.Contains(row) && CanNameMatch(row, disc)
                && RuntimeSeconds(row) > longestMember && Math.Abs(RuntimeSeconds(row) - combined) <= 10
                && !entries.Any(entry => entry.Item1 == disc && Math.Abs(RuntimeSeconds(row) - entry.Item2) <= 6))
                .OrderBy(row => Math.Abs(RuntimeSeconds(row) - combined)).ToList();
            if (candidates.Count == 0) continue;
            string name = CleanExtraName(group.Key.Item2 + " - Play All");
            string details = "Disc " + disc + " · Individual clips total " + DisplayRuntime(combined) +
                ". If you use the compilation, these clips will be marked Skip:" + Environment.NewLine +
                string.Join(Environment.NewLine, members.Select(row => row.Cells[0].Value + "  " +
                    DisplayRuntime(RuntimeSeconds(row)) + "  " + row.Cells[3].Value));
            var decision = ReviewOneMatch(owner, "Possible Play All compilation", details, name, combined, candidates, true);
            if (decision == DialogResult.Cancel) return;
            if (decision != DialogResult.Yes) continue;
            foreach (var row in members) row.Cells[SkipColumn].Value = true;
            foreach (int index in group.Value) handled.Add(index);
        }

        for (int i = 0; i < entries.Count; i++)
        {
            if (handled.Contains(i) || choices[i] != null) continue;
            var entry = entries[i];
            var rows = RowsOnDisc(entry.Item1).ToList();
            if (rows.Any(row => (string)row.Cells[3].Value == entry.Item3 && Math.Abs(RuntimeSeconds(row) - entry.Item2) <= 6))
                continue;
            var candidates = rows
                .Where(row => !choices.Contains(row) && CanNameMatch(row, entry.Item1)
                    && Math.Abs(RuntimeSeconds(row) - entry.Item2) <= 6)
                .OrderBy(row => Math.Abs(RuntimeSeconds(row) - entry.Item2)).ToList();
            if (candidates.Count == 0) continue;
            string details = "Disc " + entry.Item1 + " · Listed runtime " + DisplayRuntime(entry.Item2) +
                Environment.NewLine + entry.Item3;
            if (ReviewOneMatch(owner, "Review remaining matches", details, entry.Item3, entry.Item2, candidates, false)
                == DialogResult.Cancel) return;
        }
    }

    private IEnumerable<DataGridViewRow> RowsOnDisc(int disc)
    {
        string prefix = "Disc " + disc + " / ";
        return grid.Rows.Cast<DataGridViewRow>().Where(row => Convert.ToString(row.Cells[0].Value)
            .StartsWith(prefix, StringComparison.Ordinal) && RuntimeSeconds(row) > 0);
    }

    private static double RuntimeSeconds(DataGridViewRow row)
    {
        return ((Clip)row.Tag).Duration.TotalSeconds;
    }

    private static bool CanCover(DataGridViewRow row)
    {
        return (string)row.Cells[2].Value != "Main feature" && !IsSkipped(row);
    }

    private static bool IsSkipped(DataGridViewRow row)
    {
        return row.Cells[SkipColumn].Value is bool && (bool)row.Cells[SkipColumn].Value;
    }

    private static int TitleNumber(DataGridViewRow row)
    {
        var match = Regex.Match(Path.GetFileNameWithoutExtension(((Clip)row.Tag).Path), @"_t(\d+)$", RegexOptions.IgnoreCase);
        int value;
        return int.TryParse(match.Groups[1].Value, out value) ? value : -1;
    }

    private static List<DataGridViewRow> FindGroupClips(List<int> indices, List<Tuple<int, int, string>> entries,
        List<DataGridViewRow> rows, DataGridViewRow[] choices)
    {
        var options = indices.Select(index => rows.Where(row => CanCover(row)
            && Math.Abs(RuntimeSeconds(row) - entries[index].Item2) < 3
            && (choices[index] == null || choices[index] == row)).ToList()).ToList();
        if (options.Any(list => list.Count == 0)) return null;
        var pool = options.SelectMany(list => list).Distinct().ToList();
        if (pool.Count == indices.Count)
        {
            var assigned = new Dictionary<DataGridViewRow, int>();
            for (int index = 0; index < options.Count; index++)
                if (!AssignGroupClip(index, options, assigned, new HashSet<DataGridViewRow>())) return null;
            return pool;
        }
        // MakeMKV's consecutive title numbers can distinguish neighboring groups with similar runtimes.
        var byTitle = pool.Where(row => TitleNumber(row) >= 0).GroupBy(TitleNumber)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.First());
        var runs = new List<List<DataGridViewRow>>();
        foreach (int start in byTitle.Keys)
        {
            var run = new List<DataGridViewRow>();
            for (int i = 0; i < options.Count; i++)
            {
                DataGridViewRow row;
                if (!byTitle.TryGetValue(start + i, out row) || !options[i].Contains(row)) break;
                run.Add(row);
            }
            if (run.Count == options.Count) runs.Add(run);
        }
        return runs.Count == 1 ? runs[0] : null;
    }

    private static bool AssignGroupClip(int index, List<List<DataGridViewRow>> options,
        Dictionary<DataGridViewRow, int> assigned, HashSet<DataGridViewRow> visited)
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

    private static string DisplayRuntime(double seconds)
    {
        return TimeSpan.FromSeconds(seconds).ToString(@"hh\:mm\:ss\.f");
    }

    private DialogResult ReviewOneMatch(Form owner, string title, string details, string suggestedName,
        double expected, List<DataGridViewRow> candidates, bool compilation, string applyLabel = null)
    {
        using (var dialog = new Form { Text = title, StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(760, 460), MinimumSize = new Size(650, 360), Font = Font, BackColor = Canvas, ForeColor = Ink, Icon = Icon })
        {
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 5 };
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            for (int i = 0; i < 4; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var explanation = new TextBox { Text = details, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical,
                Dock = DockStyle.Fill, BackColor = Surface, ForeColor = Ink };
            var picker = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Surface, ForeColor = Ink };
            foreach (var row in candidates)
            {
                double difference = RuntimeSeconds(row) - expected;
                picker.Items.Add(row.Cells[0].Value + "   " + DisplayRuntime(RuntimeSeconds(row)) +
                    "   (" + difference.ToString("+0.0;-0.0;0.0") + " s)");
            }
            picker.SelectedIndex = 0;
            var name = new TextBox { Text = suggestedName, Dock = DockStyle.Fill, BackColor = Surface, ForeColor = Ink };
            var category = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Surface, ForeColor = Ink };
            foreach (string item in ((DataGridViewComboBoxColumn)grid.Columns[2]).Items)
                if (item != "Main feature") category.Items.Add(item);
            category.SelectedItem = SuggestCategory(suggestedName);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
            var apply = new Button { Text = applyLabel ?? (compilation ? "Use Play All and skip individual clips" : "Apply and continue"), AutoSize = true };
            var next = new Button { Text = compilation ? "Keep individual clips" : "Leave unmatched", AutoSize = true, DialogResult = DialogResult.No };
            var stop = new Button { Text = "Stop review", AutoSize = true, DialogResult = DialogResult.Cancel };
            var preview = new Button { Text = "Preview in VLC", Enabled = vlc != null, AutoSize = true };
            foreach (var button in new[] { apply, next, preview, stop })
            {
                StyleButton(button, button == apply);
                buttons.Controls.Add(button);
            }
            preview.Click += delegate { PlayClip((Clip)candidates[picker.SelectedIndex].Tag, 0); };
            apply.Click += delegate {
                string cleaned = CleanExtraName(name.Text);
                if (cleaned.Length == 0) { name.Focus(); return; }
                var row = candidates[picker.SelectedIndex];
                row.Cells[3].Value = cleaned;
                row.Cells[2].Value = category.SelectedItem;
                dialog.DialogResult = DialogResult.Yes;
            };
            var fields = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 2 };
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            fields.Controls.Add(new Label { Text = "Extra name", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
            fields.Controls.Add(name, 1, 0);
            fields.Controls.Add(new Label { Text = "Category", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
            fields.Controls.Add(category, 1, 1);
            layout.Controls.Add(explanation, 0, 0);
            layout.Controls.Add(new Label { Text = "Candidate rip", AutoSize = true }, 0, 1);
            layout.Controls.Add(picker, 0, 2);
            layout.Controls.Add(fields, 0, 3);
            layout.Controls.Add(buttons, 0, 4);
            dialog.Controls.Add(layout);
            dialog.CancelButton = stop;
            return dialog.ShowDialog(owner);
        }
    }

    private static string CleanExtraName(string name)
    {
        foreach (char invalid in Path.GetInvalidFileNameChars())
            name = name.Replace(invalid.ToString(), invalid == ':' ? " -" : "");
        return name.Trim().TrimEnd('.');
    }

    private bool ReviewMatches(Form owner, List<Tuple<int, int, string>> entries,
        List<List<DataGridViewRow>> candidates, DataGridViewRow[] choices)
    {
        using (var dialog = new Form { Text = "Review runtime matches", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(960, 475), MinimumSize = new Size(680, 350), Font = Font, BackColor = Canvas, ForeColor = Ink, Icon = Icon })
        {
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(12) };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            for (int i = 0; i < 3; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var listing = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true, BackColor = Surface, ForeColor = Ink };
            var picker = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Surface, ForeColor = Ink, DisplayMember = "Key" };
            var preview = new Button { Text = "Preview selected clip in VLC", AutoSize = true };
            var apply = new Button { Text = "Apply names and continue", AutoSize = true };
            var detail = new Label { AutoSize = true };
            StyleButton(preview, false);
            StyleButton(apply, true);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
            buttons.Controls.Add(preview);
            buttons.Controls.Add(apply);
            layout.Controls.Add(new Label { Text = "DVDCompare listing and rip matches (within 2 seconds)", AutoSize = true }, 0, 0);
            layout.Controls.Add(listing, 0, 1);
            layout.Controls.Add(picker, 0, 2);
            layout.Controls.Add(detail, 0, 3);
            layout.Controls.Add(buttons, 0, 4);
            dialog.Controls.Add(layout);
            Func<DataGridViewRow, string> describe = row => row.Cells[0].Value + "  " +
                ((Clip)row.Tag).Duration.ToString(@"hh\:mm\:ss\.f");
            Action<int> refresh = index => {
                var entry = entries[index];
                string result = choices[index] != null ? describe(choices[index]) :
                    candidates[index].Count == 0 ? "No match" : candidates[index].Count + " candidate(s) · review";
                listing.Items[index] = "Disc " + entry.Item1 + "  " + TimeSpan.FromSeconds(entry.Item2).ToString(@"hh\:mm\:ss") +
                    "  " + entry.Item3 + "  →  " + result;
            };
            for (int i = 0; i < entries.Count; i++) { listing.Items.Add(""); refresh(i); }
            bool changing = false;
            listing.SelectedIndexChanged += delegate {
                if (changing || listing.SelectedIndex < 0) return;
                changing = true;
                int index = listing.SelectedIndex;
                picker.Items.Clear();
                picker.Items.Add(new KeyValuePair<string, DataGridViewRow>("Leave unmatched", null));
                foreach (var row in candidates[index])
                    picker.Items.Add(new KeyValuePair<string, DataGridViewRow>(describe(row), row));
                picker.SelectedIndex = choices[index] == null ? 0 : candidates[index].IndexOf(choices[index]) + 1;
                preview.Enabled = vlc != null && picker.SelectedIndex > 0;
                detail.Text = candidates[index].Count == 0 ? "No rip on this disc is within two seconds." : "Choose a candidate to assign this name.";
                changing = false;
            };
            picker.SelectedIndexChanged += delegate {
                if (changing || picker.SelectedIndex < 0 || listing.SelectedIndex < 0) return;
                int index = listing.SelectedIndex;
                var row = ((KeyValuePair<string, DataGridViewRow>)picker.SelectedItem).Value;
                preview.Enabled = vlc != null && row != null;
                if (row != null && !CanNameMatch(row, entries[index].Item1))
                {
                    detail.Text = "This clip already has a name or category. Its existing assignment is preserved.";
                    return;
                }
                if (row != null && Array.IndexOf(choices, row) >= 0 && choices[index] != row)
                {
                    detail.Text = "This clip is assigned to another entry. Clear that assignment first.";
                    return;
                }
                choices[index] = row;
                changing = true;
                refresh(index);
                listing.SelectedIndex = index;
                changing = false;
                detail.Text = row == null ? "This entry will stay unmatched." : "Selected " + describe(row);
            };
            preview.Click += delegate {
                if (picker.SelectedIndex > 0)
                    PlayClip((Clip)((KeyValuePair<string, DataGridViewRow>)picker.SelectedItem).Value.Tag, 0.25);
            };
            apply.Click += delegate { dialog.DialogResult = DialogResult.OK; };
            listing.SelectedIndex = 0;
            return dialog.ShowDialog(owner) == DialogResult.OK;
        }
    }

    internal static void SelfTestDiscHeadings()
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
        SelfTestReleases();
    }

    private static void SelfTestReleases()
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

    private static readonly Regex SpecLabel = new Regex(
        @"^(?:(?:Subtitles|Aspect Ratio|Picture Format|TV System|Soundtrack\(s\)|Audio|Video|Case type|Notes|Packaging|" +
        @"Disc Size|Running time|Region coding|Chapters):|Have you spotted a mistake\b|Return to top of page\b)",
        RegexOptions.IgnoreCase);

    /// <summary>
    /// Splits a whole DVDCompare page, as copied with Ctrl+A, into its releases: heading and Extras text.
    /// Returns an empty list when the text has no "Extras:" sections, so a bare extras listing is used as is.
    /// </summary>
    internal static List<Tuple<string, string>> SplitReleases(string page)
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
    internal static int PickRelease(IList<string> headings, IList<int> scores, IList<string> preferred)
    {
        int best = scores.Max();
        var tied = Enumerable.Range(0, scores.Count).Where(index => scores[index] == best).ToList();
        foreach (string country in preferred ?? new string[0])
            foreach (int index in tied)
                if (headings[index].IndexOf(country, StringComparison.OrdinalIgnoreCase) >= 0) return index;
        return tied[0];
    }

    internal static List<string> ParsePreferred(string text)
    {
        return (text ?? "").Split(',', ';', '\n').Select(item => item.Trim()).Where(item => item.Length > 0).ToList();
    }

    /// <summary>
    /// How well a release's timed entries fit the clips: entries with a clip within two seconds, minus those without.
    /// </summary>
    internal static int ScoreRelease(List<Tuple<int, int, string>> entries, IList<int> clipDiscs, IList<double> clipSeconds)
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
    internal static int[] MatchByRuntime(List<Tuple<int, int, string>> entries, IList<List<int>> groups,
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
    internal static Dictionary<int, List<int>> FindPlayAlls(IList<int> clipDiscs, IList<double> clipSeconds, IList<int> clipTitles)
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
    internal static List<Tuple<int, int, string>> ParseForClips(string listing, int defaultDisc,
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
    internal static Dictionary<int, int> MapDiscs(List<Tuple<int, int, string>> entries, IList<int> clipDiscs, IList<double> clipSeconds)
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

    internal static List<Tuple<int, int, string>> ParseExtraTimes(string listing, int disc,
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

    private bool Confirm(List<Clip> clips, ref string root, out ExportPlan plan)
    {
        string destination = root;
        ExportPlan reviewed = null;
        using (var dialog = new Form { Text = "Review export", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(780, 390), MinimumSize = new Size(540, 280), Font = Font,
            BackColor = Canvas, ForeColor = Ink, Icon = Icon })
        {
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 3 };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var list = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false,
                Dock = DockStyle.Fill, BackColor = Surface, ForeColor = Ink, BorderStyle = BorderStyle.FixedSingle };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
            var cancel = new Button { Text = "Back", DialogResult = DialogResult.Cancel, AutoSize = true };
            var copy = new Button { Text = "Copy files", AutoSize = true };
            var change = new Button { Text = "Change destination", AutoSize = true };
            StyleButton(cancel, false);
            StyleButton(copy, true);
            StyleButton(change, false);
            buttons.Controls.Add(copy);
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(change);
            dialog.CancelButton = cancel;
            var heading = new Label { AutoSize = true, MaximumSize = new Size(720, 0) };
            layout.Controls.Add(heading, 0, 0);
            layout.Controls.Add(list, 0, 1);
            layout.Controls.Add(buttons, 0, 2);
            dialog.Controls.Add(layout);
            Action refresh = delegate {
                reviewed = null;
                copy.Enabled = false;
                heading.Text = Path.Combine(destination, movie.Text.Trim());
                try
                {
                    var candidate = new ExportPlan(destination, movie.Text.Trim(), clips);
                    long bytes;
                    ulong? free;
                    var issues = candidate.Check(destination, out bytes, out free);
                    string space = free.HasValue ? FormatSize(free.Value) + " available" : "Available space could not be verified";
                    string summary = candidate.Files.Count + " files · " + FormatSize((ulong)bytes) + " to copy · " + space;
                    list.Text = summary + Environment.NewLine + Environment.NewLine +
                        (issues.Count == 0 ? "" : string.Join(Environment.NewLine, issues) + Environment.NewLine + Environment.NewLine) +
                        string.Join(Environment.NewLine, candidate.Files.Select(file =>
                            new DirectoryInfo(Path.GetDirectoryName(file.Key)).Name + " / " + Path.GetFileName(file.Key) +
                            "  →  " + file.Value));
                    if (issues.Count == 0) reviewed = candidate;
                    copy.Enabled = reviewed != null;
                }
                catch (Exception error) { list.Text = error.Message; }
            };
            change.Click += delegate {
                string picked = FolderPicker.Pick(dialog, "Choose the folder that will contain the movie folder", destination, true);
                if (picked == null) return;
                destination = picked;
                refresh();
            };
            copy.Click += delegate {
                refresh();
                if (reviewed != null) dialog.DialogResult = DialogResult.OK;
            };
            refresh();
            bool confirmed = dialog.ShowDialog(this) == DialogResult.OK;
            root = destination;
            plan = reviewed;
            return confirmed;
        }
    }

    private static string FormatSize(ulong bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.0") + " KiB";
        if (bytes < 1024 * 1024 * 1024) return (bytes / (1024.0 * 1024)).ToString("0.0") + " MiB";
        return (bytes / (1024.0 * 1024 * 1024)).ToString("0.0") + " GiB";
    }

    private void SetBusy(bool value)
    {
        busy = value;
        open.Enabled = !value;
        resume.Enabled = !value;
        addDisc.Enabled = !value && grid.Rows.Count > 0;
        matchExtras.Enabled = !value && grid.Rows.Count > 0;
        categorize.Enabled = !value && grid.Rows.Count > 0;
        export.Enabled = !value && grid.Rows.Count > 0;
        reset.Enabled = !value && grid.Rows.Count > 0;
        grid.Enabled = !value;
        movie.Enabled = !value;
        playback.Enabled = !value;
    }

    private void ShowError(Exception error)
    {
        MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}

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
        var clips = ReadPairs(Path.Combine(folder, "clips.txt"));
        // An optional third column in clips.txt is the disc folder's load order, as the app numbers it.
        var folderOf = ReadPairs(Path.Combine(folder, "clips.txt"), 2);
        var expected = ReadPairs(Path.Combine(folder, "expected.txt"));

        var names = new List<string>();
        var seconds = new List<double>();
        foreach (var clip in clips)
        {
            // The user marks the main feature by hand before matching, so it is not a candidate here.
            string want;
            if (expected.TryGetValue(clip.Key, out want) && want == "main") continue;
            names.Add(clip.Key);
            seconds.Add(TimeSpan.Parse(clip.Value).TotalSeconds);
        }
        var discs = names.Select(name => {
            string disc;
            return folderOf.TryGetValue(name, out disc) ? int.Parse(disc) : 1;
        }).ToList();
        int defaultDisc = discs.Distinct().Count() == 1 ? 1 : 0;
        var titles = names.Select(name => {
            var title = Regex.Match(Path.GetFileNameWithoutExtension(name), @"_t(\d+)$", RegexOptions.IgnoreCase);
            return title.Success ? int.Parse(title.Groups[1].Value) : -1;
        }).ToList();
        var releases = Organizer.SplitReleases(listing);
        if (releases.Count > 0)
        {
            var scores = releases.Select(item => Organizer.ScoreRelease(
                Parse(item.Item2, defaultDisc, null, discs, seconds), discs, seconds)).ToList();
            // An optional "prefer" line in expected.txt stands in for the user's preferred countries.
            string prefer;
            expected.TryGetValue("prefer", out prefer);
            var chosen = releases[Organizer.PickRelease(releases.Select(item => item.Item1).ToList(), scores,
                Organizer.ParsePreferred(prefer))];
            string wantRelease;
            expected.TryGetValue("release", out wantRelease);
            bool releaseOk = wantRelease == null || chosen.Item1.StartsWith(wantRelease, StringComparison.OrdinalIgnoreCase);
            Console.WriteLine("   {0} releases; picked {1}{2}", releases.Count, chosen.Item1,
                releaseOk ? "" : "  (WRONG, want " + wantRelease + ")");
            listing = chosen.Item2;
        }
        var groups = new Dictionary<Tuple<int, string, int>, List<int>>();
        var entries = Parse(listing, defaultDisc, groups, discs, seconds);
        List<List<int>> candidates;
        int[] picked = Organizer.MatchByRuntime(entries, groups.OrderBy(group => group.Key.Item3).Select(group => group.Value).ToList(),
            discs, seconds, titles, out candidates);
        Console.WriteLine("   parsed {0} timed entries; {1} auto-matched", entries.Count, picked.Count(index => index >= 0));

        var matchedName = new Dictionary<string, string>();
        for (int i = 0; i < entries.Count; i++)
            if (picked[i] >= 0) matchedName[names[picked[i]]] = entries[i].Item3;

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

    private static List<Tuple<int, int, string>> Parse(string listing, int defaultDisc,
        Dictionary<Tuple<int, string, int>, List<int>> groups, IList<int> discs, IList<double> seconds)
    {
        return Organizer.ParseForClips(listing, defaultDisc, groups ?? new Dictionary<Tuple<int, string, int>, List<int>>(),
            new Dictionary<int, int>(), discs, seconds);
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

/// <summary>
/// The Explorer-style folder picker (IFileOpenDialog in folder mode). It is resizable, remembers its size, and has
/// an address bar, unlike the small tree view of FolderBrowserDialog. Falls back to FolderBrowserDialog if the shell
/// dialog is unavailable. Returns null when cancelled.
/// </summary>
internal static class FolderPicker
{
    public static string Pick(IWin32Window owner, string title, string startFolder, bool allowNewFolder)
    {
        try { return PickShell(owner, title, startFolder); }
        catch (COMException) { }
        catch (InvalidCastException) { }
        using (var picker = new FolderBrowserDialog { Description = title, ShowNewFolderButton = allowNewFolder,
            SelectedPath = Directory.Exists(startFolder) ? startFolder : "" })
            return picker.ShowDialog(owner) == DialogResult.OK ? picker.SelectedPath : null;
    }

    private static string PickShell(IWin32Window owner, string title, string startFolder)
    {
        const uint PickFolders = 0x20, ForceFileSystem = 0x40, NoChangeDir = 0x8, PathMustExist = 0x800;
        const int Cancelled = unchecked((int)0x800704C7);
        var dialog = (IFileDialog)new FileOpenDialog();
        try
        {
            uint options;
            dialog.GetOptions(out options);
            dialog.SetOptions(options | PickFolders | ForceFileSystem | NoChangeDir | PathMustExist);
            dialog.SetTitle(title);
            if (Directory.Exists(startFolder))
            {
                IShellItem folder;
                Guid shellItem = typeof(IShellItem).GUID;
                if (SHCreateItemFromParsingName(startFolder, IntPtr.Zero, ref shellItem, out folder) == 0)
                    dialog.SetFolder(folder);
            }
            uint cookie;
            dialog.Advise(new Enlarger(), out cookie);
            int result = dialog.Show(owner == null ? IntPtr.Zero : owner.Handle);
            dialog.Unadvise(cookie);
            if (result == Cancelled) return null;
            if (result != 0) throw new COMException("The folder picker failed.", result);
            IShellItem picked;
            dialog.GetResult(out picked);
            string path;
            picked.GetDisplayName(0x80058000, out path); // SIGDN_FILESYSPATH
            return path;
        }
        finally { Marshal.ReleaseComObject(dialog); }
    }

    /// <summary>Makes the dialog tall when it first opens: 80% of the screen's working height, centered.</summary>
    private sealed class Enlarger : IFileDialogEvents
    {
        private bool done;

        public int OnFolderChange(IFileDialog dialog)
        {
            if (done) return 0;
            done = true;
            IntPtr window;
            try { ((IOleWindow)dialog).GetWindow(out window); }
            catch (InvalidCastException) { return 0; }
            // The dialog restores its remembered placement after this event, so resize once it has appeared.
            var timer = new Timer { Interval = 30 };
            timer.Tick += delegate {
                timer.Dispose();
                Resize(window);
            };
            timer.Start();
            return 0;
        }

        private static void Resize(IntPtr window)
        {
            {
                Rectangle area = Screen.FromHandle(window).WorkingArea;
                RECT bounds;
                if (!GetWindowRect(window, out bounds)) return;
                int width = Math.Max(bounds.Right - bounds.Left, Math.Min(area.Width * 6 / 10, area.Width));
                int height = Math.Max(bounds.Bottom - bounds.Top, area.Height * 8 / 10);
                SetWindowPos(window, IntPtr.Zero, area.Left + (area.Width - width) / 2, area.Top + (area.Height - height) / 2,
                    width, height, 0x0004 | 0x0010); // SWP_NOZORDER | SWP_NOACTIVATE
            }
        }

        public int OnFileOk(IFileDialog dialog) { return 0; }
        public int OnFolderChanging(IFileDialog dialog, IShellItem folder) { return 0; }
        public int OnSelectionChange(IFileDialog dialog) { return 0; }
        public int OnShareViolation(IFileDialog dialog, IShellItem item, out int response) { response = 0; return 0; }
        public int OnTypeChange(IFileDialog dialog) { return 0; }
        public int OnOverwrite(IFileDialog dialog, IShellItem item, out int response) { response = 0; return 0; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out RECT bounds);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    [ComImport, Guid("00000114-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IOleWindow
    {
        void GetWindow(out IntPtr window);
        void ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool enter);
    }

    [ComImport, Guid("973510DB-7D7F-452B-8975-74A85828D354"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileDialogEvents
    {
        [PreserveSig] int OnFileOk(IFileDialog dialog);
        [PreserveSig] int OnFolderChanging(IFileDialog dialog, IShellItem folder);
        [PreserveSig] int OnFolderChange(IFileDialog dialog);
        [PreserveSig] int OnSelectionChange(IFileDialog dialog);
        [PreserveSig] int OnShareViolation(IFileDialog dialog, IShellItem item, out int response);
        [PreserveSig] int OnTypeChange(IFileDialog dialog);
        [PreserveSig] int OnOverwrite(IFileDialog dialog, IShellItem item, out int response);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid id, out IShellItem item);

    [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
    private class FileOpenDialog { }

    // Methods are declared in vtable order up to the last one used.
    [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileDialog
    {
        [PreserveSig] int Show(IntPtr parent);
        void SetFileTypes(uint count, IntPtr filters);
        void SetFileTypeIndex(uint index);
        void GetFileTypeIndex(out uint index);
        void Advise(IFileDialogEvents events, out uint cookie);
        void Unadvise(uint cookie);
        void SetOptions(uint options);
        void GetOptions(out uint options);
        void SetDefaultFolder(IShellItem item);
        void SetFolder(IShellItem item);
        void GetFolder(out IShellItem item);
        void GetCurrentSelection(out IShellItem item);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
        void GetResult(out IShellItem item);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr bindContext, ref Guid handler, ref Guid id, out IntPtr result);
        void GetParent(out IShellItem parent);
        void GetDisplayName(uint form, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }
}
