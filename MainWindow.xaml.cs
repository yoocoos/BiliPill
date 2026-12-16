using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BiliPill.Models;
using BiliPill.Services;
using Forms = System.Windows.Forms;

namespace BiliPill;

public partial class MainWindow : Window
{
    private const double MarqueeGapPx = 44.0;
    private const double MarqueeSpeedPxPerSec = 30.0;

    private readonly BiliApiService _api = new();
    private readonly LocalAudioProxy _proxy = new();
    private readonly AudioEngine _audio = new();
    private readonly LocalControlApi _controlApi;
    private readonly Random _rng = new();

    private readonly DispatcherTimer _uiTimer;
    private readonly DispatcherTimer _marqueeTimer;
    private readonly DispatcherTimer _volumeToastTimer;
    private readonly Stopwatch _marqueeClock = new();

    private Forms.NotifyIcon? _trayIcon;
    private Icon? _generatedTrayIcon;
    private MenuPopupWindow? _popup;
    private DateTime _popupClosedAt = DateTime.MinValue;

    private CancellationTokenSource? _playCts;
    private DoubleAnimation? _loadingSpinAnim;

    private string _baseStatusText = "点击左侧圆圈 · 选择收藏夹";
    private bool _showingVolumeToast;
    private double _marqueeOffset;
    private double _marqueeTextWidth;
    private bool _marqueeActive;
    private int _consecutiveFailures;

    private BitmapImage? _userAvatarBitmap;
    private BitmapImage? _trackCoverBitmap;

    public AppConfig Config { get; }
    public List<FavFolder> Folders { get; } = [];
    public List<TrackItem> Tracks { get; } = [];
    public int CurrentTrackIndex { get; private set; } = -1;
    public ImageSource? CurrentAvatarImage => _userAvatarBitmap;

    public MainWindow()
    {
        InitializeComponent();
        Config = ConfigService.Load();

        Topmost = Config.Topmost;
        _audio.Volume = Config.Volume;
        if (!string.IsNullOrWhiteSpace(Config.CookieHeader))
            _api.SetCookie(Config.CookieHeader);

        _controlApi = new LocalControlApi(this, _api);
        if (Config.ApiEnabled)
            _controlApi.TryStart(Config.ApiPort);

        ApplyPillSize(Config.PillSize, save: false);
        ApplyBackgroundOpacity(Config.BackgroundOpacity, save: false);

        RestoreWindowPosition();
        SetupTrayIcon();
        WireAudioEvents();

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _uiTimer.Tick += (_, _) => UpdateProgressHairline();
        _uiTimer.Start();

        _marqueeTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(25)
        };
        _marqueeTimer.Tick += (_, _) => StepMarquee();

        _volumeToastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        _volumeToastTimer.Tick += (_, _) =>
        {
            _volumeToastTimer.Stop();
            _showingVolumeToast = false;
            ApplyStatusText(_baseStatusText);
        };

        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        RefreshMarqueeLayout();

        if (!string.IsNullOrWhiteSpace(Config.CookieHeader))
        {
            try
            {
                var profile = await _api.GetNavUserInfoAsync();
                if (profile.IsLoggedIn)
                {
                    Config.UserMid = profile.Mid;
                    Config.UserName = profile.Name;
                    Config.UserAvatarUrl = profile.AvatarUrl;
                    ConfigService.Save(Config);

                    await LoadUserAvatarAsync(profile.AvatarUrl);
                    await RefreshUserFoldersAsync();
                }
                else
                {
                    Config.UserMid = 0;
                    Config.UserName = "";
                    Config.UserAvatarUrl = "";
                    Config.CookieHeader = "";
                    _api.SetCookie("");
                    ConfigService.Save(Config);
                }
            }
            catch
            {
                // Keep offline/retry state
            }
        }

