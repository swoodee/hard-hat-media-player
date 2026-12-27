using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HardHatMediaPlayer.Controls;
using HardHatMediaPlayer.Services;
using HardHatMediaPlayer.ViewModels;

namespace HardHatMediaPlayer.Views;

/// <summary>All settings in one place. Every change applies at once; there is nothing to save or cancel.</summary>
public partial class SettingsWindow : Window
{
    private readonly MainViewModel _vm;
    private StackPanel _section = new();

    public SettingsWindow(Window owner, MainViewModel vm)
    {
        InitializeComponent();
        Loaded += (_, _) => Controls.Motion.Enter((FrameworkElement)Content, fromY: 10);
        Owner = owner;
        _vm = vm;
        Build();
        Closed += (_, _) => _vm.Store.Save();
    }

    private void Build()
    {
        var data = _vm.Store.Data;
        var player = _vm.Player;

        Section("Playback");
        Toggle("Continue where I left off", "Unfinished videos start at the point where you stopped.", data.ResumePlayback, v => data.ResumePlayback = v);
        Toggle("Preview on the timeline", "Shows a frame of the video while you point at the timeline.", data.SeekPreviews, v => data.SeekPreviews = v);
        Choice("Audio output", "Where the sound plays.", () => player.AudioDevices.FirstOrDefault(d => d.Id == (data.AudioDevice ?? "")).Name is { Length: > 0 } n ? n : "System default",
            () => player.AudioDevices.Select(d => new MenuAction(d.Id.Length == 0 ? "System default" : d.Name, () => player.SetAudioDevice(d.Id, d.Name), IsChecked: d.Id == (data.AudioDevice ?? ""))));

        Section("Library");
        Toggle("Tidy up video names", "“Rango (2011)” instead of “Rango.2011.2160p.BluRay.x265”. Files aren't renamed.", data.CleanTitles, v => { data.CleanTitles = v; _vm.Panel.Refresh(); });

        Toggle("Show pictures", "Videos and folders as picture cards. Also on the button above each page.", data.CardView, v => _vm.Panel.CardView = v);
        Text("Posters from TMDB", "Optional: paste your own free key (themoviedb.org → Settings → API) for real posters and descriptions. Only titles are sent. Without a key, pictures come from the videos themselves.",
            "API key", data.TmdbKey, v => { if (v == data.TmdbKey) return; data.TmdbKey = v; _vm.Posters.Forget(); _vm.Panel.Refresh(); });

        Section("Subtitles and audio tracks");
        Text("Subtitle languages", "Picked automatically, in this order. Empty: the file decides.", "ro, en", data.SubtitleLanguages, v => data.SubtitleLanguages = string.Join(", ", Languages.ParseList(v)));
        Text("Audio languages", "Same for audio tracks.", "en, ro", data.AudioLanguages, v => data.AudioLanguages = string.Join(", ", Languages.ParseList(v)));
        Toggle("Download subtitles automatically", "From OpenSubtitles.com, only exact matches, when a video has none. Needs your free API key (Find subtitles online → Account).",
            data.Subtitles.AutoDownload, v => data.Subtitles.AutoDownload = v);

        Section("Learning a language");
        Toggle("Blur the translation", "The second subtitle stays blurred until you point at it.", data.BlurTranslation, v => player.BlurTranslation = v);

        Toggle("Click words to translate", "Click any word of a subtitle file to translate and save it (W).", data.ClickableSubtitles, v => player.ClickableSubtitles = v);
        Text("Translate into", "A language code. Empty: your second subtitle's language, or Windows'. Clicked words and their line are sent to the free MyMemory service.",
            "ro", data.TranslateTo, v => data.TranslateTo = v.Length == 0 ? "" : Languages.Normalize(v) ?? data.TranslateTo);

        Section("Hard Hat Media Player");
        Toggle("Tell me about new versions", "Asks GitHub once a day. Nothing is installed by itself.", data.CheckForUpdates, v => data.CheckForUpdates = v);
        Action("Version", $"You have {UpdateService.Current.ToString(3)}.", "Check now", async (button, note) =>
        {
            button.IsEnabled = false;
            note.Text = "Checking…";
            var latest = await _vm.CheckForUpdatesAsync(force: true);
            button.IsEnabled = true;
            note.Text = latest is null ? "Couldn't reach GitHub. Try again later."
                : _vm.UpdateVersion is null ? $"{UpdateService.Current.ToString(3)} is the newest version."
                : $"Version {latest} is available: use the orange button in the title bar.";
        });
        Action("Library data", LibraryStore.AppDir, "Open folder", (_, _) =>
        {
            System.IO.Directory.CreateDirectory(LibraryStore.AppDir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{LibraryStore.AppDir}\""));
        });
    }

    // ---- Row builders ----

    private void Section(string title)
    {
        Body.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Foreground = Brush("AccentBrush"), Margin = new Thickness(0, Body.Children.Count == 0 ? 4 : 22, 0, 8) });
        _section = new StackPanel();
        Body.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(0x1B, 0x1B, 0x1B)), CornerRadius = new CornerRadius(10), Child = _section });
    }

    private TextBlock Row(string title, string note, FrameworkElement control)
    {
        AutomationProperties.SetName(control, title);
        if (_section.Children.Count > 0) _section.Children.Add(new Border { Height = 1, Background = Brush("DividerBrush"), Margin = new Thickness(16, 0, 16, 0) });
        var noteText = new TextBlock { Text = note, FontSize = 12, Foreground = Brush("MutedBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = title }, noteText } };
        control.VerticalAlignment = VerticalAlignment.Center;
        control.Margin = new Thickness(20, 0, 0, 0);
        Grid.SetColumn(control, 1);
        _section.Children.Add(new Grid
        {
            Margin = new Thickness(16, 12, 16, 12),
            ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } },
            Children = { texts, control },
        });
        return noteText;
    }

    private void Toggle(string title, string note, bool value, Action<bool> set)
    {
        var box = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = value };
        box.Checked += (_, _) => set(true);
        box.Unchecked += (_, _) => set(false);
        Row(title, note, box);
    }

    private void Text(string title, string note, string hint, string value, Action<string> set)
    {
        var box = new TextBox { Style = (Style)FindResource("FieldBox"), Width = 150, Tag = hint, Text = value };
        box.LostKeyboardFocus += (_, _) => set(box.Text.Trim());
        Closing += (_, _) => set(box.Text.Trim());
        Row(title, note, box);
    }

    private void Choice(string title, string note, Func<string> current, Func<System.Collections.Generic.IEnumerable<MenuAction>> options)
    {
        var label = new TextBlock { Text = current(), MaxWidth = 190, TextTrimming = TextTrimming.CharacterEllipsis };
        var button = new Button { Style = (Style)FindResource("DialogButton"), Content = label };
        button.Click += (_, _) => MenuBuilder.Show(options().Select(o => o with { Run = () => { o.Run?.Invoke(); label.Text = current(); } }), button);
        Row(title, note, button);
    }

    private void Action(string title, string note, string label, Action<Button, TextBlock> run)
    {
        var button = new Button { Style = (Style)FindResource("DialogButton"), Content = label };
        var noteText = Row(title, note, button);
        AutomationProperties.SetName(button, label);
        button.Click += (_, _) => run(button, noteText);
    }

    private Brush Brush(string key) => (Brush)FindResource(key);

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
    }
}
