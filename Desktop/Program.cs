using System;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }
}

internal sealed class App : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        Styles.Add(new StyleInclude(new Uri("avares://RipSort/")) {
            Source = new Uri("avares://Avalonia.Controls.DataGrid/Themes/Fluent.xaml")
        });
        RequestedThemeVariant = ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var desktop = ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
        if (desktop != null)
        {
            // --draft <file> keeps drafts and preferences beside that file instead of the shared location, for trying the app out.
            string[] args = desktop.Args ?? new string[0];
            int draft = Array.IndexOf(args, "--draft");
            desktop.MainWindow = new MainWindow(draft >= 0 && draft + 1 < args.Length ? Path.GetFullPath(args[draft + 1]) : null);
        }
        base.OnFrameworkInitializationCompleted();
    }
}

/// <summary>The app's colors and the small helpers every window uses.</summary>
internal static class Ui
{
    public static readonly IBrush Canvas = new SolidColorBrush(Color.FromRgb(16, 17, 19));
    public static readonly IBrush Surface = new SolidColorBrush(Color.FromRgb(32, 33, 36));
    public static readonly IBrush Ink = new SolidColorBrush(Color.FromRgb(243, 240, 233));
    public static readonly IBrush Gold = new SolidColorBrush(Color.FromRgb(218, 169, 48));
    public static readonly IBrush Muted = new SolidColorBrush(Color.FromRgb(150, 150, 150));

    public static Bitmap Logo()
    {
        using (Stream stream = typeof(Ui).Assembly.GetManifestResourceStream("DiscLogo")) return new Bitmap(stream);
    }

    public static Button Button(string text, bool primary = false)
    {
        var button = new Button { Content = text, Margin = new Thickness(0, 0, 6, 6) };
        if (primary)
        {
            button.Background = Gold;
            button.Foreground = Canvas;
        }
        return button;
    }

    public static Window Dialog(string title, double width, double height)
    {
        return new Window {
            Title = title, Width = width, Height = height, MinWidth = Math.Min(width, 540), MinHeight = Math.Min(height, 280),
            Background = Canvas, Foreground = Ink, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Icon = new WindowIcon(Logo())
        };
    }

    /// <summary>A grid of auto-sized rows, except the one given as star, holding the controls in order.</summary>
    public static Grid Rows(int star, params Control[] children)
    {
        var grid = new Grid { Margin = new Thickness(12) };
        for (int i = 0; i < children.Length; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition(i == star ? GridLength.Star : GridLength.Auto));
            Grid.SetRow(children[i], i);
            grid.Children.Add(children[i]);
        }
        return grid;
    }

    public static StackPanel Line(params Control[] children)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        line.Children.AddRange(children);
        return line;
    }

    public static TextBlock Text(string text)
    {
        return new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    }

    /// <summary>A message with buttons; returns the index of the button chosen, or -1 if the window was closed.</summary>
    public static async Task<int> Message(Window owner, string title, string text, params string[] buttons)
    {
        var dialog = Dialog(title, 520, 220);
        dialog.SizeToContent = SizeToContent.Height;
        var line = Line();
        line.HorizontalAlignment = HorizontalAlignment.Right;
        for (int i = 0; i < buttons.Length; i++)
        {
            int index = i;
            var button = Button(buttons[i], i == 0);
            button.Click += delegate { dialog.Close(index); };
            line.Children.Add(button);
        }
        dialog.Content = Rows(-1, Text(text), new Border { Height = 12 }, line);
        return await dialog.ShowDialog<int?>(owner) ?? -1;
    }

    public static async Task<bool> Ask(Window owner, string title, string text, string yes = "Yes", string no = "No")
    {
        return await Message(owner, title, text, yes, no) == 0;
    }

    public static Task Tell(Window owner, string text)
    {
        return Message(owner, "Rip Sort", text, "OK");
    }

    public static async Task<string> PickFolder(Window owner, string title, string start)
    {
        var options = new Avalonia.Platform.Storage.FolderPickerOpenOptions { Title = title, AllowMultiple = false };
        if (Directory.Exists(start)) options.SuggestedStartLocation = await owner.StorageProvider.TryGetFolderFromPathAsync(new Uri(Path.GetFullPath(start)));
        var picked = await owner.StorageProvider.OpenFolderPickerAsync(options);
        return picked.Count == 0 ? null : Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(picked[0]);
    }
}

/// <summary>One clip as the grid shows it. Edits go straight to the clip; Refresh shows changes made elsewhere.</summary>
internal sealed class Row : INotifyPropertyChanged
{
    public readonly Clip Clip;
    public Action Edited;

    public Row(Clip clip) { Clip = clip; }

    public event PropertyChangedEventHandler PropertyChanged;

    public string Source { get { return Clip.Source; } }
    public TimeSpan Duration { get { return Clip.Duration; } }
    public string Runtime { get { return Clip.Duration > TimeSpan.Zero ? Clip.Duration.ToString(@"hh\:mm\:ss") : "Unknown"; } }
    public double Opacity { get { return Clip.Skipped ? 0.5 : 1; } }

    public string Category
    {
        get { return Clip.Category; }
        set { if (value != null && value != Clip.Category) { Clip.Category = value; Changed(); } }
    }

    public string Name
    {
        get { return Clip.Name; }
        set { if ((value ?? "") != Clip.Name) { Clip.Name = value ?? ""; Changed(); } }
    }

    public bool Skipped
    {
        get { return Clip.Skipped; }
        set { if (value != Clip.Skipped) { Clip.Skipped = value; Changed(); } }
    }

    private void Changed()
    {
        Refresh();
        if (Edited != null) Edited();
    }

    public void Refresh()
    {
        if (PropertyChanged == null) return;
        foreach (string name in new[] { nameof(Category), nameof(Name), nameof(Skipped), nameof(Opacity) })
            PropertyChanged(this, new PropertyChangedEventArgs(name));
    }
}