        var savedSource = BuildSavedPlaylistSource();
        if (savedSource != null)
        {
            var name = string.IsNullOrWhiteSpace(Config.CurrentFavTitle)
                ? (savedSource.Type == PlaylistSourceType.Video ? savedSource.Bvid : savedSource.Id.ToString())
                : Config.CurrentFavTitle;
            SetBaseStatus($"正在加载 [{name}]...");
            var err = await LoadPlaylistSourceAsync(savedSource, autoPlay: false);
            if (err == null && Tracks.Count > 0)
            {
                var idx = Tracks.FindIndex(t =>
                    t.Bvid == Config.LastBvid && (Config.LastCid <= 0 || t.Cid == Config.LastCid));
                if (idx < 0)
                    idx = Tracks.FindIndex(t => t.Bvid == Config.LastBvid);
                CurrentTrackIndex = idx >= 0 ? idx : 0;
                var current = Tracks[CurrentTrackIndex];
                SetBaseStatus(FormatTrackLabel(current, isPlaying: false));
                if (_userAvatarBitmap == null || Config.ShowSongCover)
                {
                    await LoadTrackCoverAsync(current.CoverUrl);
                }
            }
            else if (err != null)
            {
                SetBaseStatus("点击左侧圆圈 · 粘贴收藏夹/合集/BV");
            }
        }
    }

    private void WireAudioEvents()
    {
        _audio.PlaybackStateChanged += playing =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                UpdatePlayPauseIcons(playing, isLoading: false);
                UpdateCurrentTrackStatusLabel(playing);
            });
        };

        _audio.TrackEnded += () =>
        {
            Dispatcher.BeginInvoke(async () =>
            {
                if (Config.PlayMode == PlayMode.RepeatOne && CurrentTrackIndex >= 0)
                {
                    await PlayTrackAtIndexAsync(CurrentTrackIndex);
                }
                else
                {
                    await PlayNextTrackAsync();
                }
            });
        };

        _audio.PlaybackFailed += msg =>
        {
            Dispatcher.BeginInvoke(async () =>
            {
                _consecutiveFailures++;
                if (_consecutiveFailures <= 3 && Tracks.Count > 1)
                {
                    SetBaseStatus("音频异常，自动切下一首...");
                    await Task.Delay(600);
                    await PlayNextTrackAsync();
                }
                else
                {
                    UpdatePlayPauseIcons(false, isLoading: false);
                    SetBaseStatus($"播放失败：{msg}");
                }
            });
        };

        _audio.NextRequested += () => Dispatcher.BeginInvoke(async () => await PlayNextTrackAsync());
        _audio.PreviousRequested += () => Dispatcher.BeginInvoke(async () => await PlayPreviousTrackAsync());
        _audio.TogglePlayPauseRequested += () => Dispatcher.BeginInvoke(async () => await TogglePlayPauseAsync());
    }

    #region Appearance: Size Presets & Opacity

    public void ApplyPillSize(PillSizePreset preset, bool save = true)
    {
        Config.PillSize = preset;

        double pillW, pillH, btnSize, fontSize, gapBtn, gapText, padLeft, padRight, marqueeH;
        switch (preset)
        {
            case PillSizePreset.Small:
                pillW = 240; pillH = 34; btnSize = 24; fontSize = 11.5;
                gapBtn = 5; gapText = 8; padLeft = 5; padRight = 12; marqueeH = 19;
                break;
            case PillSizePreset.Medium:
                pillW = 296; pillH = 40; btnSize = 28; fontSize = 12.5;
                gapBtn = 6; gapText = 10; padLeft = 6; padRight = 14; marqueeH = 21;
                break;
            default: // Large
                pillW = 360; pillH = 46; btnSize = 34; fontSize = 13.5;
                gapBtn = 7; gapText = 12; padLeft = 6; padRight = 16; marqueeH = 23;
                break;
        }

        const double outerMargin = 4;
        Width = pillW + outerMargin * 2;
        Height = pillH + outerMargin * 2;

        PillBorder.Height = pillH;
        var radius = pillH / 2.0;
        PillBorder.CornerRadius = new CornerRadius(radius);

        // Clip inner content strictly to the exact pill geometry so edges stay razor-clean
        PillInnerGrid.Clip = new RectangleGeometry(new Rect(0, 0, pillW, pillH), radius, radius);

        AvatarButton.Width = AvatarButton.Height = btnSize;
        PlayPauseButton.Width = PlayPauseButton.Height = btnSize;
        NextButton.Width = NextButton.Height = btnSize;

        Gap1Col.Width = new GridLength(gapBtn);
        Gap2Col.Width = new GridLength(gapBtn);
        Gap3Col.Width = new GridLength(gapText);
        ContentRow.Margin = new Thickness(padLeft, 0, padRight, 0);

        MarqueeHost.Height = marqueeH;
        StatusText1.FontSize = fontSize;
        StatusText2.FontSize = fontSize;
        var textTop = Math.Max(0, (marqueeH - fontSize * 1.38) / 2.0);
        Canvas.SetTop(StatusText1, textTop);
        Canvas.SetTop(StatusText2, textTop);

        if (save)
        {
            ConfigService.Save(Config);
            SaveWindowPosition();
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            RefreshMarqueeLayout();
            UpdateProgressHairline();
        });
    }

    public void ApplyBackgroundOpacity(double opacity, bool save = true)
    {
        opacity = Math.Clamp(opacity, 0.5, 1.0);
        Config.BackgroundOpacity = opacity;
        byte alpha = (byte)Math.Round(opacity * 255);
        PillBorder.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, 0, 0, 0));

        if (save)
        {
            ConfigService.Save(Config);
        }
    }

    #endregion

    private void RestoreWindowPosition()
    {
        var work = SystemParameters.WorkArea;
        if (Config.WindowLeft.HasValue && Config.WindowTop.HasValue)
        {
            var left = Math.Clamp(Config.WindowLeft.Value, work.Left - 80, work.Right - 80);
            var top = Math.Clamp(Config.WindowTop.Value, work.Top - 10, work.Bottom - 30);
            Left = left;
            Top = top;
        }
        else
        {
            Left = work.Left + (work.Width - Width) / 2;
            Top = work.Bottom - Height - 36;
        }
    }

    private void SaveWindowPosition()
    {
        Config.WindowLeft = Left;
        Config.WindowTop = Top;
        ConfigService.Save(Config);
    }

    #region Tray Icon

    private void SetupTrayIcon()
    {
        _generatedTrayIcon = CreatePillTrayIcon();
        _trayIcon = new Forms.NotifyIcon
        {
            Icon = _generatedTrayIcon,
            Text = "BiliPill · B站迷你收藏夹播放器",
            Visible = true
        };

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("显示 / 隐藏小胶囊", null, (_, _) => Dispatcher.BeginInvoke(ToggleVisibility));
        menu.Items.Add("播放 / 暂停", null, (_, _) => Dispatcher.BeginInvoke(async () => await TogglePlayPauseAsync()));
        menu.Items.Add("下一首", null, (_, _) => Dispatcher.BeginInvoke(async () => await PlayNextTrackAsync()));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => Dispatcher.BeginInvoke(ExitApplication));
        _trayIcon.ContextMenuStrip = menu;

        _trayIcon.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
                Dispatcher.BeginInvoke(ToggleVisibility);
        };
    }

    private static Icon CreatePillTrayIcon()
    {
        try
        {
            var streamInfo = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (streamInfo?.Stream != null)
            {
                using var s = streamInfo.Stream;
                return new Icon(s, 32, 32);
            }
        }
        catch { }

        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(System.Drawing.Color.Transparent);

        using var bgBrush = new SolidBrush(System.Drawing.Color.FromArgb(245, 16, 16, 20));
        using var borderPen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(220, 251, 114, 153), 2f);
        g.FillEllipse(bgBrush, 2, 2, 28, 28);
        g.DrawEllipse(borderPen, 2, 2, 28, 28);

        using var whiteBrush = new SolidBrush(System.Drawing.Color.White);
        g.FillPolygon(whiteBrush, new[]
        {
            new System.Drawing.Point(13, 10),
            new System.Drawing.Point(23, 16),
            new System.Drawing.Point(13, 22)
        });

        var hIcon = bmp.GetHicon();
        return System.Drawing.Icon.FromHandle(hIcon);
    }

    private void ToggleVisibility()
    {
        if (IsVisible)
        {
            _popup?.CloseSafely();
            Hide();
            _marqueeTimer.Stop();
        }
        else
        {
            Show();
            Activate();
            RefreshMarqueeLayout();
        }
    }

    #endregion

    #region Public Controller Actions

    public async Task CompleteLoginAsync(QrPollResult poll)
    {
        Config.CookieHeader = poll.CookieHeader;
        Config.SessData = poll.SessData;
        Config.BiliJct = poll.BiliJct;
        Config.DedeUserId = poll.DedeUserId;
        _api.SetCookie(poll.CookieHeader);

        try
        {
            var profile = await _api.GetNavUserInfoAsync();
            if (profile.IsLoggedIn)
            {
                Config.UserMid = profile.Mid;
                Config.UserName = profile.Name;
                Config.UserAvatarUrl = profile.AvatarUrl;
                await LoadUserAvatarAsync(profile.AvatarUrl);
                await RefreshUserFoldersAsync();
            }
        }
        catch { }

        ConfigService.Save(Config);
    }

    public void Logout()
    {
        Config.CookieHeader = "";
        Config.SessData = "";
        Config.BiliJct = "";
        Config.DedeUserId = "";
        Config.UserMid = 0;
        Config.UserName = "";
        Config.UserAvatarUrl = "";
        _api.SetCookie("");
        _userAvatarBitmap = null;
        Folders.Clear();
        ConfigService.Save(Config);
        RefreshAvatarCircleVisual();
    }

    public async Task RefreshUserFoldersAsync()
    {
        if (Config.UserMid <= 0) return;
        try
        {
            var list = await _api.GetUserFavFoldersAsync(Config.UserMid);
            Folders.Clear();
            Folders.AddRange(list);
        }
        catch
        {
            // Keep existing folders
        }
    }

    private PlaylistSource? BuildSavedPlaylistSource()
    {
        if (Config.CurrentSourceType == PlaylistSourceType.Video)
        {
            if (string.IsNullOrWhiteSpace(Config.CurrentSourceBvid)) return null;
            return new PlaylistSource
            {
                Type = PlaylistSourceType.Video,
                Bvid = Config.CurrentSourceBvid
            };
        }

        if (Config.CurrentFavId <= 0) return null;
        return new PlaylistSource
        {
            Type = Config.CurrentSourceType,
            Id = Config.CurrentFavId,
            Mid = Config.CurrentSourceMid
        };
    }

    public async Task<string?> LoadPlaylistSourceAsync(PlaylistSource source, bool autoPlay)
    {
        try
        {
            var result = await _api.LoadPlaylistAsync(source);
            if (result.Tracks.Count == 0)
                return "该列表没有可播放的有效视频";

            Tracks.Clear();
            Tracks.AddRange(result.Tracks);

            Config.CurrentSourceType = source.Type;
            Config.CurrentFavId = source.Id;
            Config.CurrentSourceMid = source.Mid;
            Config.CurrentSourceBvid = source.Bvid;
            Config.CurrentFavTitle = result.Title;
            ConfigService.Save(Config);

            CurrentTrackIndex = Math.Clamp(result.PreferredStartIndex, 0, Tracks.Count - 1);
            if (autoPlay)
            {
                var startIdx = (result.PreferredStartIndex > 0 || Config.PlayMode != PlayMode.Shuffle)
                    ? CurrentTrackIndex
                    : _rng.Next(Tracks.Count);
                await PlayTrackAtIndexAsync(startIdx);
            }
            else
            {
                SetBaseStatus(FormatTrackLabel(Tracks[CurrentTrackIndex], isPlaying: false));
            }

            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public async Task PlayTrackAtIndexAsync(int index)
    {
        if (Tracks.Count == 0) return;
        index = ((index % Tracks.Count) + Tracks.Count) % Tracks.Count;

        _playCts?.Cancel();
        _playCts?.Dispose();
        _playCts = new CancellationTokenSource();
        var ct = _playCts.Token;

        CurrentTrackIndex = index;
        var track = Tracks[index];
        Config.LastBvid = track.Bvid;
        Config.LastCid = track.Cid;
        ConfigService.Save(Config);

        UpdatePlayPauseIcons(false, isLoading: true);
        SetBaseStatus($"缓冲中 · {track.Title}");

        _ = LoadTrackCoverAsync(track.CoverUrl);

        try
        {
            var streamUrls = await _api.GetAudioStreamUrlsAsync(track, ct);
            if (ct.IsCancellationRequested) return;

            var localUrl = _proxy.RegisterTrack(streamUrls, _api.CookieHeader);
            _consecutiveFailures = 0;
            _audio.PlayUrl(localUrl, track, Config.CurrentFavTitle);
            UpdateCurrentTrackStatusLabel(isPlaying: true);
            _popup?.RefreshState();
        }
        catch (OperationCanceledException)
        {
            // Switched quickly
        }
        catch (Exception ex)
        {
            _consecutiveFailures++;
            if (_consecutiveFailures <= 3 && Tracks.Count > 1 && !ct.IsCancellationRequested)
            {
                SetBaseStatus("跳过不可用歌曲，切换下一首...");
                await Task.Delay(500, ct);
                await PlayNextTrackAsync();
            }
            else
            {
                UpdatePlayPauseIcons(false, isLoading: false);
                SetBaseStatus($"加载失败：{ex.Message}");
            }
        }
    }

    public async Task TogglePlayPauseAsync()
    {
        if (Tracks.Count == 0)
        {
            OpenOrTogglePopup();
            return;
        }

        if (!_audio.HasMedia)
        {
            var idx = CurrentTrackIndex >= 0 ? CurrentTrackIndex : 0;
            await PlayTrackAtIndexAsync(idx);
            return;
        }

        if (_audio.IsPlaying)
            _audio.Pause();
        else
            _audio.Play();
    }

    public async Task PlayNextTrackAsync()
    {
        if (Tracks.Count == 0)
        {
            OpenOrTogglePopup();
            return;
        }

        int next;
        if (Config.PlayMode == PlayMode.Shuffle && Tracks.Count > 1)
        {
            do
            {
                next = _rng.Next(Tracks.Count);
            } while (next == CurrentTrackIndex);
        }
        else
        {
            next = (CurrentTrackIndex + 1) % Tracks.Count;
        }

        await PlayTrackAtIndexAsync(next);
    }

    public async Task PlayPreviousTrackAsync()
    {
        if (Tracks.Count == 0) return;
        var prev = (CurrentTrackIndex - 1 + Tracks.Count) % Tracks.Count;
        await PlayTrackAtIndexAsync(prev);
    }

    public void CyclePlayMode()
    {
        Config.PlayMode = Config.PlayMode switch
        {
            PlayMode.Sequential => PlayMode.Shuffle,
            PlayMode.Shuffle => PlayMode.RepeatOne,
            _ => PlayMode.Sequential
        };
        ConfigService.Save(Config);

        ShowTemporaryToast(Config.PlayMode switch
        {
            PlayMode.Sequential => "模式：顺序播放",
            PlayMode.Shuffle => "模式：随机播放",
            _ => "模式：单曲循环"
        });
    }

    public void SetVolume(double volume, bool showPillOverlay = true)
    {
        volume = Math.Clamp(volume, 0.0, 1.0);
        Config.Volume = volume;
        _audio.Volume = volume;
        ConfigService.Save(Config);

        if (showPillOverlay)
            ShowTemporaryToast($"音量 {(int)Math.Round(volume * 100)}%");
    }

    public void ToggleTopmost()
    {
        Config.Topmost = !Config.Topmost;
        Topmost = Config.Topmost;
        ConfigService.Save(Config);
        ShowTemporaryToast(Config.Topmost ? "窗口已置顶" : "已取消置顶");
    }

    public void ToggleAvatarDisplayMode()
    {
        Config.ShowSongCover = !Config.ShowSongCover;
        ConfigService.Save(Config);
        RefreshAvatarCircleVisual();
        ShowTemporaryToast(Config.ShowSongCover ? "圆标：歌曲封面" : "圆标：账号头像");
    }

    public object GetStatusSnapshot()
    {
        var track = (CurrentTrackIndex >= 0 && CurrentTrackIndex < Tracks.Count)
            ? Tracks[CurrentTrackIndex]
            : null;
        return new
        {
            isPlaying = _audio.IsPlaying,
            isPaused = _audio.IsPaused,
            hasMedia = _audio.HasMedia,
            isVisible = IsVisible,
            folderTitle = Config.CurrentFavTitle,
            trackIndex = CurrentTrackIndex,
            trackCount = Tracks.Count,
            volume = Math.Round(Config.Volume, 2),
            volumePercent = (int)Math.Round(Config.Volume * 100),
            playMode = Config.PlayMode.ToString().ToLowerInvariant(),
            progress = Math.Round(_audio.Progress, 4),
            apiPort = _controlApi.IsRunning ? _controlApi.Port : 0,
            currentTrack = track == null ? null : new
            {
                bvid = track.Bvid,
                cid = track.Cid,
                title = track.Title,
                author = track.Author,
                duration = track.DurationText
            }
        };
    }

    public async Task LoadSearchResultsAndPlayAsync(string query, List<TrackItem> results, int pickIndex)
    {
        if (results.Count == 0) return;
        Tracks.Clear();
        Tracks.AddRange(results);

        Config.CurrentSourceType = PlaylistSourceType.Video;
        Config.CurrentFavId = 0;
        Config.CurrentSourceMid = 0;
        Config.CurrentSourceBvid = results[pickIndex].Bvid;
        Config.CurrentFavTitle = $"搜索: {query}";
        ConfigService.Save(Config);

        await PlayTrackAtIndexAsync(pickIndex);
        _popup?.RefreshState();
    }

    public async Task<(List<TrackItem> Added, int FirstAddedIndex)> AddTracksToPlaylistAsync(
        List<TrackItem> incoming,
        bool insertNext = false,
        bool replace = false,
        bool playNow = false,
        string? playlistTitle = null)
    {
        var added = new List<TrackItem>();
        if (incoming.Count == 0)
            return (added, -1);

        if (replace)
        {
            Tracks.Clear();
            CurrentTrackIndex = -1;
            Config.CurrentSourceType = PlaylistSourceType.Video;
            Config.CurrentFavId = 0;
            Config.CurrentSourceMid = 0;
            Config.CurrentFavTitle = string.IsNullOrWhiteSpace(playlistTitle) ? "AI 推荐歌单" : playlistTitle.Trim();
        }
        else if (Tracks.Count == 0 && !string.IsNullOrWhiteSpace(playlistTitle))
        {
            Config.CurrentFavTitle = playlistTitle.Trim();
        }
        else if (string.IsNullOrWhiteSpace(Config.CurrentFavTitle))
        {
            Config.CurrentFavTitle = string.IsNullOrWhiteSpace(playlistTitle) ? "自定义列表" : playlistTitle.Trim();
        }

        // Deduplicate against existing tracks (by Bvid + Cid when Cid > 0, else by Bvid)
        var uniqueIncoming = new List<TrackItem>();
        foreach (var t in incoming)
        {
            if (string.IsNullOrWhiteSpace(t.Bvid)) continue;
            bool exists = Tracks.Any(e =>
                e.Bvid.Equals(t.Bvid, StringComparison.OrdinalIgnoreCase) &&
                (t.Cid <= 0 || e.Cid <= 0 || e.Cid == t.Cid))
                || uniqueIncoming.Any(e =>
                    e.Bvid.Equals(t.Bvid, StringComparison.OrdinalIgnoreCase) &&
                    (t.Cid <= 0 || e.Cid <= 0 || e.Cid == t.Cid));
            if (!exists)
                uniqueIncoming.Add(t);
        }

        if (uniqueIncoming.Count == 0)
        {
            _popup?.RefreshState();
            return (added, -1);
        }

        int insertAt;
        if (insertNext && CurrentTrackIndex >= 0 && CurrentTrackIndex < Tracks.Count)
        {
            insertAt = CurrentTrackIndex + 1;
            Tracks.InsertRange(insertAt, uniqueIncoming);
        }
        else
        {
            insertAt = Tracks.Count;
            Tracks.AddRange(uniqueIncoming);
        }

        added.AddRange(uniqueIncoming);
        if (string.IsNullOrWhiteSpace(Config.CurrentSourceBvid) && added.Count > 0)
            Config.CurrentSourceBvid = added[0].Bvid;
        ConfigService.Save(Config);

        if (playNow || (replace && Tracks.Count > 0) || (!_audio.HasMedia && CurrentTrackIndex < 0))
        {
            await PlayTrackAtIndexAsync(insertAt);
        }
        else
        {
            var toast = insertNext
                ? (added.Count == 1 ? $"已插播：{added[0].Title}" : $"已插播 {added.Count} 首到下一首")
                : (added.Count == 1 ? $"已加入列表：{added[0].Title}" : $"已加入 {added.Count} 首到列表");
            ShowTemporaryToast(toast);
            _popup?.RefreshState();
        }

        return (added, insertAt);
    }

    public TrackItem? RemoveTrackFromPlaylist(int? index, string? bvid, string? keyword)
    {
        if (Tracks.Count == 0) return null;

        int targetIdx = -1;
        if (index.HasValue && index.Value >= 0 && index.Value < Tracks.Count)
        {
            targetIdx = index.Value;
        }
        else if (!string.IsNullOrWhiteSpace(bvid))
        {
            targetIdx = Tracks.FindIndex(t => t.Bvid.Equals(bvid.Trim(), StringComparison.OrdinalIgnoreCase));
        }
        else if (!string.IsNullOrWhiteSpace(keyword))
        {
            targetIdx = Tracks.FindIndex(t =>
                t.Title.Contains(keyword.Trim(), StringComparison.OrdinalIgnoreCase) ||
                t.Author.Contains(keyword.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        if (targetIdx < 0) return null;

        var removed = Tracks[targetIdx];
        Tracks.RemoveAt(targetIdx);

        if (Tracks.Count == 0)
        {
            CurrentTrackIndex = -1;
            _audio.Stop();
            UpdatePlayPauseIcons(false, isLoading: false);
            SetBaseStatus("播放列表已清空");
        }
        else if (targetIdx < CurrentTrackIndex)
        {
            CurrentTrackIndex--;
        }
        else if (targetIdx == CurrentTrackIndex)
        {
            CurrentTrackIndex = Math.Min(CurrentTrackIndex, Tracks.Count - 1);
            if (_audio.IsPlaying)
                _ = PlayTrackAtIndexAsync(CurrentTrackIndex);
        }

        ShowTemporaryToast($"已移除：{removed.Title}");
        _popup?.RefreshState();
        return removed;
    }

    public void ClearPlaylist()
    {
        Tracks.Clear();
        CurrentTrackIndex = -1;
        _audio.Stop();
        UpdatePlayPauseIcons(false, isLoading: false);
        SetBaseStatus("播放列表已清空");
        _popup?.RefreshState();
    }

    public void PausePlayback() => _audio.Pause();

    public async Task ResumeOrStartAsync()
    {
        if (Tracks.Count == 0) return;
        if (!_audio.HasMedia)
        {
            var idx = CurrentTrackIndex >= 0 ? CurrentTrackIndex : 0;
            await PlayTrackAtIndexAsync(idx);
            return;
        }
        _audio.Play();
    }

    public void SetPlayModePublic(PlayMode mode) => SetPlayMode(mode);

    public void ShowPill()
    {
        if (!IsVisible)
        {
            Show();
            RefreshMarqueeLayout();
        }
        Activate();
    }

    public void HidePill()
    {
        if (IsVisible)
        {
            _popup?.CloseSafely();
            Hide();
            _marqueeTimer.Stop();
        }
    }

    public void ExitApplication()
    {
        SaveWindowPosition();
        _popup?.CloseSafely();
        _uiTimer.Stop();
        _marqueeTimer.Stop();
        _volumeToastTimer.Stop();
        _playCts?.Cancel();
        _controlApi.Dispose();
        _audio.Dispose();
        _proxy.Dispose();
        _api.Dispose();

        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
        _generatedTrayIcon?.Dispose();

        System.Windows.Application.Current.Shutdown();
    }

    #endregion

    #region Visuals, Seamless Marquee & Avatars

    private async Task LoadUserAvatarAsync(string url)
    {
        var bmp = await DownloadBitmapAsync(url);
        if (bmp != null)
        {
            _userAvatarBitmap = bmp;
            RefreshAvatarCircleVisual();
            _popup?.RefreshState();
        }
    }

    private async Task LoadTrackCoverAsync(string url)
    {
        var bmp = await DownloadBitmapAsync(url);
        if (bmp != null)
        {
            _trackCoverBitmap = bmp;
            RefreshAvatarCircleVisual();
        }
    }

    private async Task<BitmapImage?> DownloadBitmapAsync(string url)
    {
        var bytes = await _api.DownloadImageBytesAsync(url);
        if (bytes == null || bytes.Length == 0) return null;

        try
        {
            var bmp = new BitmapImage();
            using var ms = new MemoryStream(bytes);
            bmp.BeginInit();
            bmp.DecodePixelWidth = 96;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private void RefreshAvatarCircleVisual()
    {
        var chosen = Config.ShowSongCover
            ? (_trackCoverBitmap ?? _userAvatarBitmap)
            : (_userAvatarBitmap ?? _trackCoverBitmap);

        if (chosen != null)
        {
            AvatarImageBrush.ImageSource = chosen;
            AvatarImageEllipse.Visibility = Visibility.Visible;
            AvatarFallbackBg.Visibility = Visibility.Collapsed;
            AvatarFallbackIcon.Visibility = Visibility.Collapsed;
        }
        else
        {
            AvatarImageEllipse.Visibility = Visibility.Collapsed;
            AvatarFallbackBg.Visibility = Visibility.Visible;
            AvatarFallbackIcon.Visibility = Visibility.Visible;
        }
    }

    private void UpdatePlayPauseIcons(bool isPlaying, bool isLoading)
    {
        if (isLoading)
        {
            PlayIcon.Visibility = Visibility.Collapsed;
            PauseIcon.Visibility = Visibility.Collapsed;
            LoadingIcon.Visibility = Visibility.Visible;
            if (_loadingSpinAnim == null)
            {
                _loadingSpinAnim = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.1))
                {
                    RepeatBehavior = RepeatBehavior.Forever
                };
                LoadingRotate.BeginAnimation(RotateTransform.AngleProperty, _loadingSpinAnim);
            }
            return;
        }

        if (_loadingSpinAnim != null)
        {
            LoadingRotate.BeginAnimation(RotateTransform.AngleProperty, null);
            _loadingSpinAnim = null;
        }

        LoadingIcon.Visibility = Visibility.Collapsed;
        PlayIcon.Visibility = isPlaying ? Visibility.Collapsed : Visibility.Visible;
        PauseIcon.Visibility = isPlaying ? Visibility.Visible : Visibility.Collapsed;
    }

    private string FormatTrackLabel(TrackItem track, bool isPlaying)
    {
        var folderPart = string.IsNullOrWhiteSpace(Config.CurrentFavTitle) ? "" : $"  ·  [{Config.CurrentFavTitle}]";
        return isPlaying ? $"{track.Title}{folderPart}" : $"已暂停 · {track.Title}{folderPart}";
    }

    private void UpdateCurrentTrackStatusLabel(bool isPlaying)
    {
        if (CurrentTrackIndex < 0 || CurrentTrackIndex >= Tracks.Count) return;
        var track = Tracks[CurrentTrackIndex];
        SetBaseStatus(FormatTrackLabel(track, isPlaying));
        ToolTip = $"{track.Title}\nUP: {track.Author}";
    }

    private void SetBaseStatus(string text)
    {
        _baseStatusText = text;
        if (!_showingVolumeToast)
            ApplyStatusText(text);
    }

    private void ShowTemporaryToast(string text)
    {
        _showingVolumeToast = true;
        ApplyStatusText(text);
        _volumeToastTimer.Stop();
        _volumeToastTimer.Start();
    }

    private void ApplyStatusText(string text)
    {
        StatusText1.Text = text;
        StatusText2.Text = text;
        _marqueeOffset = 0;
        RefreshMarqueeLayout();
    }

    private void RefreshMarqueeLayout()
    {
        StatusText1.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        _marqueeTextWidth = StatusText1.DesiredSize.Width;
        var hostWidth = MarqueeHost.ActualWidth;

        if (hostWidth <= 0 || _marqueeTextWidth <= hostWidth - 2)
        {
            _marqueeActive = false;
            _marqueeTimer.Stop();
            _marqueeOffset = 0;
            Canvas.SetLeft(StatusText1, 0);
            StatusText2.Visibility = Visibility.Collapsed;
            return;
        }

        // Seamless infinite loop: two identical copies separated by MarqueeGapPx
        _marqueeActive = true;
        var cycle = _marqueeTextWidth + MarqueeGapPx;
        _marqueeOffset %= cycle;
        StatusText2.Visibility = Visibility.Visible;
        Canvas.SetLeft(StatusText1, -_marqueeOffset);
        Canvas.SetLeft(StatusText2, cycle - _marqueeOffset);

        if (IsVisible && !_marqueeTimer.IsEnabled)
        {
            _marqueeClock.Restart();
            _marqueeTimer.Start();
        }
    }

    private void StepMarquee()
    {
        if (!_marqueeActive || !IsVisible)
        {
            _marqueeTimer.Stop();
            return;
        }

        var dt = _marqueeClock.Elapsed.TotalSeconds;
        _marqueeClock.Restart();
        if (dt > 0.1) dt = 0.025; // Clamp after sleep/resume

        var cycle = _marqueeTextWidth + MarqueeGapPx;
        if (cycle <= 0) return;

        _marqueeOffset = (_marqueeOffset + MarqueeSpeedPxPerSec * dt) % cycle;
        Canvas.SetLeft(StatusText1, -_marqueeOffset);
        Canvas.SetLeft(StatusText2, cycle - _marqueeOffset);
    }

    private void UpdateProgressHairline()
    {
        if (!_audio.HasMedia)
        {
            AvatarProgressRing.Visibility = Visibility.Collapsed;
            return;
        }

        var progress = Math.Clamp(_audio.Progress, 0.0, 1.0);
        if (progress <= 0.002)
        {
            AvatarProgressRing.Visibility = Visibility.Collapsed;
            return;
        }

        AvatarProgressRing.Visibility = Visibility.Visible;

        // StrokeDashArray values are expressed in multiples of StrokeThickness (6.5).
        // Effective centerline diameter = Width (90) - StrokeThickness (6.5) = 83.5.
        const double strokeThickness = 6.5;
        const double centerlineDiameter = 90.0 - strokeThickness;
        const double circumferenceInUnits = Math.PI * centerlineDiameter / strokeThickness;

        if (progress >= 0.998)
        {
            AvatarProgressRing.StrokeDashArray = null;
            return;
        }

        var dash = circumferenceInUnits * progress;
        AvatarProgressRing.StrokeDashArray = new DoubleCollection { dash, circumferenceInUnits + 2.0 };
    }

    #endregion

    #region Window & Button Events

    private void AvatarButton_Click(object sender, RoutedEventArgs e)
    {
        OpenOrTogglePopup();
    }

    private void OpenOrTogglePopup()
    {
        if (_popup != null)
        {
            _popup.CloseSafely();
            return;
        }

        if ((DateTime.UtcNow - _popupClosedAt).TotalMilliseconds < 240)
            return;

        _popup = new MenuPopupWindow(this, _api);
        _popup.Closed += (_, _) =>
        {
            _popup = null;
            _popupClosedAt = DateTime.UtcNow;
        };
        _popup.ShowAnchoredTo(this);
    }

    private async void PlayPauseButton_Click(object sender, RoutedEventArgs e)
    {
        await TogglePlayPauseAsync();
    }

    private async void NextButton_Click(object sender, RoutedEventArgs e)
    {
        await PlayNextTrackAsync();
    }

    private async void NextButton_RightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        await PlayPreviousTrackAsync();
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try
            {
                DragMove();
                SaveWindowPosition();
            }
            catch { }
        }
    }

    private void Window_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        var step = e.Delta > 0 ? 0.05 : -0.05;
        SetVolume(Config.Volume + step, showPillOverlay: true);
    }

    private void Window_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        var menu = new ContextMenu();

        var mPrev = new MenuItem { Header = "上一首", IsEnabled = Tracks.Count > 1 };
        mPrev.Click += async (_, _) => await PlayPreviousTrackAsync();
        menu.Items.Add(mPrev);

        var mPlay = new MenuItem { Header = _audio.IsPlaying ? "暂停" : "播放" };
        mPlay.Click += async (_, _) => await TogglePlayPauseAsync();
        menu.Items.Add(mPlay);

        var mNext = new MenuItem { Header = "下一首", IsEnabled = Tracks.Count > 0 };
        mNext.Click += async (_, _) => await PlayNextTrackAsync();
        menu.Items.Add(mNext);

        menu.Items.Add(new Separator());

        var mSeq = new MenuItem { Header = "顺序播放", IsChecked = Config.PlayMode == PlayMode.Sequential };
        mSeq.Click += (_, _) => SetPlayMode(PlayMode.Sequential);
        menu.Items.Add(mSeq);

        var mShuf = new MenuItem { Header = "随机播放", IsChecked = Config.PlayMode == PlayMode.Shuffle };
        mShuf.Click += (_, _) => SetPlayMode(PlayMode.Shuffle);
        menu.Items.Add(mShuf);

        var mRep = new MenuItem { Header = "单曲循环", IsChecked = Config.PlayMode == PlayMode.RepeatOne };
        mRep.Click += (_, _) => SetPlayMode(PlayMode.RepeatOne);
        menu.Items.Add(mRep);

        menu.Items.Add(new Separator());

        // Size presets in right-click menu
        var mSmall = new MenuItem { Header = "尺寸：小（迷你）", IsChecked = Config.PillSize == PillSizePreset.Small };
        mSmall.Click += (_, _) => ApplyPillSize(PillSizePreset.Small);
        menu.Items.Add(mSmall);

        var mMed = new MenuItem { Header = "尺寸：中（标准）", IsChecked = Config.PillSize == PillSizePreset.Medium };
        mMed.Click += (_, _) => ApplyPillSize(PillSizePreset.Medium);
        menu.Items.Add(mMed);

        var mLarge = new MenuItem { Header = "尺寸：大（宽屏）", IsChecked = Config.PillSize == PillSizePreset.Large };
        mLarge.Click += (_, _) => ApplyPillSize(PillSizePreset.Large);
        menu.Items.Add(mLarge);

        menu.Items.Add(new Separator());

        var mCover = new MenuItem { Header = "圆标显示歌曲封面", IsChecked = Config.ShowSongCover };
        mCover.Click += (_, _) => ToggleAvatarDisplayMode();
        menu.Items.Add(mCover);

        var mTop = new MenuItem { Header = "窗口置顶", IsChecked = Config.Topmost };
        mTop.Click += (_, _) => ToggleTopmost();
        menu.Items.Add(mTop);

        var mHide = new MenuItem { Header = "隐藏到托盘" };
        mHide.Click += (_, _) => ToggleVisibility();
        menu.Items.Add(mHide);

        menu.Items.Add(new Separator());

        var mExit = new MenuItem { Header = "退出 BiliPill" };
        mExit.Click += (_, _) => ExitApplication();
        menu.Items.Add(mExit);

        menu.Items.Add(new Separator());

        var mCredit = new MenuItem
        {
            Header = _controlApi.IsRunning
                ? $"AI 接口 127.0.0.1:{_controlApi.Port} · Gemini 4 Neon & 鸢克斯"
                : "BiliPill · Gemini 4 Neon & 鸢克斯",
            IsEnabled = false,
            FontSize = 11,
            Padding = new Thickness(10, 4, 10, 4)
        };
        menu.Items.Add(mCredit);

        menu.PlacementTarget = this;
        menu.IsOpen = true;
    }

    private void SetPlayMode(PlayMode mode)
    {
        Config.PlayMode = mode;
        ConfigService.Save(Config);
        ShowTemporaryToast(mode switch
        {
            PlayMode.Sequential => "模式：顺序播放",
            PlayMode.Shuffle => "模式：随机播放",
            _ => "模式：单曲循环"
        });
    }

    private void MarqueeHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        RefreshMarqueeLayout();
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        SaveWindowPosition();
    }

    #endregion
}
