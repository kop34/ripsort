using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using static Listing;

/// <summary>
/// The main window: the clip list with its toolbar, and the dialogs for matching and export. The Avalonia
/// counterpart of the Windows Forms app in RipSort.cs; both keep their logic in RipSort.Core.
/// </summary>
internal sealed class MainWindow : Window
{
    private static readonly Dictionary<Key, string> CategoryShortcuts = new Dictionary<Key, string> {
        { Key.F, "featurettes" }, { Key.M, "Main feature" }, { Key.E, "extras" },
        { Key.B, "behind the scenes" }, { Key.D, "deleted scenes" }, { Key.O, "other" },
        { Key.I, "interviews" }, { Key.N, "scenes" }, { Key.A, "samples" }, { Key.H, "shorts" },
        { Key.C, "clips" }, { Key.T, "trailers" }
    };
    private readonly ObservableCollection<Row> rows = new ObservableCollection<Row>();
    private readonly TextBox movie = new TextBox();
    private readonly DataGrid grid;
    private readonly TextBlock status = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Button open = Ui.Button("Open rip folder"), addDisc = Ui.Button("Add disc folder"),
        resume = Ui.Button("Resume draft"), matchExtras = Ui.Button("Match pasted extras"),
        categorize = Ui.Button("Auto-categorize"), export = Ui.Button("Review and export", true), reset = Ui.Button("Reset");
    private readonly List<Button> playback = new List<Button>();
    private readonly HashSet<string> discFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private readonly string vlc = Platform.FindVlc();
    private readonly DispatcherTimer draftTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
    private readonly string draftPath;
    private Guid draftId = Guid.NewGuid();
    private string sourceFolder;
    private bool busy, closeAnyway;
#if DEV
    private MatchRecord lastMatch;
#endif

    private string DraftDirectory { get { return Path.Combine(Path.GetDirectoryName(draftPath), "movies"); } }
    private string ExportPreference { get { return Path.Combine(Path.GetDirectoryName(draftPath), "export-folder.txt"); } }
    private string PreferredReleases { get { return Path.Combine(Path.GetDirectoryName(draftPath), "preferred-countries.txt"); } }

    public MainWindow(string draftFile = null)
    {
        // Keep the Windows app's storage location so drafts and export preferences carry over between the two apps.
        draftPath = draftFile ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JellyfinDiscOrganizer", "draft.xml");
        Title = "Rip Sort";
        Width = 1000;
        Height = 575;
        MinWidth = 720;
        MinHeight = 410;
        WindowState = WindowState.Maximized;
        Background = Ui.Canvas;
        Foreground = Ui.Ink;
        var logo = Ui.Logo();
        Icon = new WindowIcon(logo);

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(0, 0, 0, 8) };
        var title = new TextBlock { Text = "Rip Sort", FontSize = 26, FontWeight = FontWeight.Bold, Foreground = Ui.Gold,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        header.Children.Add(new Image { Source = logo, Width = 56, Height = 56 });
        Grid.SetColumn(title, 1);
        header.Children.Add(title);
        Grid.SetColumn(reset, 2);
        header.Children.Add(reset);

        var toolbar = new WrapPanel();
        toolbar.Children.AddRange(new Control[] { open, addDisc, resume, matchExtras, categorize, export });
#if DEV
        Title = "Rip Sort Dev";
        var saveCase = Ui.Button("Save test case");
        saveCase.Click += async delegate {
            try { status.Text = "Test case saved to " + SaveTestCase(); }
            catch (Exception error) { await ShowError(error); }
        };
        toolbar.Children.Add(saveCase);
#endif
        var name = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(0, 0, 0, 8) };
        name.Children.Add(Ui.Text("Movie folder"));
        movie.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(movie, 1);
        name.Children.Add(movie);

