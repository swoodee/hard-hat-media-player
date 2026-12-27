using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Threading;
using HardHatMediaPlayer.ViewModels;
using Windows.Media;
using Windows.Storage;
using Windows.Storage.Streams;

namespace HardHatMediaPlayer.Services;

/// <summary>
/// Windows' media controls: the media keys on keyboards and headsets (also when the player is in the
/// background), and the title, artwork and position in the volume flyout and on the lock screen.
/// </summary>
public sealed class MediaControls
{
    private readonly PlayerViewModel _player;
    private readonly Dispatcher _ui;
    private readonly SystemMediaTransportControls _controls;
    private DateTime _lastTimeline;
    private int _updates;

    private MediaControls(PlayerViewModel player, Dispatcher ui, SystemMediaTransportControls controls)
    {
        _player = player;
        _ui = ui;
        _controls = controls;
        controls.IsPlayEnabled = controls.IsPauseEnabled = controls.IsStopEnabled = true;
        controls.IsNextEnabled = controls.IsPreviousEnabled = true;
        controls.ButtonPressed += (_, e) => { var button = e.Button; _ui.BeginInvoke(() => OnButton(button)); };
        controls.PlaybackPositionChangeRequested += (_, e) => { var at = e.RequestedPlaybackPosition; _ui.BeginInvoke(() => SeekTo(at)); };

        player.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(PlayerViewModel.IsPlaying):
                case nameof(PlayerViewModel.HasMedia):
                case nameof(PlayerViewModel.IsEnded):
                    UpdateState();
                    break;
                case nameof(PlayerViewModel.Title):
                case nameof(PlayerViewModel.Subtitle):
                case nameof(PlayerViewModel.Artwork):
                    _ = UpdateDisplayAsync();
                    break;
                case nameof(PlayerViewModel.Position):
                    UpdateTimeline();
                    break;
            }
        };
        UpdateState();
    }

    /// <summary>Null when Windows doesn't offer the controls (N editions without the media pack).</summary>
    public static MediaControls? Attach(IntPtr window, PlayerViewModel player, Dispatcher ui)
    {
        try { return new MediaControls(player, ui, SystemMediaTransportControlsInterop.GetForWindow(window)); }
        catch (Exception) { return null; }
    }

    private void OnButton(SystemMediaTransportControlsButton button)
    {
        switch (button)
        {
            case SystemMediaTransportControlsButton.Play when !_player.IsPlaying:
            case SystemMediaTransportControlsButton.Pause when _player.IsPlaying:
                _player.TogglePlay();
                break;
            case SystemMediaTransportControlsButton.Next: _player.Next(); break;
            case SystemMediaTransportControlsButton.Previous: _player.Previous(); break;
            case SystemMediaTransportControlsButton.Stop: _player.Stop(); break;
        }
    }

    private void SeekTo(TimeSpan at)
    {
        var length = _player.Player.Length;
        if (length > 0) _player.Seek(at.TotalMilliseconds / length);
    }

    private void UpdateState()
    {
        _controls.IsEnabled = _player.HasMedia;
        _controls.PlaybackStatus = !_player.HasMedia ? MediaPlaybackStatus.Closed
            : _player.IsPlaying ? MediaPlaybackStatus.Playing
            : _player.IsEnded ? MediaPlaybackStatus.Stopped : MediaPlaybackStatus.Paused;
        _lastTimeline = default;
        UpdateTimeline();
    }

    /// <summary>Windows moves the position by itself while playing; a correction every few seconds is enough.</summary>
    private void UpdateTimeline()
    {
        var length = _player.Player.Length;
        if (!_player.HasMedia || length <= 0 || (DateTime.Now - _lastTimeline).TotalSeconds < 4) return;
        _lastTimeline = DateTime.Now;
        _controls.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
        {
            StartTime = TimeSpan.Zero,
            MinSeekTime = TimeSpan.Zero,
            EndTime = TimeSpan.FromMilliseconds(length),
            MaxSeekTime = TimeSpan.FromMilliseconds(length),
            Position = TimeSpan.FromMilliseconds(length * Math.Clamp(_player.Position, 0, 1)),
        });
    }

    private async Task UpdateDisplayAsync()
    {
        var update = ++_updates;
        var display = _controls.DisplayUpdater;
        display.ClearAll();
        if (!_player.HasMedia || _player.Title.Length == 0) { display.Update(); return; }

        if (_player.Kind == MediaKind.Video)
        {
            display.Type = MediaPlaybackType.Video;
            display.VideoProperties.Title = _player.Title;
            display.VideoProperties.Subtitle = _player.Subtitle;
        }
        else
        {
            display.Type = MediaPlaybackType.Music;
            display.MusicProperties.Title = _player.Title;
            display.MusicProperties.Artist = _player.Subtitle;
        }
        display.Update();

        try
        {
            var art = _player.Artwork;
            if (art is null) return;
            var path = Uri.TryCreate(art, UriKind.Absolute, out var uri) && uri.IsFile ? uri.LocalPath : art;
            if (!File.Exists(path)) return;
            var file = await StorageFile.GetFileFromPathAsync(path);
            if (update != _updates) return; // another title arrived meanwhile
            display.Thumbnail = RandomAccessStreamReference.CreateFromFile(file);
            display.Update();
        }
        catch (Exception) { } // artwork is optional
    }
}
