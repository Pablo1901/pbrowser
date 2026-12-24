using PBrowser.Core.Services;
using Windows.Media;
using Windows.Media.Playback;

namespace PBrowser;

/// <summary>
/// Sends the playing media to the Windows System Media Transport Controls (the
/// Windows media overlay, the media keys, and the Windows media player area),
/// and forwards the overlay's buttons back to the browser.
/// </summary>
internal sealed class SystemMediaBridge : IDisposable
{
    private readonly MediaPlayer _player;
    private readonly SystemMediaTransportControls _smtc;
    private bool _disposed;

    public event Action<string>? CommandRequested;

    public SystemMediaBridge()
    {
        _player = new MediaPlayer();
        // The command manager owns the overlay buttons by default. Disable it so
        // ButtonPressed reports the overlay and media key presses directly.
        try { _player.CommandManager.IsEnabled = false; } catch { }
        _smtc = _player.SystemMediaTransportControls;
        _smtc.IsEnabled = true;
        _smtc.IsPlayEnabled = true;
        _smtc.IsPauseEnabled = true;
        _smtc.IsNextEnabled = true;
        _smtc.IsPreviousEnabled = true;
        _smtc.ButtonPressed += OnButtonPressed;
    }

    public void Update(MediaSessionInfo info)
    {
        if (_disposed || info is null)
            return;
        try
        {
            _smtc.IsEnabled = true;
            _smtc.PlaybackStatus = info.IsPlaying ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
            _smtc.IsPlayEnabled = !info.IsPlaying;
            _smtc.IsPauseEnabled = info.IsPlaying;
            _smtc.IsNextEnabled = info.CanNext;
            _smtc.IsPreviousEnabled = info.CanPrevious;
            _smtc.IsStopEnabled = true;

            var updater = _smtc.DisplayUpdater;
            updater.Type = MediaPlaybackType.Music;
            var music = updater.MusicProperties;
            music.Title = info.Title;
            music.Artist = info.Artist;
            music.AlbumTitle = info.Album;
            music.AlbumArtist = info.Artist;
            updater.Update();

            var duration = TimeSpan.FromSeconds(Math.Max(0, info.DurationSeconds));
            var position = TimeSpan.FromSeconds(Math.Max(0, info.PositionSeconds));
            _smtc.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
            {
                StartTime = TimeSpan.Zero,
                EndTime = duration,
                MinSeekTime = TimeSpan.Zero,
                MaxSeekTime = duration,
                Position = position
            });
        }
        catch
        {
            // The Windows overlay is optional; keep the toolbar control working.
        }
    }

    /// <summary>Updates only the timeline position, without rebuilding the metadata.</summary>
    public void UpdatePosition(MediaSessionInfo info)
    {
        if (_disposed || info is null || info.DurationSeconds <= 0)
            return;
        try
        {
            var duration = TimeSpan.FromSeconds(Math.Max(0, info.DurationSeconds));
            _smtc.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
            {
                StartTime = TimeSpan.Zero,
                EndTime = duration,
                MinSeekTime = TimeSpan.Zero,
                MaxSeekTime = duration,
                Position = TimeSpan.FromSeconds(Math.Max(0, info.PositionSeconds))
            });
        }
        catch
        {
            // The Windows overlay is optional; keep the toolbar control working.
        }
    }

    public void Clear()
    {
        if (_disposed)
            return;
        try
        {
            _smtc.PlaybackStatus = MediaPlaybackStatus.Stopped;
            _smtc.DisplayUpdater.ClearAll();
            _smtc.IsEnabled = false;
        }
        catch { }
    }

    private void OnButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        string? command = args.Button switch
        {
            SystemMediaTransportControlsButton.Play => "play",
            SystemMediaTransportControlsButton.Pause => "pause",
            SystemMediaTransportControlsButton.Next => "next",
            SystemMediaTransportControlsButton.Previous => "previous",
            SystemMediaTransportControlsButton.Stop => "pause",
            _ => null
        };
        if (command is null)
            return;
        try { CommandRequested?.Invoke(command); } catch { }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try
        {
            _smtc.ButtonPressed -= OnButtonPressed;
            _smtc.DisplayUpdater.ClearAll();
            _smtc.IsEnabled = false;
        }
        catch { }
        try { _player.Dispose(); } catch { }
    }
}