        grid = new DataGrid {
            ItemsSource = rows, CanUserSortColumns = true, CanUserResizeColumns = true, CanUserReorderColumns = false,
            SelectionMode = DataGridSelectionMode.Single, HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.All
        };
        grid.Columns.Add(new DataGridTextColumn { Header = "Disc / Source file", Binding = new ReflectionBinding(nameof(Row.Source)),
            IsReadOnly = true, Width = new DataGridLength(38, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header = "Runtime", Binding = new ReflectionBinding(nameof(Row.Runtime)),
            IsReadOnly = true, SortMemberPath = nameof(Row.Duration), Width = new DataGridLength(13, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTemplateColumn { Header = "Category", SortMemberPath = nameof(Row.Category),
            Width = new DataGridLength(22, DataGridLengthUnitType.Star),
            CellTemplate = new FuncDataTemplate<Row>((row, scope) => new ComboBox {
                ItemsSource = global::Clip.Categories, HorizontalAlignment = HorizontalAlignment.Stretch,
                [!Avalonia.Controls.Primitives.SelectingItemsControl.SelectedItemProperty] =
                    new ReflectionBinding(nameof(Row.Category)) { Mode = BindingMode.TwoWay }
            }) });
        grid.Columns.Add(new DataGridTextColumn { Header = "Extra name / version label",
            Binding = new ReflectionBinding(nameof(Row.Name)) { Mode = BindingMode.TwoWay },
            Width = new DataGridLength(27, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTemplateColumn { Header = "Skip", SortMemberPath = nameof(Row.Skipped),
            Width = new DataGridLength(56),
            CellTemplate = new FuncDataTemplate<Row>((row, scope) => new CheckBox {
                HorizontalAlignment = HorizontalAlignment.Center,
                [!CheckBox.IsCheckedProperty] = new ReflectionBinding(nameof(Row.Skipped)) { Mode = BindingMode.TwoWay }
            }) });
        grid.LoadingRow += (sender, args) => args.Row[!Visual.OpacityProperty] = new ReflectionBinding(nameof(Row.Opacity));
        grid.SelectionChanged += delegate { UpdatePlayback(); };
        grid.DoubleTapped += delegate { if (grid.CurrentColumn != null && grid.CurrentColumn.DisplayIndex == 0) Play(0); };
        grid.AddHandler(KeyDownEvent, GridKey, RoutingStrategies.Tunnel);

        var player = Ui.Line(Ui.Text("Play selected clip"));
        player.Margin = new Thickness(0, 8, 0, 0);
        foreach (var item in new[] { Tuple.Create("Start", 0.0), Tuple.Create("25%", 0.25), Tuple.Create("50%", 0.5), Tuple.Create("75%", 0.75) })
        {
            var button = Ui.Button(item.Item1);
            button.Tag = item.Item2;
            button.Click += delegate { Play((double)button.Tag); };
            playback.Add(button);
            player.Children.Add(button);
        }
        var shortcuts = CategoryShortcuts.Select(item => item.Key + " " + item.Value).ToArray();
        var guide = new Border { Background = Ui.Surface, Padding = new Thickness(6), Child = Ui.Text(
            "Clip list shortcuts   ·   Space plays from start   ·   S toggles Skip\n" +
            string.Join("   ·   ", shortcuts.Take(6)) + "\n" + string.Join("   ·   ", shortcuts.Skip(6))) };

        var layout = Ui.Rows(3, header, toolbar, name, grid, player, guide, status);
        layout.Margin = new Thickness(16);
        Content = layout;

        open.Click += async delegate { await OpenFolder(false); };
        addDisc.Click += async delegate { await OpenFolder(true); };
        resume.Click += async delegate { await ResumeDraft(); };
        reset.Click += async delegate { await ResetMovie(); };
        matchExtras.Click += async delegate { await MatchExtras(); };
        categorize.Click += delegate { CategorizeExtras(); };
        export.Click += async delegate { await Export(); };
        status.Text = "Open a folder containing the MKV files from one DVD.";
        SetBusy(false);
        try { RestoreDraft(); }
        catch (Exception error) { status.Text = "Could not restore draft. " + error.Message; }
        movie.TextChanged += delegate { ScheduleDraftSave(); };
        draftTimer.Tick += delegate {
            draftTimer.Stop();
            try { SaveDraft(); }
            catch (Exception error) { status.Text = "Could not save draft. " + error.Message; }
        };
        Closing += CloseWithDraft;
        UpdatePlayback();
    }

    private void GridKey(object sender, KeyEventArgs args)
    {
        var row = grid.SelectedItem as Row;
        // Typing a name, or choosing in an open category list, keeps its keys.
        if (row == null || args.KeyModifiers != KeyModifiers.None || args.Source is TextBox ||
            (args.Source is ComboBox && ((ComboBox)args.Source).IsDropDownOpen)) return;
        string category;
        if (args.Key == Key.Space) Play(0);
        else if (args.Key == Key.S) row.Skipped = !row.Skipped;
        else if (CategoryShortcuts.TryGetValue(args.Key, out category)) row.Category = category;
        else return;
        args.Handled = true;
    }

    /// <summary>The loaded clips in the grid's current order, sorted or not.</summary>
    private List<Clip> GridClips()
    {
        var view = grid.CollectionView as IEnumerable<object>;
        return (view != null ? view.OfType<Row>() : rows).Select(row => row.Clip).ToList();
    }

    private void ShowClips()
    {
        foreach (var row in rows) row.Refresh();
        ScheduleDraftSave();
    }

    private void AddClipRow(Clip clip)
    {
        clip.LoadOrder = rows.Count;
        rows.Add(new Row(clip) { Edited = ScheduleDraftSave });
    }

    private void ScheduleDraftSave()
    {
        draftTimer.Stop();
        draftTimer.Start();
    }

    private void SaveDraft()
    {
        if (rows.Count == 0) return;
        Draft.Write(draftPath, new Draft { Movie = movie.Text ?? "", Id = draftId, LastFolder = sourceFolder, Clips = GridClips() }.ToXml());
    }

    private void RestoreDraft()
    {
        if (File.Exists(draftPath)) LoadDraft(XElement.Load(draftPath));
    }

    private void ArchiveDraft()
    {
        if (rows.Count == 0) return;
        grid.CommitEdit();
        SaveDraft();
        Draft.Write(Path.Combine(DraftDirectory, draftId.ToString("N") + ".xml"), XElement.Load(draftPath));
    }

    private void LoadDraft(XElement draft)
    {
        var loaded = Draft.FromXml(draft);
        var clips = loaded.Clips;
        if (clips.Count == 0) return;
        draftId = loaded.Id;
        rows.Clear();
        discFolders.Clear();
        sourceFolder = loaded.LastFolder;
        movie.Text = loaded.Movie;
        foreach (var clip in clips)
        {
            discFolders.Add(Path.GetDirectoryName(clip.Path));
            AddClipRow(clip);
        }
        SetBusy(false);
        UpdatePlayback();
        int missing = clips.Count(clip => !File.Exists(clip.Path));
        status.Text = missing == 0
            ? string.Format("Restored draft with {0} clips from {1} disc folder(s).", clips.Count, discFolders.Count)
            : string.Format("Draft restored. {0} source files are unavailable. Reconnect the drive or restore the files before exporting.", missing);
    }

    private async Task ResumeDraft()
    {
        try
        {
            if (!Directory.Exists(DraftDirectory))
            {
                status.Text = "Other movie drafts appear here after you open a new movie.";
                return;
            }
            var drafts = new List<Option<XElement>>();
            foreach (string path in Directory.GetFiles(DraftDirectory, "*.xml").OrderByDescending(File.GetLastWriteTime))
            {
                if (Path.GetFileNameWithoutExtension(path) == draftId.ToString("N")) continue;
                try
                {
                    XElement draft = XElement.Load(path);
                    var clip = draft.Element("clip");
                    if (clip == null) continue;
                    drafts.Add(new Option<XElement>((string)draft.Attribute("movie") + "  ·  " +
                        Path.GetDirectoryName((string)clip.Attribute("path")), draft));
                }
                catch (System.Xml.XmlException) { }
            }
            if (drafts.Count == 0)
            {
                status.Text = "There are no other saved movie drafts.";
                return;
            }
            var dialog = Ui.Dialog("Resume draft", 610, 340);
            var list = new ListBox { ItemsSource = drafts, SelectedIndex = 0, Background = Ui.Surface };
            var button = Ui.Button("Resume selected movie", true);
            button.Margin = new Thickness(0, 8, 0, 0);
            button.Click += delegate { dialog.Close(list.SelectedItem); };
            dialog.Content = Ui.Rows(0, list, button);
            var chosen = await dialog.ShowDialog<Option<XElement>>(this);
            if (chosen == null) return;
            ArchiveDraft();
            LoadDraft(chosen.Value);
            SaveDraft();
        }
        catch (Exception error) { await ShowError(error); }
    }

    private async Task ResetMovie()
    {
        if (!await Ui.Ask(this, "Reset current movie",
                "Clear this movie and discard its saved draft? Your MKVs and other movie drafts will stay on disk.")) return;
        try
        {
            if (Directory.Exists(DraftDirectory))
                File.Delete(Path.Combine(DraftDirectory, draftId.ToString("N") + ".xml"));
            if (Directory.Exists(Path.GetDirectoryName(draftPath))) File.Delete(draftPath);
            grid.CancelEdit();
            rows.Clear();
            discFolders.Clear();
            movie.Text = "";
            draftTimer.Stop();
            draftId = Guid.NewGuid();
            sourceFolder = null;
            SetBusy(false);
            UpdatePlayback();
            status.Text = "Current movie cleared. Open a rip folder to start again.";
        }
        catch (Exception error) { await ShowError(error); }
    }

    private async void CloseWithDraft(object sender, WindowClosingEventArgs args)
    {
        if (busy) { args.Cancel = true; return; }
        if (closeAnyway) return;
        grid.CommitEdit();
        try { SaveDraft(); }
        catch (Exception error)
        {
            args.Cancel = true;
            if (!await Ui.Ask(this, Title, "Could not save your latest edits. Close anyway?\n\n" + error.Message)) return;
            closeAnyway = true;
            Close();
        }
    }

    private void UpdatePlayback()
    {
        var row = grid.SelectedItem as Row;
        foreach (var button in playback)
            button.IsEnabled = !busy && vlc != null && row != null && ((double)button.Tag == 0 || row.Duration > TimeSpan.Zero);
    }

    private async Task OpenFolder(bool append)
    {
        string startingFolder = Directory.Exists(sourceFolder) ? sourceFolder : Platform.DefaultFolder;
        if (append) startingFolder = Path.GetDirectoryName(startingFolder) ?? startingFolder;
        string folder = await Ui.PickFolder(this, append ? "Add a disc folder containing MakeMKV rips"
            : "Select a folder containing MakeMKV rips", startingFolder);
        if (folder == null) return;
        try
        {
            if (append && discFolders.Contains(folder))
                throw new IOException("This disc folder is already loaded.");
            var paths = Directory.GetFiles(folder).Where(path => string.Equals(Path.GetExtension(path), ".mkv", StringComparison.OrdinalIgnoreCase)).ToList();
            if (paths.Count == 0) throw new IOException("This folder contains no MKV files.");
            var clips = paths.Select(path => new Clip {
                Path = path, Name = Path.GetFileNameWithoutExtension(path), Duration = Mkv.ReadDuration(path)
            }).OrderByDescending(clip => clip.Duration).ThenBy(clip => clip.Name).ToList();
            if (!append)
            {
                ArchiveDraft();
                draftId = Guid.NewGuid();
                movie.Text = new DirectoryInfo(folder).Name;
                rows.Clear();
                discFolders.Clear();
            }
            grid.CommitEdit();
            sourceFolder = folder;
            discFolders.Add(folder);
            string discLabel = "Disc " + discFolders.Count;
            var usedNames = new HashSet<string>(rows.Select(row => (row.Name ?? "").Trim()), StringComparer.OrdinalIgnoreCase);
            foreach (Clip clip in clips)
            {
                string name = clip.Name;
                for (int suffix = 2; !usedNames.Add(clip.Name); suffix++)
                    clip.Name = discLabel + " - " + name + (suffix == 2 ? "" : " (" + (suffix - 1) + ")");
                clip.Source = discLabel + " / " + Path.GetFileName(clip.Path);
                AddClipRow(clip);
            }
            SetBusy(false);
            ScheduleDraftSave();
            UpdatePlayback();
            status.Text = vlc == null ? "VLC was not found in the standard install folders. Export is still available."
                : string.Format("{0} clips from {1} disc folder(s). Choose the main feature and categorize the extras.", rows.Count, discFolders.Count);
        }
        catch (Exception error) { await ShowError(error); }
    }

    private void Play(double fraction)
    {
        var row = grid.SelectedItem as Row;
        if (row != null) PlayClip(row.Clip, fraction);
    }

    private async void PlayClip(Clip clip, double fraction)
    {
        if (vlc == null || clip == null) return;
        try { Platform.PlayInVlc(vlc, clip.Path, (int)(clip.Duration.TotalSeconds * fraction)); }
        catch (Exception error) { await ShowError(error); }
    }

    private void CategorizeExtras()
    {
        grid.CommitEdit();
        int changed = 0;
        foreach (var row in rows)
        {
            if (row.Skipped || row.Category != "extras") continue;
            string category = SuggestCategory(row.Name ?? "");
            if (category == "extras") continue;
            row.Category = category;
            changed++;
        }
        status.Text = changed == 0 ? "No uncategorized extras had a recognizable category."
            : string.Format("Categorized {0} extras. You can adjust any category in the list.", changed);
    }

    private async Task MatchExtras()
    {
        grid.CommitEdit();
        var dialog = Ui.Dialog("Match pasted extras", 1000, 560);
        var prefer = new TextBox { Width = 360,
            Text = File.Exists(PreferredReleases) ? File.ReadAllText(PreferredReleases).Trim() : "" };
        var preferHint = Ui.Text("e.g. United Kingdom, Scandinavia");
        preferHint.Foreground = Ui.Muted;
        var preferRow = Ui.Line(Ui.Text("Preferred countries:"), prefer, preferHint);
        preferRow.Margin = new Thickness(0, 0, 0, 8);
        var description = Ui.Text("Paste the Extras listing, or a whole DVDCompare page (select all, then copy). " +
            "Each loaded disc folder is matched to the listed disc whose runtimes it fits.");
        var input = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, Margin = new Thickness(0, 6, 0, 6) };
        // Pages list a dozen or more releases; show them all.
        var release = new ComboBox { Width = 820, MaxDropDownHeight = 800 };
        var releaseRow = Ui.Line(Ui.Text("Release to match:"), release);
        releaseRow.IsVisible = false;
        releaseRow.Margin = new Thickness(0, 0, 0, 6);
        var action = Ui.Button("Find matches", true);
        dialog.Content = Ui.Rows(2, preferRow, description, input, releaseRow, action);

        int defaultDisc = discFolders.Count == 1 ? 1 : 0;
        var eligible = GridClips().Where(clip => !clip.Skipped && clip.Seconds > 0).ToList();
        var clipDiscs = eligible.Select(clip => clip.Disc).ToList();
        var clipSeconds = eligible.Select(clip => clip.Seconds).ToList();
        var releases = new List<Tuple<string, string>>();
        Action refreshReleases = delegate {
            releases = SplitReleases(input.Text);
            releaseRow.IsVisible = releases.Count > 0;
            if (releases.Count == 0)
            {
                release.ItemsSource = null;
                return;
            }
            var labels = new List<string>();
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
                labels.Add(item.Item1 + (listed.Count == 0 ? "  ·  no runtimes"
                    : string.Format("  ·  {0} timed, {1} fit your clips", timed.Count, fit))
                    + (fit > 0 && moved.Length > 0 ? "  ·  " + moved : ""));
                return ScoreRelease(timed, clipDiscs, clipSeconds);
            }).ToList();
            release.ItemsSource = labels;
            release.SelectedIndex = PickRelease(releases.Select(item => item.Item1).ToList(), scores, ParsePreferred(prefer.Text));
        };
        input.TextChanged += delegate { refreshReleases(); };
        prefer.TextChanged += delegate {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(PreferredReleases));
                File.WriteAllText(PreferredReleases, (prefer.Text ?? "").Trim());
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (releases.Count > 0) refreshReleases();
        };
        action.Click += async delegate {
            string listing = releases.Count > 0 && release.SelectedIndex >= 0 ? releases[release.SelectedIndex].Item2 : input.Text ?? "";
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
            if (!await ReviewMatches(dialog, entries, candidates, choices)) return;
#if DEV
            lastMatch = new MatchRecord {
                Listing = input.Text,
                Release = releases.Count > 0 && release.SelectedIndex >= 0 ? releases[release.SelectedIndex].Item1 : null,
                Prefer = (prefer.Text ?? "").Trim(),
                ListedNames = new HashSet<string>(entries.Select(entry => entry.Item3)),
                AutoMatch = new Dictionary<Clip, string>()
            };
            for (int i = 0; i < entries.Count; i++)
                if (match.Picked[i] >= 0) lastMatch.AutoMatch[eligible[match.Picked[i]]] = entries[i].Item3;
#endif
            MatchGuide.ApplyChoices(match, choices);
            await MatchGuide.GuideRemaining(GridClips(), match, choices, proposal => {
                ShowClips();
                return ReviewOneMatch(dialog, proposal);
            });
            ShowClips();
            status.Text = "Match review complete. Review your selections before exporting.";
            dialog.Close();
        };
        await dialog.ShowDialog(this);
    }

