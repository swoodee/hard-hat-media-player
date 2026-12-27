using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LibVLCSharp.Shared;
using MediaPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace HardHatMediaPlayer.Services;

/// <summary>
/// Small still frames from a video, for the timeline preview and library posters. Uses its own silent, windowless
/// libVLC player, so what's playing isn't disturbed. All libVLC calls run on one background thread; a newer
/// request replaces one that hasn't started.
/// </summary>
public sealed class FrameGrabber : IDisposable
{
    /// <summary>Frames keep the video's shape inside this box.</summary>
    public int MaxWidth { get; }
    public int MaxHeight { get; }

    private readonly LibVLC _vlc;
    private readonly AutoResetEvent _wake = new(false);
    private readonly ManualResetEventSlim _frame = new(false);
    private readonly object _gate = new();
    private readonly IntPtr _buffer;
    private int _width, _height;

    // Kept in fields: libVLC calls them from its own threads, long after the setup code returned.
    private readonly MediaPlayer.LibVLCVideoFormatCb _format;
    private readonly MediaPlayer.LibVLCVideoLockCb _lock;
    private readonly MediaPlayer.LibVLCVideoDisplayCb _display;

    private Request? _next;
    private Thread? _thread;
    private MediaPlayer? _player;
    private string? _openPath;
    private volatile bool _disposed;

    private sealed record Request(string Path, double Fraction, TaskCompletionSource<BitmapSource?> Result);

    public FrameGrabber(LibVLC vlc, int maxWidth = 240, int maxHeight = 135)
    {
        _vlc = vlc;
        (MaxWidth, MaxHeight) = (_width, _height) = (maxWidth, maxHeight);
        _buffer = Marshal.AllocHGlobal(maxWidth * 4 * maxHeight);
        _format = ChooseFormat;
        _lock = (_, planes) => { Marshal.WriteIntPtr(planes, _buffer); return IntPtr.Zero; };
        _display = (_, _) => _frame.Set();
    }

    /// <summary>The frame at a point of the video (0–1), or null when a newer request replaced this one or it failed.</summary>
    public Task<BitmapSource?> GetAsync(string path, double fraction)
    {
        var request = new Request(path, Math.Clamp(fraction, 0, 0.995), new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously));
        lock (_gate)
        {
            if (_disposed) return Task.FromResult<BitmapSource?>(null);
            _next?.Result.TrySetResult(null);
            _next = request;
            if (_thread is null)
            {
                _thread = new Thread(Run) { IsBackground = true, Name = "Frame grabber", Priority = ThreadPriority.BelowNormal };
                _thread.Start();
            }
        }
        _wake.Set();
        return request.Result.Task;
    }

    private void Run()
    {
        while (true)
        {
            // Close the file after a while without requests, so it isn't kept open (and can be moved or deleted).
            if (!_wake.WaitOne(TimeSpan.FromSeconds(12))) CloseFile();
            Request? request;
            lock (_gate)
            {
                request = _next;
                _next = null;
            }
            if (_disposed)
            {
                request?.Result.TrySetResult(null);
                CloseFile();
                return;
            }
            if (request is null) continue;
            try { request.Result.TrySetResult(Grab(request.Path, request.Fraction)); }
            catch (Exception) { request.Result.TrySetResult(null); }
        }
    }

    private BitmapSource? Grab(string path, double fraction)
    {
        if (_openPath != path || _player is null || _player.State is VLCState.Ended or VLCState.Error or VLCState.Stopped)
        {
            CloseFile();
            _player = new MediaPlayer(_vlc) { EnableHardwareDecoding = false };
            _player.SetVideoFormatCallbacks(_format, null);
            _player.SetVideoCallbacks(_lock, null, _display);
            using var media = new Media(_vlc, path, FromType.FromPath);
            foreach (var option in new[] { ":no-audio", ":no-spu", ":no-sub-autodetect-file", ":input-fast-seek", ":avcodec-skiploopfilter=4" })
                media.AddOption(option);
            _shape = ShapeOf(media);
            _frame.Reset();
            if (!_player.Play(media) || !_frame.Wait(4000)) { CloseFile(); return null; }
            _openPath = path;
            _player.SetPause(true);
            Thread.Sleep(40); // the frame being shown when the pause lands
        }

        _frame.Reset();
        _player.Position = (float)fraction;
        // Paused, libVLC still shows the frame it seeks to.
        if (!_frame.Wait(1500)) return null;
        Thread.Sleep(15);
        var image = BitmapSource.Create(_width, _height, 96, 96, PixelFormats.Bgr32, null, _buffer, _width * 4 * _height, _width * 4);
        image.Freeze();
        return image;
    }

    private double _shape;

    /// <summary>Width over height as shown (pixels aren't always square, phone videos may be turned), or 0.</summary>
    private static double ShapeOf(Media media)
    {
        if (!media.Parse(MediaParseOptions.ParseLocal, 3000).Wait(3500)) return 0;
        var track = media.Tracks.FirstOrDefault(t => t.TrackType == TrackType.Video).Data.Video;
        if (track.Width == 0 || track.Height == 0) return 0;
        var shape = track.Width / (double)track.Height * (track.SarNum > 0 && track.SarDen > 0 ? track.SarNum / (double)track.SarDen : 1);
        return track.Orientation is VideoOrientation.LeftTop or VideoOrientation.LeftBottom or VideoOrientation.RightTop or VideoOrientation.RightBottom ? 1 / shape : shape;
    }

    private uint ChooseFormat(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, ref uint pitches, ref uint lines)
    {
        Marshal.Copy(new[] { (byte)'R', (byte)'V', (byte)'3', (byte)'2' }, 0, chroma, 4);
        // The size given here is the decoder's, padded to whole blocks; the file's own shape is exact.
        var shape = _shape > 0 ? _shape : width / (double)Math.Max(1, height);
        _width = Math.Clamp((int)Math.Round(Math.Min(MaxWidth, MaxHeight * shape) / 2) * 2, 16, MaxWidth);
        _height = Math.Clamp((int)Math.Round(_width / shape), 16, MaxHeight);
        width = (uint)_width;
        height = (uint)_height;
        pitches = (uint)(_width * 4);
        lines = (uint)_height;
        return 1;
    }

    private void CloseFile()
    {
        _openPath = null;
        var player = _player;
        _player = null;
        if (player is null) return;
        // A paused player can hold its last picture; resuming first lets Stop finish.
        player.SetPause(false);
        player.Stop();
        player.Dispose();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        _wake.Set();
        // The buffer stays allocated if libVLC is slow to let go: freeing it under a running decoder would crash.
        if (_thread is null || _thread.Join(2000)) Marshal.FreeHGlobal(_buffer);
    }
}
