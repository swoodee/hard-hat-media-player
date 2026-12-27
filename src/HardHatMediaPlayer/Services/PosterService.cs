using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LibVLCSharp.Shared;

namespace HardHatMediaPlayer.Services;

/// <summary>A picture for a library card, and what is known about the title.</summary>
public sealed record Poster(BitmapSource Image, string? About)
{
    public bool IsPortrait => Image.PixelHeight > Image.PixelWidth;

    /// <summary>A few pixels of a tall poster: stretched behind it, they look like a soft blur.</summary>
    public ImageSource? Backdrop { get; } = Image.PixelHeight > Image.PixelWidth ? Shrink(Image) : null;

    private static BitmapSource Shrink(BitmapSource image)
    {
        var scale = 12.0 / image.PixelWidth;
        var small = new TransformedBitmap(image, new ScaleTransform(scale, scale));
        small.Freeze();
        return small;
    }
}

/// <summary>
/// Pictures for videos and folders: an image file next to the video, else TMDB (only with the user's key), else a
/// frame of the video. Results are kept on disk and, for the pages in use, in memory.
/// </summary>
public sealed class PosterService : IDisposable
{
    private static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png", ".webp" };
    private static readonly string[] FolderArt = { "poster", "folder", "cover", "movie" };
    public static readonly string Dir = Path.Combine(LibraryStore.AppDir, "posters");
    private const int MemoryLimit = 400;

    private readonly LibraryStore _store;
    private readonly FrameGrabber _frames;
    private readonly TmdbClient _tmdb = new();
    private readonly SemaphoreSlim _oneFrame = new(1), _twoLookups = new(2);
    private readonly Dictionary<string, Poster?> _memory = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _tmdbPause;
    private volatile bool _disposed;

    public PosterService(LibVLC vlc, LibraryStore store)
    {
        _store = store;
        _frames = new FrameGrabber(vlc, 480, 270);
    }

    /// <summary>Already loaded (possibly "there is none"); lets a rebuilt page show its pictures without flicker.</summary>
    public bool TryGet(string path, out Poster? poster) => _memory.TryGetValue(path, out poster);

    /// <summary>After the TMDB key changed.</summary>
    public void Forget()
    {
        _memory.Clear();
        _tmdbPause = default;
    }

    /// <summary>Call on the UI thread; the work happens elsewhere.</summary>
    public async Task<Poster?> GetAsync(string path, bool isFolder)
    {
        if (_memory.TryGetValue(path, out var known)) return known;
        var key = _store.Data.TmdbKey.Trim();
        var poster = await Task.Run(() => FindAsync(path, isFolder, key));
        if (_memory.Count > MemoryLimit) _memory.Clear();
        return _memory[path] = poster;
    }