    private async Task<bool> ReviewMatches(Window owner, List<Tuple<int, int, string>> entries,
        List<List<Clip>> candidates, Clip[] choices)
    {
        var dialog = Ui.Dialog("Review runtime matches", 960, 475);
        Func<Clip, string> describe = clip => clip.Source + "  " + clip.Duration.ToString(@"hh\:mm\:ss\.f");
        Func<int, string> line = index => {
            var entry = entries[index];
            string result = choices[index] != null ? describe(choices[index]) :
                candidates[index].Count == 0 ? "No match" : candidates[index].Count + " candidate(s) · review";
            return "Disc " + entry.Item1 + "  " + TimeSpan.FromSeconds(entry.Item2).ToString(@"hh\:mm\:ss") +
                "  " + entry.Item3 + "  →  " + result;
        };
        var items = new ObservableCollection<string>(Enumerable.Range(0, entries.Count).Select(line));
        var listing = new ListBox { ItemsSource = items, Background = Ui.Surface };
        var picker = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 8, 0, 0) };
        var detail = Ui.Text("");
        detail.Margin = new Thickness(0, 6, 0, 6);
        var preview = Ui.Button("Preview selected clip in VLC");
        var apply = Ui.Button("Apply names and continue", true);
        dialog.Content = Ui.Rows(1, Ui.Text("DVDCompare listing and rip matches (within 2 seconds)"), listing, picker, detail,
            Ui.Line(preview, apply));
        bool changing = false;
        listing.SelectionChanged += delegate {
            if (changing || listing.SelectedIndex < 0) return;
            changing = true;
            int index = listing.SelectedIndex;
            var options = new[] { new Option<Clip>("Leave unmatched", null) }
                .Concat(candidates[index].Select(clip => new Option<Clip>(describe(clip), clip))).ToList();
            picker.ItemsSource = options;
            picker.SelectedIndex = choices[index] == null ? 0 : candidates[index].IndexOf(choices[index]) + 1;
            preview.IsEnabled = vlc != null && picker.SelectedIndex > 0;
            detail.Text = candidates[index].Count == 0 ? "No rip on this disc is within two seconds." : "Choose a candidate to assign this name.";
            changing = false;
        };
        picker.SelectionChanged += delegate {
            if (changing || picker.SelectedIndex < 0 || listing.SelectedIndex < 0) return;
            int index = listing.SelectedIndex;
            var clip = ((Option<Clip>)picker.SelectedItem).Value;
            preview.IsEnabled = vlc != null && clip != null;
            if (clip != null && !clip.CanNameMatch(entries[index].Item1))
            {
                detail.Text = "This clip already has a name or category. Its existing assignment is preserved.";
                return;
            }
            if (clip != null && Array.IndexOf(choices, clip) >= 0 && choices[index] != clip)
            {
                detail.Text = "This clip is assigned to another entry. Clear that assignment first.";
                return;
            }
            choices[index] = clip;
            changing = true;
            items[index] = line(index);
            listing.SelectedIndex = index;
            changing = false;
            detail.Text = clip == null ? "This entry will stay unmatched." : "Selected " + describe(clip);
        };
        preview.Click += delegate {
            var option = picker.SelectedItem as Option<Clip>;
            if (option != null && option.Value != null) PlayClip(option.Value, 0.25);
        };
        apply.Click += delegate { dialog.Close(true); };
        listing.SelectedIndex = 0;
        return await dialog.ShowDialog<bool>(owner);
    }

    private async Task<Review> ReviewOneMatch(Window owner, Proposal proposal)
    {
        var candidates = proposal.Candidates;
        var dialog = Ui.Dialog(proposal.Title, 760, 460);
        var explanation = new TextBox { Text = proposal.Details, IsReadOnly = true, AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap };
        var picker = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = candidates.Select(clip =>
            clip.Source + "   " + DisplayRuntime(clip.Seconds) + "   (" +
            (clip.Seconds - proposal.Expected).ToString("+0.0;-0.0;0.0") + " s)").ToList(), SelectedIndex = 0 };
        var name = new TextBox { Text = proposal.SuggestedName };
        var category = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = global::Clip.Categories.Where(item => item != "Main feature").ToList(),
            SelectedItem = SuggestCategory(proposal.SuggestedName) };
        var apply = Ui.Button(proposal.ApplyLabel ?? (proposal.Compilation ? "Use Play All and skip individual clips" : "Apply and continue"), true);
        var next = Ui.Button(proposal.Compilation ? "Keep individual clips" : "Leave unmatched");
        var preview = Ui.Button("Preview in VLC");
        var stop = Ui.Button("Stop review");
        preview.IsEnabled = vlc != null;
        preview.Click += delegate { PlayClip(candidates[picker.SelectedIndex], 0); };
        apply.Click += delegate {
            string cleaned = CleanExtraName(name.Text ?? "");
            if (cleaned.Length == 0) { name.Focus(); return; }
            var clip = candidates[picker.SelectedIndex];
            clip.Name = cleaned;
            clip.Category = (string)category.SelectedItem;
            dialog.Close(Review.Apply);
        };
        next.Click += delegate { dialog.Close(Review.Leave); };
        stop.Click += delegate { dialog.Close(Review.Stop); };
        var fields = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto"),
            Margin = new Thickness(0, 8, 0, 8) };
        var nameLabel = Ui.Text("Extra name");
        var categoryLabel = Ui.Text("Category");
        nameLabel.Margin = categoryLabel.Margin = new Thickness(0, 0, 8, 6);
        Grid.SetColumn(name, 1);
        Grid.SetRow(categoryLabel, 1);
        Grid.SetRow(category, 1);
        Grid.SetColumn(category, 1);
        fields.Children.AddRange(new Control[] { nameLabel, name, categoryLabel, category });
        var label = Ui.Text("Candidate rip");
        label.Margin = new Thickness(0, 8, 0, 4);
        dialog.Content = Ui.Rows(0, explanation, label, picker, fields, Ui.Line(apply, next, preview, stop));
        // Closing the window stops the review, as Stop review does.
        return await dialog.ShowDialog<Review?>(owner) ?? Review.Stop;
    }

    private async Task Export()
    {
        grid.CommitEdit();
        if (rows.Count == 0) return;
        var clips = rows.Select(row => row.Clip).OrderBy(clip => clip.LoadOrder).ToList();
        string defaultName = new DirectoryInfo(Path.GetDirectoryName(clips[0].Path)).Name;
        string title = (movie.Text ?? "").Trim();
        if (string.Equals(title, defaultName, StringComparison.OrdinalIgnoreCase) &&
            !await Ui.Ask(this, "Confirm movie folder name", "The movie folder still uses the first rip folder's name:\n\n" +
                title + "\n\nAre you sure you want to continue with this name?"))
        {
            movie.Focus();
            movie.SelectAll();
            return;
        }
        try
        {
            string root = File.Exists(ExportPreference) ? File.ReadAllText(ExportPreference).Trim() : Platform.DefaultFolder;
            if (string.IsNullOrWhiteSpace(root)) root = Platform.DefaultFolder;
            var confirmed = await Confirm(clips, root);
            if (confirmed == null) return;
            root = confirmed.Item1;
            var plan = confirmed.Item2;
#if DEV
            string caseFolder = SaveTestCase();
            // What the export actually writes, after any last edits in Review export. Not read by the eval.
            File.WriteAllLines(Path.Combine(caseFolder, "export.txt"),
                new[] { "# The final export: source file, tab, destination under the export folder. Not read by the eval." }
                .Concat(plan.Files.Select(file => Path.GetFileName(file.Key) + "\t"
                    + file.Value.Substring(root.Length).TrimStart('\\', '/'))));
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
            await ShowError(error);
        }
        finally { SetBusy(false); }
    }

