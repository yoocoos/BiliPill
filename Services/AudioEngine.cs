using BiliPill.Models;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace BiliPill.Services;

public class AudioEngine : IDisposable
{
    private readonly MediaPlayer _player;
    private readonly SystemMediaTransportControls _smtc;
    private MediaSource? _currentSource;

    public event Action<bool>? PlaybackStateChanged;
    public event Action? TrackEnded;
    public event Action<string>? PlaybackFailed;
    public event Action? NextRequested;
    public event Action? PreviousRequested;
    public event Action? TogglePlayPauseRequested;

    public bool IsPlaying => _player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
    public bool IsPaused => _player.PlaybackSession.PlaybackState == MediaPlaybackState.Paused;
    public bool HasMedia => _currentSource != null;

    public double Volume
    {
        get => _player.Volume;
        set => _player.Volume = Math.Clamp(value, 0.0, 1.0);
    }

    public double Progress
    {
        get
        {
            var dur = _player.PlaybackSession.NaturalDuration.TotalSeconds;
            if (dur <= 0) return 0;
            return Math.Clamp(_player.PlaybackSession.Position.TotalSeconds / dur, 0, 1);
        }
    }

    public AudioEngine()
    {
        _player = new MediaPlayer
        {
            AutoPlay = true,
            AudioCategory = MediaPlayerAudioCategory.Media
        };

        // Configure Windows System Media Transport Controls (hardware media keys + taskbar overlay)
        _player.CommandManager.IsEnabled = false;
        _smtc = _player.SystemMediaTransportControls;
        _smtc.IsEnabled = true;
        _smtc.IsPlayEnabled = true;
        _smtc.IsPauseEnabled = true;
        _smtc.IsNextEnabled = true;
        _smtc.IsPreviousEnabled = true;
        _smtc.ButtonPressed += OnSmtcButtonPressed;

        _player.MediaEnded += (_, _) => TrackEnded?.Invoke();
        _player.MediaFailed += (_, args) => PlaybackFailed?.Invoke(args.ErrorMessage ?? args.Error.ToString());
        _player.PlaybackSession.PlaybackStateChanged += (sender, _) =>
        {
            var playing = sender.PlaybackState == MediaPlaybackState.Playing;
            _smtc.PlaybackStatus = sender.PlaybackState switch
            {
                MediaPlaybackState.Playing => MediaPlaybackStatus.Playing,
                MediaPlaybackState.Paused => MediaPlaybackStatus.Paused,
                _ => MediaPlaybackStatus.Stopped
            };
            PlaybackStateChanged?.Invoke(playing);
        };
    }

    private void OnSmtcButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        switch (args.Button)
        {
            case SystemMediaTransportControlsButton.Play:
            case SystemMediaTransportControlsButton.Pause:
                TogglePlayPauseRequested?.Invoke();
                break;
            case SystemMediaTransportControlsButton.Next:
                NextRequested?.Invoke();
                break;
            case SystemMediaTransportControlsButton.Previous:
                PreviousRequested?.Invoke();
                break;
        }
    }

    public void PlayUrl(string localProxyUrl, TrackItem track, string folderTitle)
    {
        var oldSource = _currentSource;
        _currentSource = MediaSource.CreateFromUri(new Uri(localProxyUrl));
        _player.Source = _currentSource;
        _player.Play();
        oldSource?.Dispose();

        UpdateSmtcMetadata(track, folderTitle);
    }

    private void UpdateSmtcMetadata(TrackItem track, string folderTitle)
    {
        try
        {
            var updater = _smtc.DisplayUpdater;
            updater.Type = MediaPlaybackType.Music;
            updater.MusicProperties.Title = track.Title;
            updater.MusicProperties.Artist = string.IsNullOrWhiteSpace(track.Author) ? "Bilibili" : track.Author;
            updater.MusicProperties.AlbumTitle = folderTitle;
            if (!string.IsNullOrWhiteSpace(track.CoverUrl) && Uri.TryCreate(track.CoverUrl, UriKind.Absolute, out var covUri))
            {
                updater.Thumbnail = RandomAccessStreamReference.CreateFromUri(covUri);
            }
            updater.Update();
        }
        catch
        {
            // Non-fatal metadata error
        }
    }

    public void Play() => _player.Play();

    public void Pause() => _player.Pause();

    public void Stop()
    {
        _player.Pause();
        _player.Source = null;
        _currentSource?.Dispose();
        _currentSource = null;
        _smtc.PlaybackStatus = MediaPlaybackStatus.Stopped;
    }

    public void Dispose()
    {
        _smtc.ButtonPressed -= OnSmtcButtonPressed;
        _currentSource?.Dispose();
        _player.Dispose();
    }
}
