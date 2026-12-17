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
using static Listing;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new Organizer());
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
    // The last applied match, for the dev build's test cases; null until one is applied.
    private MatchRecord lastMatch;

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
        category.Items.AddRange(Clip.Categories);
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
            if (args.RowIndex >= 0) StoreCell(grid.Rows[args.RowIndex], args.ColumnIndex);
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
        Draft.Write(draftPath, new Draft { Movie = movie.Text, Id = draftId, LastFolder = sourceFolder, Clips = GridClips() }.ToXml());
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
        Draft.Write(Path.Combine(DraftDirectory, draftId.ToString("N") + ".xml"), XElement.Load(draftPath));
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
        var loaded = Draft.FromXml(draft);
        var clips = loaded.Clips;
        if (clips.Count == 0) return;
        draftId = loaded.Id;
        grid.Rows.Clear();
        discFolders.Clear();
        sourceFolder = loaded.LastFolder;
        movie.Text = loaded.Movie;
        foreach (var clip in clips)
        {
            discFolders.Add(Path.GetDirectoryName(clip.Path));
            AddClipRow(clip);
        }
        export.Enabled = true;
        addDisc.Enabled = true;
        matchExtras.Enabled = true;
        categorize.Enabled = true;
        reset.Enabled = true;
        UpdatePlayback();
        int missing = clips.Count(clip => !File.Exists(clip.Path));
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

    private void AddClipRow(Clip clip)
    {
        clip.LoadOrder = grid.Rows.Count;
        int row = grid.Rows.Add(clip.Source, clip.Duration > TimeSpan.Zero
            ? clip.Duration.ToString(@"hh\:mm\:ss") : "Unknown", clip.Category, clip.Name, clip.Skipped);
        grid.Rows[row].Tag = clip;
    }

    private static bool IsSkipped(DataGridViewRow row)
    {
        return row.Cells[SkipColumn].Value is bool && (bool)row.Cells[SkipColumn].Value;
    }

    // Each row's Tag is its Clip. Edits in the grid are stored on the clip as they are made, and ShowClips shows
    // changes that matching made to the clips, so either side can be read at any time.
    private static void StoreCell(DataGridViewRow row, int column)
    {
        var clip = row.Tag as Clip;
        if (clip == null) return;
        if (column == 2) clip.Category = (string)row.Cells[2].Value;
        else if (column == 3) clip.Name = Convert.ToString(row.Cells[3].Value);
        else if (column == SkipColumn) clip.Skipped = IsSkipped(row);
    }

    private void ShowClips()
    {
        foreach (DataGridViewRow row in grid.Rows)
        {
            var clip = (Clip)row.Tag;
            if ((string)row.Cells[2].Value != clip.Category) row.Cells[2].Value = clip.Category;
            if (Convert.ToString(row.Cells[3].Value) != clip.Name) row.Cells[3].Value = clip.Name;
            if (IsSkipped(row) != clip.Skipped) row.Cells[SkipColumn].Value = clip.Skipped;
        }
    }

    /// <summary>The loaded clips in the grid's current order.</summary>
    private List<Clip> GridClips()
    {
        return grid.Rows.Cast<DataGridViewRow>().Select(row => (Clip)row.Tag).ToList();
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
                clip.Source = discLabel + " / " + Path.GetFileName(clip.Path);
                AddClipRow(clip);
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
    private string SaveTestCase()
    {
        grid.EndEdit();
        return TestCase.Save(movie.Text, GridClips(), discFolders.Count, lastMatch);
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
            var eligible = GridClips().Where(clip => !clip.Skipped && clip.Seconds > 0).ToList();
            var clipDiscs = eligible.Select(clip => clip.Disc).ToList();
            var clipSeconds = eligible.Select(clip => clip.Seconds).ToList();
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
                string listing = releases.Count > 0 && release.SelectedIndex >= 0 ? releases[release.SelectedIndex].Item2 : input.Text;
                var match = AutoMatch(listing, defaultDisc, eligible);
                var entries = match.Entries;
                if (entries.Count == 0)
                {
                    description.Text = releases.Count > 0
                        ? "This release lists no runtimes. Choose a release with runtimes and the same extras."
                        : "No timed entries found. Include disc headings for a multi-disc listing.";
                    return;
                }
                var candidates = match.Candidates.Select(list => list.Select(index => eligible[index]).ToList()).ToList();
                var choices = MatchGuide.InitialChoices(match, eligible);
                if (ReviewMatches(dialog, entries, candidates, choices))
                {
                    lastMatch = new MatchRecord {
                        Listing = input.Text,
                        Release = releases.Count > 0 && release.SelectedIndex >= 0 ? releases[release.SelectedIndex].Item1 : null,
                        Prefer = prefer.Text.Trim(),
                        ListedNames = new HashSet<string>(entries.Select(entry => entry.Item3)),
                        AutoMatch = new Dictionary<Clip, string>()
                    };
                    for (int i = 0; i < entries.Count; i++)
                        if (match.Picked[i] >= 0) lastMatch.AutoMatch[eligible[match.Picked[i]]] = entries[i].Item3;
                    MatchGuide.ApplyChoices(match, choices);
                    MatchGuide.GuideRemaining(GridClips(), match, choices, proposal => {
                        ShowClips();
                        return ReviewOneMatch(dialog, proposal);
                    });
                    ShowClips();
                    status.Text = "Match review complete. Review your selections before exporting.";
                    dialog.Close();
                }
            };
            dialog.ShowDialog(this);
        }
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

    private Review ReviewOneMatch(Form owner, Proposal proposal)
    {
        var candidates = proposal.Candidates;
        using (var dialog = new Form { Text = proposal.Title, StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(760, 460), MinimumSize = new Size(650, 360), Font = Font, BackColor = Canvas, ForeColor = Ink, Icon = Icon })
        {
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 5 };
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            for (int i = 0; i < 4; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var explanation = new TextBox { Text = proposal.Details, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical,
                Dock = DockStyle.Fill, BackColor = Surface, ForeColor = Ink };
            var picker = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Surface, ForeColor = Ink };
            foreach (var clip in candidates)
            {
                double difference = clip.Seconds - proposal.Expected;
                picker.Items.Add(clip.Source + "   " + DisplayRuntime(clip.Seconds) +
                    "   (" + difference.ToString("+0.0;-0.0;0.0") + " s)");
            }
            picker.SelectedIndex = 0;
            var name = new TextBox { Text = proposal.SuggestedName, Dock = DockStyle.Fill, BackColor = Surface, ForeColor = Ink };
            var category = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Surface, ForeColor = Ink };
            foreach (string item in Clip.Categories)
                if (item != "Main feature") category.Items.Add(item);
            category.SelectedItem = SuggestCategory(proposal.SuggestedName);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
            var apply = new Button { Text = proposal.ApplyLabel ?? (proposal.Compilation ? "Use Play All and skip individual clips" : "Apply and continue"), AutoSize = true };
            var next = new Button { Text = proposal.Compilation ? "Keep individual clips" : "Leave unmatched", AutoSize = true, DialogResult = DialogResult.No };
            var stop = new Button { Text = "Stop review", AutoSize = true, DialogResult = DialogResult.Cancel };
            var preview = new Button { Text = "Preview in VLC", Enabled = vlc != null, AutoSize = true };
            foreach (var button in new[] { apply, next, preview, stop })
            {
                StyleButton(button, button == apply);
                buttons.Controls.Add(button);
            }
            preview.Click += delegate { PlayClip(candidates[picker.SelectedIndex], 0); };
            apply.Click += delegate {
                string cleaned = CleanExtraName(name.Text);
                if (cleaned.Length == 0) { name.Focus(); return; }
                var clip = candidates[picker.SelectedIndex];
                clip.Name = cleaned;
                clip.Category = (string)category.SelectedItem;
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
            var result = dialog.ShowDialog(owner);
            return result == DialogResult.Yes ? Review.Apply : result == DialogResult.No ? Review.Leave : Review.Stop;
        }
    }

    private bool ReviewMatches(Form owner, List<Tuple<int, int, string>> entries,
        List<List<Clip>> candidates, Clip[] choices)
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
            Func<Clip, string> describe = clip => clip.Source + "  " + clip.Duration.ToString(@"hh\:mm\:ss\.f");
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
                picker.Items.Add(new KeyValuePair<string, Clip>("Leave unmatched", null));
                foreach (var row in candidates[index])
                    picker.Items.Add(new KeyValuePair<string, Clip>(describe(row), row));
                picker.SelectedIndex = choices[index] == null ? 0 : candidates[index].IndexOf(choices[index]) + 1;
                preview.Enabled = vlc != null && picker.SelectedIndex > 0;
                detail.Text = candidates[index].Count == 0 ? "No rip on this disc is within two seconds." : "Choose a candidate to assign this name.";
                changing = false;
            };
            picker.SelectedIndexChanged += delegate {
                if (changing || picker.SelectedIndex < 0 || listing.SelectedIndex < 0) return;
                int index = listing.SelectedIndex;
                var row = ((KeyValuePair<string, Clip>)picker.SelectedItem).Value;
                preview.Enabled = vlc != null && row != null;
                if (row != null && !row.CanNameMatch(entries[index].Item1))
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
                    PlayClip(((KeyValuePair<string, Clip>)picker.SelectedItem).Value, 0.25);
            };
            apply.Click += delegate { dialog.DialogResult = DialogResult.OK; };
            listing.SelectedIndex = 0;
            return dialog.ShowDialog(owner) == DialogResult.OK;
        }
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