#if DEV
    private string SaveTestCase()
    {
        grid.CommitEdit();
        return TestCase.Save(movie.Text ?? "", GridClips(), discFolders.Count, lastMatch);
    }
#endif

    /// <summary>Shows the export plan; returns the destination and the plan to copy, or null.</summary>
    private async Task<Tuple<string, ExportPlan>> Confirm(List<Clip> clips, string root)
    {
        string destination = root;
        ExportPlan reviewed = null;
        string title = (movie.Text ?? "").Trim();
        var dialog = Ui.Dialog("Review export", 780, 390);
        var heading = Ui.Text("");
        var list = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
            Margin = new Thickness(0, 8, 0, 8) };
        var copy = Ui.Button("Copy files", true);
        var back = Ui.Button("Back");
        var change = Ui.Button("Change destination");
        var buttons = Ui.Line(change, back, copy);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        dialog.Content = Ui.Rows(1, heading, list, buttons);
        Action refresh = delegate {
            reviewed = null;
            copy.IsEnabled = false;
            heading.Text = Path.Combine(destination, title);
            try
            {
                var candidate = new ExportPlan(destination, title, clips);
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
                copy.IsEnabled = reviewed != null;
            }
            catch (Exception error) { list.Text = error.Message; }
        };
        change.Click += async delegate {
            string picked = await Ui.PickFolder(dialog, "Choose the folder that will contain the movie folder", destination);
            if (picked == null) return;
            destination = picked;
            refresh();
        };
        copy.Click += delegate {
            refresh();
            if (reviewed != null) dialog.Close(true);
        };
        back.Click += delegate { dialog.Close(false); };
        refresh();
        return await dialog.ShowDialog<bool>(this) ? Tuple.Create(destination, reviewed) : null;
    }

    private void SetBusy(bool value)
    {
        busy = value;
        bool loaded = !value && rows.Count > 0;
        open.IsEnabled = !value;
        resume.IsEnabled = !value;
        addDisc.IsEnabled = matchExtras.IsEnabled = categorize.IsEnabled = export.IsEnabled = reset.IsEnabled = loaded;
        grid.IsEnabled = !value;
        movie.IsEnabled = !value;
        UpdatePlayback();
    }

    private Task ShowError(Exception error)
    {
        return Ui.Tell(this, error.Message);
    }
}

/// <summary>A list or combo box item: what it shows and the value behind it.</summary>
internal sealed class Option<T>
{
    public readonly string Text;
    public readonly T Value;

    public Option(string text, T value)
    {
        Text = text;
        Value = value;
    }

    public override string ToString() { return Text; }
}