    private async Task<Poster?> FindAsync(string path, bool isFolder, string key)
    {
        try
        {
            var video = isFolder ? FirstVideo(path) : path;
            if (video is null) return null;
            if (LocalArt(path, isFolder, video) is { } art && Read(art) is { } local) return new Poster(local, null);

            var parsed = TitleParser.Parse(Path.GetFileNameWithoutExtension(video));
            // Episodes are told apart by their own frames; the show's poster goes on its folder.
            if (key.Length > 0 && (parsed.IsEpisode ? isFolder : parsed.Year != null)
                && await OnlineAsync(key, parsed).ConfigureAwait(false) is { } online) return online;

            return await FrameAsync(video).ConfigureAwait(false) is { } frame ? new Poster(frame, null) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static string? FirstVideo(string dir)
    {
        static string? In(string d) => MediaScanner.MediaFiles(d).FirstOrDefault(f => MediaScanner.KindOf(f) == MediaKind.Video);
        return In(dir) ?? MediaScanner.SubFolders(dir).Take(12).Select(In).FirstOrDefault(f => f != null);
    }

    /// <summary>"Rango.jpg" or "Rango-poster.jpg" beside Rango.mkv; poster/folder/cover in a folder or a one-film folder.</summary>
    public static string? LocalArt(string path, bool isFolder, string video)
    {
        var dir = isFolder ? path : Path.GetDirectoryName(path);
        if (dir is null) return null;
        var images = Directory.EnumerateFiles(dir).Where(f => ImageExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)).ToList();
        if (images.Count == 0) return null;
        string? Named(string name) => images.FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), name, StringComparison.OrdinalIgnoreCase));
        if (!isFolder)
        {
            var name = Path.GetFileNameWithoutExtension(video);
            if ((Named(name + "-poster") ?? Named(name)) is { } own) return own;
            if (MediaScanner.MediaFiles(dir).Count(f => MediaScanner.KindOf(f) == MediaKind.Video) > 1) return null;
        }
        return FolderArt.Select(Named).FirstOrDefault(f => f != null);
    }

    // ---- TMDB ----

    private sealed record Saved(string? Poster, string About, DateTime When);

    private async Task<Poster?> OnlineAsync(string key, ParsedTitle parsed)
    {
        var id = Hash($"{(parsed.IsEpisode ? "tv" : "movie")}|{parsed.Title.ToLowerInvariant()}|{parsed.Year}");
        var info = Path.Combine(Dir, id + ".json");
        var picture = Path.Combine(Dir, id + ".jpg");
        await _twoLookups.WaitAsync().ConfigureAwait(false);
        try
        {
            var saved = File.Exists(info) ? JsonSerializer.Deserialize<Saved>(File.ReadAllText(info)) : null;
            // Titles TMDB didn't know are asked for again after a month.
            if (saved is null || saved.Poster is null && DateTime.Now - saved.When > TimeSpan.FromDays(30))
            {
                if (_disposed || DateTime.Now < _tmdbPause) return null;
                var found = await _tmdb.FindAsync(key, parsed.Title, parsed.Year, parsed.IsEpisode).ConfigureAwait(false);
                saved = new Saved(found?.PosterPath, About(found, parsed), DateTime.Now);
                Directory.CreateDirectory(Dir);
                if (found?.PosterPath is { } p) await File.WriteAllBytesAsync(picture, await _tmdb.PosterAsync(p).ConfigureAwait(false)).ConfigureAwait(false);
                File.WriteAllText(info, JsonSerializer.Serialize(saved));
            }
            return saved.Poster != null && Read(picture) is { } image ? new Poster(image, saved.About.Length > 0 ? saved.About : null) : null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
        {
            _tmdbPause = DateTime.Now.AddMinutes(2); // offline or a wrong key: don't try again for every card
            return null;
        }
        finally { _twoLookups.Release(); }
    }

    private static string About(TmdbTitle? t, ParsedTitle parsed) => t is null ? ""
        : $"{t.Title}{(parsed.Year is { } y ? $" ({y})" : "")}{(t.Rating > 0 ? $"  ·  {t.Rating:0.0}/10" : "")}\n{t.Overview}".Trim();

    // ---- Frames ----

    private async Task<BitmapSource?> FrameAsync(string video)
    {
        var file = Path.Combine(Dir, Hash($"{video.ToLowerInvariant()}|{File.GetLastWriteTimeUtc(video).Ticks}") + ".jpg");
        if (File.Exists(file)) return Read(file);
        await _oneFrame.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return null;
            var frame = await _frames.GetAsync(video, 0.25).ConfigureAwait(false);
            if (frame != null && IsDark(frame)) frame = await _frames.GetAsync(video, 0.45).ConfigureAwait(false) ?? frame;
            if (frame is null) return null;
            Directory.CreateDirectory(Dir);
            var encoder = new JpegBitmapEncoder { QualityLevel = 85, Frames = { BitmapFrame.Create(frame) } };
            using (var stream = File.Create(file)) encoder.Save(stream);
            return frame;
        }
        finally { _oneFrame.Release(); }
    }

    /// <summary>A fade or a night scene makes a useless picture.</summary>
    public static bool IsDark(BitmapSource image)
    {
        var small = new FormatConvertedBitmap(image, PixelFormats.Gray8, null, 0);
        var pixels = new byte[small.PixelWidth * small.PixelHeight];
        small.CopyPixels(pixels, small.PixelWidth, 0);
        return pixels.Average(p => p) < 22;
    }

    private static BitmapSource? Read(string file)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad; // don't keep the file open
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = 480;
            image.UriSource = new Uri(file);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception) { return null; } // a damaged image is the same as none
    }

    private static string Hash(string text) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(text)));

    public void Dispose()
    {
        _disposed = true;
        _frames.Dispose();
    }
}
