using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HardHatMediaPlayer.Services;

namespace HardHatMediaPlayer.ViewModels;

/// <summary>Dialogs the view model needs from the window.</summary>
public interface IUiServices
{
    string? PickFolder(string title);
    string[] PickFiles(string filter, bool multiple);
    string? Prompt(string title, string hint, string initial, string okText);
    bool Confirm(string title, string message, string okText);
    void ShowSubtitleSearch(string videoPath);
    void ShowSettings();
    string? PickSaveFile(string filter, string name);
}

public sealed partial class RailItem : ObservableObject
{
    [ObservableProperty] private bool _isSelected;

    public string Key { get; init; } = "";
    public string Label { get; init; } = "";
    public Geometry? Icon { get; init; }
    public Func<PanelPage> Page { get; init; } = () => new PanelPage();
}

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly IUiServices _ui;
    private readonly MetadataService _meta;
    private List<string> _audioFiles = new();
    private bool _scanningMusic;

    public LibraryStore Store { get; }
    public PlayerViewModel Player { get; }
    public PanelViewModel Panel { get; } = new();
    public SubtitleService Subtitles { get; }
    public FrameGrabber Frames { get; }
    public PosterService Posters { get; }
    public Translator Translator { get; } = new();
    public WordList Words { get; } = new();
    public ObservableCollection<RailItem> Rail { get; } = new();

    [ObservableProperty] private bool _isPanelOpen;
    [ObservableProperty] private bool _isPanelWide;
    [ObservableProperty] private bool _isFullscreen;

    /// <summary>A small always-on-top window with just the video and the main controls.</summary>
    [ObservableProperty] private bool _isMini;
    [ObservableProperty] private bool _isQueueOpen;

    public event Action? FullscreenToggled;
    public event Action? MiniToggled;
    public event Action? ShortcutsRequested;

    public MainViewModel(IUiServices ui, Dispatcher dispatcher)
    {
        _ui = ui;
        Store = new LibraryStore();
        Store.Load();
        Player = new PlayerViewModel(Store, dispatcher);
        _meta = new MetadataService(Player.LibVLC, Store, dispatcher);
        Subtitles = new SubtitleService(Store.Data.Subtitles);
        Frames = new FrameGrabber(Player.LibVLC);
        Posters = new PosterService(Player.LibVLC, Store);
        Panel.CardView = Store.Data.CardView;
        Panel.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(PanelViewModel.CardView)) Store.Data.CardView = Panel.CardView; };
        Player.MediaStarted += path => _ = AutoSubtitlesAsync(path);
        _isPanelOpen = Store.Data.PanelOpen;
        _isQueueOpen = Store.Data.QueueOpen;

        Rail.Add(new RailItem { Key = "home", Label = "Home", Icon = Ico("Home"), Page = HomePage });
        Rail.Add(new RailItem { Key = "videos", Label = "Videos", Icon = Ico("Video"), Page = VideosPage });
        Rail.Add(new RailItem { Key = "music", Label = "Music", Icon = Ico("Music"), Page = MusicPage });
        Rail.Add(new RailItem { Key = "network", Label = "Network", Icon = Ico("Network"), Page = NetworkPage });
        Rail.Add(new RailItem { Key = "playlists", Label = "Playlists", Icon = Ico("Playlist"), Page = PlaylistsPage });
        Rail.Add(new RailItem { Key = "words", Label = "Words", Icon = Ico("Words"), Page = WordsPage });
        Rail.Add(new RailItem { Key = "history", Label = "History", Icon = Ico("History"), Page = HistoryPage });

        Panel.RailChanged += key => { foreach (var r in Rail) r.IsSelected = r.Key == key; };
        Player.NowPlayingChanged += () =>
        {
            Panel.CurrentMediaPath = Player.CurrentPath;
            RefreshIf("home", "history", "network");
        };
        Player.ThumbnailUpdated += () => RefreshIf("home", "history");
        // Resume points change when playback pauses or stops; Continue Watching should reflect that.
        Player.PlaybackStopped += () => RefreshIf("home", "history");
        Player.OpenRequested += () => OpenFiles();

        // Tag reading reports in batches; rebuilding the list on every batch makes long lists jump.
        _metaRefresh = new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, (_, _) =>
        {
            _metaRefresh!.Stop();
            RefreshIf("music");
        }, dispatcher);
        _metaRefresh.Stop();
        _meta.Updated += () => { if (!_metaRefresh.IsEnabled) _metaRefresh.Start(); };

        Panel.Navigate(HomePage);
        RescanMusic();
        if (UpdateService.IsNewer(Store.Data.LatestVersion, UpdateService.Current)) UpdateVersion = Store.Data.LatestVersion;
        _ = CheckForUpdatesAsync(force: false);
    }

    private readonly DispatcherTimer _metaRefresh;

    /// <summary>A newer version than this one, or null.</summary>
    [ObservableProperty] private string? _updateVersion;

    /// <summary>Returns the newest version, or null when it wasn't checked or GitHub can't be reached.</summary>
    public async Task<string?> CheckForUpdatesAsync(bool force)
    {
        if (!force)
        {
            if (!Store.Data.CheckForUpdates || DateTime.Now - Store.Data.LastUpdateCheck < TimeSpan.FromHours(20)) return null;
            await Task.Delay(TimeSpan.FromSeconds(6)); // starting up comes first
        }
        var latest = await UpdateService.LatestAsync();
        if (latest is null) return null;
        Store.Data.LastUpdateCheck = DateTime.Now;
        Store.Data.LatestVersion = latest;
        UpdateVersion = UpdateService.IsNewer(latest, UpdateService.Current) ? latest : null;
        return latest;
    }

    [RelayCommand]
    private void OpenUpdate() => Process.Start(new ProcessStartInfo(UpdateService.ReleasesPage) { UseShellExecute = true });

    partial void OnIsPanelOpenChanged(bool value) => Store.Data.PanelOpen = value;
    partial void OnIsQueueOpenChanged(bool value) => Store.Data.QueueOpen = value;

    private void RefreshIf(params string[] railKeys)
    {
        if (railKeys.Contains(Panel.Page.RailKey)) Panel.Refresh();
    }

    // ---- Commands used by the chrome ----

    [RelayCommand]
    private void SelectRail(RailItem item)
    {
        // Clicking the section that's already showing collapses the panel, like an activity bar.
        if (IsPanelOpen && Panel.Page.Id == "root:" + item.Key)
        {
            IsPanelOpen = false;
            return;
        }
        IsPanelOpen = true;
        // Re-selecting the page that's already showing shouldn't add a duplicate history entry.
        if (Panel.Page.Id == "root:" + item.Key) return;
        Panel.Navigate(item.Page);
    }

    [RelayCommand] private void TogglePanel() => IsPanelOpen = !IsPanelOpen;
    [RelayCommand] private void TogglePanelWide() => IsPanelWide = !IsPanelWide;
    [RelayCommand] private void ToggleQueue() => IsQueueOpen = !IsQueueOpen;
    [RelayCommand] private void ToggleFullscreen() => FullscreenToggled?.Invoke();
    [RelayCommand] private void ToggleMini() => MiniToggled?.Invoke();

    [RelayCommand]
    private void OpenSource()
    {
        IsPanelOpen = true;
        Panel.Navigate(Player.SourcePage ?? HomePage);
    }

    [RelayCommand]
    public void OpenFiles()
    {
        var files = _ui.PickFiles(MediaFilter, true);
        if (files.Length > 0) Play(files);
    }

    [RelayCommand]
    public void OpenFolder()
    {
        var dir = _ui.PickFolder("Choose a folder to play");
        if (dir is null) return;
        var files = MediaScanner.Expand(new[] { dir });
        if (files.Count == 0)
        {
            Player.ShowMessage($"No playable media in “{FolderTitle(dir)}”.");
            return;
        }
        Player.PlayList(files, 0, FolderTitle(dir), () => FolderPage(dir));
    }

    [RelayCommand]
    public void OpenNetworkStream()
    {
        var url = _ui.Prompt("Open network stream", "https://, rtsp://, udp://, …", "", "Play")?.Trim();
        if (string.IsNullOrEmpty(url)) return;
        // Accept "example.com/live.m3u8" without a scheme.
        if (!url.Contains("://") && !Path.IsPathRooted(url) && url.Contains('.')) url = "https://" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out _))
        {
            _ui.Confirm("Open network stream", $"“{url}” isn't a valid address.", "OK");
            return;
        }
        Player.PlayList(new[] { url }, 0, "Network", NetworkPage);
    }

    /// <summary>Plays files or folders (from the command line, drag and drop or the open dialog).</summary>
    public void Play(IEnumerable<string> paths)
    {
        var files = MediaScanner.Expand(paths);
        if (files.Count == 0)
        {
            Player.ShowMessage("Nothing playable there.");
            return;
        }
        if (files.Count == 1 && File.Exists(files[0])) PlayInFolder(files[0]);
        else Player.PlayList(files, 0, "Opened files");
    }

    /// <summary>Adds files or folders to the end of the queue (the player shows what was added).</summary>
    public void Enqueue(IEnumerable<string> paths)
    {
        var files = MediaScanner.Expand(paths);
        if (files.Count == 0) Player.ShowMessage("Nothing playable there.");
        else Player.Enqueue(files);
    }

    [RelayCommand]
    private void ClearQueue() => Player.ClearQueue();

    [RelayCommand]
    private void SaveQueueAsPlaylist()
    {
        if (Player.Queue.Count == 0)
        {
            Player.ShowOsd("The queue is empty", "Drag media onto the queue first", "Queue");
            return;
        }
        if (CreatePlaylist(Player.Queue.Select(q => q.Path).ToList()) is { } p)
            Player.ShowOsd($"Saved playlist “{p.Name}”", $"{p.Items.Count} items · find it under Playlists", "Playlist");
    }

    /// <summary>Right-click menu for an item in the queue.</summary>
    public IReadOnlyList<MenuAction> QueueItemMenu(QueueItem item)
    {
        var i = Player.Queue.IndexOf(item);
        var last = Player.Queue.Count - 1;
        var menu = new List<MenuAction>
        {
            new("Play", () => Player.PlayAt(item)),
            new("Play next", () => Player.PlayNext(item)),
            MenuAction.Separator,
        };
        if (i > 0)
        {
            menu.Add(new MenuAction("Move to top", () => Player.MoveInQueue(Player.Queue.IndexOf(item), 0)));
            menu.Add(new MenuAction("Move up", () => Player.MoveInQueue(Player.Queue.IndexOf(item), Player.Queue.IndexOf(item) - 1)));
        }
        if (i < last)
        {
            menu.Add(new MenuAction("Move down", () => Player.MoveInQueue(Player.Queue.IndexOf(item), Player.Queue.IndexOf(item) + 1)));
            menu.Add(new MenuAction("Move to bottom", () => Player.MoveInQueue(Player.Queue.IndexOf(item), Player.Queue.Count - 1)));
        }
        menu.Add(new MenuAction("Remove from queue", () => Player.RemoveFromQueue(item)));
        menu.Add(MenuAction.Separator);
        menu.Add(AddToPlaylistMenu(() => new[] { item.Path }));
        if (item.Kind != MediaKind.Stream) menu.Add(new MenuAction("Show in Explorer", () => ShowInExplorer(item.Path)));
        return menu;
    }

    private string FolderTitle(string dir)
    {
        var name = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return string.IsNullOrEmpty(name) ? dir : Store.Tidy(name);
    }

    public IReadOnlyList<MenuAction> MainMenu() => new List<MenuAction>
    {
        new("Open file…", OpenFiles, Gesture: "Ctrl+O"),
        new("Open folder…", OpenFolder, Gesture: "Ctrl+Shift+O"),
        new("Open network stream…", OpenNetworkStream, Gesture: "Ctrl+N"),
        new("Find subtitles online…", FindSubtitles),
        MenuAction.Separator,
        new("Playback", Children: PlaybackMenu()),
        new("Picture", Children: PictureMenu()),
        MenuAction.Separator,
        new("Show library panel", TogglePanel, IsChecked: IsPanelOpen, Gesture: "Ctrl+B"),
        new("Show queue", ToggleQueue, IsChecked: IsQueueOpen, Gesture: "Q"),
        new("Fullscreen", ToggleFullscreen, Gesture: "F11"),
        new("Mini player", ToggleMini, Gesture: "I"),
        MenuAction.Separator,
        new("Settings…", _ui.ShowSettings, Gesture: "Ctrl+,"),
        new("Keyboard shortcuts", () => ShortcutsRequested?.Invoke(), Gesture: "F1"),
        new("About", ShowAbout),
        new("Exit", () => Application.Current.MainWindow?.Close(), Gesture: "Alt+F4"),
    };

    /// <summary>Aspect ratio, crop and fill window: in the main menu and on right-click over the video.</summary>
    public IReadOnlyList<MenuAction> PictureMenu()
    {
        var aspect = new List<MenuAction> { new("Default", () => Player.AspectRatio = null, IsChecked: Player.AspectRatio is null) };
        aspect.AddRange(PlayerViewModel.AspectRatios.Select(r => new MenuAction(r, () => Player.AspectRatio = r, IsChecked: Player.AspectRatio == r)));
        var crop = new List<MenuAction> { new("None", () => { Player.FillWindow = false; Player.Crop = null; }, IsChecked: Player.Crop is null && !Player.FillWindow) };
        crop.AddRange(PlayerViewModel.Crops.Select(r => new MenuAction(r, () => Player.Crop = r, IsChecked: Player.Crop == r)));
        return new List<MenuAction>
        {
            new("Aspect ratio", Children: aspect, Gesture: "Shift+A"),
            new("Crop", Children: crop, Gesture: "Shift+C"),
            new("Fill window (no black bars)", () => Player.FillWindow = !Player.FillWindow, IsChecked: Player.FillWindow),
        };
    }

    public IReadOnlyList<MenuAction> PlaybackMenu()
    {
        var speeds = new[] { 0.5f, 0.75f, 1f, 1.25f, 1.5f, 1.75f, 2f };
        return new List<MenuAction>
        {
            new(Player.IsPlaying ? "Pause" : "Play", Player.TogglePlay, Gesture: "Space"),
            new("Stop", Player.Stop, Gesture: "S"),
            new("Previous", Player.Previous, Gesture: "P"),
            new("Next", Player.Next, Gesture: "N"),
            MenuAction.Separator,
            new("Speed", Children: speeds.Select(s => new MenuAction(s == 1f ? "Normal" : $"{s:0.##}×", () => Player.Rate = s, IsChecked: Math.Abs(Player.Rate - s) < 0.01)).ToList()),
            new("Shuffle", () => Player.Shuffle = !Player.Shuffle, IsChecked: Player.Shuffle),
            new("Repeat", Children: new[]
            {
                new MenuAction("Off", () => Player.Repeat = RepeatMode.Off, IsChecked: Player.Repeat == RepeatMode.Off),
                new MenuAction("Repeat all", () => Player.Repeat = RepeatMode.All, IsChecked: Player.Repeat == RepeatMode.All),
                new MenuAction("Repeat one", () => Player.Repeat = RepeatMode.One, IsChecked: Player.Repeat == RepeatMode.One),
            }),
        };
    }

    /// <summary>The subtitles button: tracks, adding and finding subtitles. The window adds the delay slider below.</summary>
    public IReadOnlyList<MenuAction> SubtitlesMenu()
    {
        var items = new List<MenuAction>();
        if (Player.HasMedia)
        {
            var tracks = Player.SubtitleTracks;
            if (tracks.Count == 0) items.Add(new MenuAction("No subtitle tracks"));
            items.AddRange(tracks.Select(t => new MenuAction(t.Id == -1 ? "Off" : t.Name, () => Player.SetSubtitleTrack(t.Id), IsChecked: t.Id == Player.SubtitleTrack)));
            items.Add(MenuAction.Separator);
            items.Add(new MenuAction("Add subtitle file…", () =>
            {
                var f = _ui.PickFiles("Subtitles|*.srt;*.ass;*.ssa;*.sub;*.vtt;*.idx|All files|*.*", false);
                if (f.Length > 0) Player.AddSubtitleFile(f[0]);
            }));
            if (Player.Kind == MediaKind.Video && File.Exists(Player.CurrentPath))
                items.Add(new MenuAction("Find subtitles online…", () => _ui.ShowSubtitleSearch(Player.CurrentPath!)));
            items.Add(MenuAction.Separator);
            items.Add(new MenuAction("Second subtitle (translation)", Children: SecondSubtitleMenu(), Gesture: "Shift+V"));
            items.Add(new MenuAction("Blur the translation", () => Player.BlurTranslation = !Player.BlurTranslation,
                IsChecked: Player.BlurTranslation, Gesture: "C"));
            items.Add(new MenuAction("Click words to translate", () => Player.ClickableSubtitles = !Player.ClickableSubtitles,
                IsChecked: Player.ClickableSubtitles, Gesture: "W"));
            items.Add(new MenuAction("Line by line", Children: new[]
            {
                new MenuAction("Replay the line", Player.ReplayLine, Gesture: "R"),
                new MenuAction("Previous line", Player.PreviousLine, Gesture: "A"),
                new MenuAction("Next line", Player.NextLine, Gesture: "D"),
                MenuAction.Separator,
                new MenuAction("Pause after each line", () => Player.AutoPause = !Player.AutoPause, IsChecked: Player.AutoPause, Gesture: "E"),
            }));
            items.Add(MenuAction.Separator);
        }
        items.Add(new MenuAction("Default languages…", () => EditLanguages(subtitles: true), Gesture: LanguagesLabel(Store.Data.SubtitleLanguages)));
        AddPresetItem(items);
        return items;
    }

    /// <summary>Off, the subtitle files found for the video, and any other file.</summary>
    private List<MenuAction> SecondSubtitleMenu()
    {
        var current = Player.SecondSubtitleFile;
        var items = new List<MenuAction> { new("Off", () => Player.SetSecondSubtitle(null), IsChecked: current is null) };
        items.AddRange(Player.SecondSubtitleCandidates.Select(f => new MenuAction(SubtitleFile.Label(f), () => Player.SetSecondSubtitle(f),
            IsChecked: string.Equals(f, current, StringComparison.OrdinalIgnoreCase))));
        if (current != null && !Player.SecondSubtitleCandidates.Contains(current, StringComparer.OrdinalIgnoreCase))
            items.Add(new MenuAction(SubtitleFile.Label(current), IsChecked: true));
        items.Add(MenuAction.Separator);
        items.Add(new MenuAction("Choose file…", () =>
        {
            var f = _ui.PickFiles("Subtitles|*.srt;*.vtt;*.ass;*.ssa|All files|*.*", false);
            if (f.Length > 0) Player.SetSecondSubtitle(f[0]);
        }));
        return items;
    }

    /// <summary>The audio button: tracks and output device. The window adds the delay slider below.</summary>
    public IReadOnlyList<MenuAction> AudioMenu()
    {
        var items = new List<MenuAction>();
        if (Player.HasMedia)
        {
            var tracks = Player.AudioTracks;
            if (tracks.Count == 0) items.Add(new MenuAction("No audio tracks"));
            items.AddRange(tracks.Select(t => new MenuAction(t.Id == -1 ? "Disable" : t.Name, () => Player.SetAudioTrack(t.Id), IsChecked: t.Id == Player.AudioTrack)));
            items.Add(MenuAction.Separator);
        }
        var devices = Player.AudioDevices;
        if (devices.Count > 0)
        {
            var current = Player.AudioDevice ?? "";
            items.Add(new MenuAction("Output device", Children: devices
                .Select(d => new MenuAction(d.Id.Length == 0 ? "System default" : d.Name, () => Player.SetAudioDevice(d.Id, d.Name), IsChecked: d.Id == current))
                .ToList()));
        }
        items.Add(new MenuAction("Default languages…", () => EditLanguages(subtitles: false), Gesture: LanguagesLabel(Store.Data.AudioLanguages)));
        AddPresetItem(items);
        return items;
    }

    private void AddPresetItem(List<MenuAction> items)
    {
        if (Player.CurrentPreset != null)
            items.Add(new MenuAction("Forget this folder's choices", Player.ForgetPreset));
    }

    private static string LanguagesLabel(string list) => string.IsNullOrWhiteSpace(list) ? "Automatic" : string.Join(", ", Languages.ParseList(list));

    private void EditLanguages(bool subtitles)
    {
        var current = subtitles ? Store.Data.SubtitleLanguages : Store.Data.AudioLanguages;
        var value = _ui.Prompt(subtitles ? "Default subtitle languages" : "Default audio languages",
            "In order of preference, e.g. “ro, en”. Used in folders where you haven't picked a track yet; leave empty to let the file decide.",
            current, "Save");
        if (value is null) return;
        var list = string.Join(", ", Languages.ParseList(value));
        if (subtitles) Store.Data.SubtitleLanguages = list;
        else Store.Data.AudioLanguages = list;
        Store.Save();
        Player.ShowOsd(list.Length == 0 ? "Default languages cleared" : $"Default {(subtitles ? "subtitle" : "audio")} languages: {list}", null, subtitles ? "Subtitles" : "Audio");
    }

    private void ShowAbout() => _ui.Confirm("About Hard Hat Media Player",
        $"Hard Hat Media Player {typeof(MainViewModel).Assembly.GetName().Version?.ToString(3)}\n" +
        "A free, open-source media player for Windows.\n" +
        "hardhatmediaplayer.com\n\n" +
        "Licensed under the GNU GPL v3 or later.\n" +
        "Playback: libVLC and LibVLCSharp by VideoLAN (LGPL 2.1+).\n" +
        "Interface based on “VLC Redesign” by Juxtopposed (Figma Community, CC BY 4.0).\n" +
        "Posters (optional): this product uses the TMDB API but is not endorsed or certified by TMDB.\n" +
        "Icon: “Hard Hat” by sentya irma from Noun Project (CC BY 3.0).\n\n" +
        $"Library data: {LibraryStore.AppDir}", "OK");

    private const string MediaFilter =
        "Media files|*.mp4;*.mkv;*.avi;*.mov;*.wmv;*.flv;*.webm;*.m4v;*.mpg;*.mpeg;*.ts;*.m2ts;*.3gp;*.ogv;*.vob;" +
        "*.mp3;*.flac;*.wav;*.aac;*.m4a;*.ogg;*.opus;*.wma;*.aiff;*.ape;*.mka|All files|*.*";

    // ---- Library maintenance ----

    private void AddVideoFolder() => AddFolder(Store.Data.VideoFolders, "Add a video folder");

    private void AddMusicFolder()
    {
        if (AddFolder(Store.Data.MusicFolders, "Add a music folder")) RescanMusic();
    }

    private bool AddFolder(List<string> roots, string title)
    {
        var dir = _ui.PickFolder(title);
        if (dir is null || roots.Contains(dir, StringComparer.OrdinalIgnoreCase)) return false;
        roots.Add(dir);
        Store.Save();
        Panel.Refresh();
        return true;
    }

    private void RemoveRoot(List<string> roots, string dir)
    {
        roots.RemoveAll(r => string.Equals(r, dir, StringComparison.OrdinalIgnoreCase));
        Store.Save();
        if (roots == Store.Data.MusicFolders) RescanMusic();
        Panel.Refresh();
    }

    private void RescanMusic()
    {
        _scanningMusic = true;
        var roots = Store.Data.MusicFolders.ToList();
        Task.Run(() => MediaScanner.AudioFilesDeep(roots)).ContinueWith(t =>
        {
            _scanningMusic = false;
            _audioFiles = t.Result;
            _meta.Scan(_audioFiles);
            RefreshIf("music");
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void PlayInFolder(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (dir is null || !File.Exists(path))
        {
            Player.PlayList(new[] { path }, 0, MediaScanner.IsStream(path) ? "Network" : null, MediaScanner.IsStream(path) ? NetworkPage : null);
            return;
        }
        var files = MediaScanner.MediaFiles(dir);
        var index = files.FindIndex(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            files.Insert(0, path);
            index = 0;
        }
        Player.PlayList(files, index, FolderTitle(dir), () => FolderPage(dir));
    }

    private void ShowInExplorer(string path)
    {
        try
        {
            if (Directory.Exists(path)) Process.Start("explorer.exe", $"\"{path}\"");
            else if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
        }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private void FindSubtitles()
    {
        if (Player.Kind == MediaKind.Video && Player.CurrentPath is { } path && File.Exists(path)) _ui.ShowSubtitleSearch(path);
        else Player.ShowMessage("Play a video file first, then search for its subtitles.");
    }

    /// <summary>VLsub-style automatic subtitles: only for local videos that start without any subtitle track.</summary>
    private async Task AutoSubtitlesAsync(string path)
    {
        if (Player.Kind != MediaKind.Video || !File.Exists(path) || !Subtitles.Settings.AutoDownload || !Subtitles.IsConfigured) return;
        await Task.Delay(1500); // tracks (embedded or "video.lang.srt" next to it) are known shortly after start
        if (!string.Equals(Player.CurrentPath, path, StringComparison.OrdinalIgnoreCase)) return;
        if (Player.SubtitleTracks.Any(t => t.Id != -1)) return;

        try
        {
            var found = await Subtitles.AutoDownloadAsync(path);
            if (found is not { } f || !string.Equals(Player.CurrentPath, path, StringComparison.OrdinalIgnoreCase)) return;
            Player.AddSubtitleFile(f.Path);
            Player.ShowMessage($"Subtitles added automatically ({f.Result.Language}). Change them from the subtitles button.");
        }
        catch (OpenSubtitlesException e)
        {
            Player.ShowMessage("Automatic subtitles: " + e.Message);
        }
    }

    public void Dispose()
    {
        Frames.Dispose(); // before the player, which owns libVLC
        Posters.Dispose();
        Player.Dispose();
        Subtitles.Dispose();
    }

    private static Geometry Ico(string key) => (Geometry)Application.Current.Resources["I." + key];
}
