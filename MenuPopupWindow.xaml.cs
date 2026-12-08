using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using BiliPill.Models;
using BiliPill.Services;
using QRCoder;

namespace BiliPill;

public partial class MenuPopupWindow : Window
{
    private readonly MainWindow _owner;
    private readonly BiliApiService _api;
    private CancellationTokenSource? _qrCts;
    private bool _suppressSelectionEvents;
    private bool _isClosing;

    public MenuPopupWindow(MainWindow owner, BiliApiService api)
    {
        _suppressSelectionEvents = true;
        _owner = owner;
        _api = api;
        InitializeComponent();
        RefreshState();
    }

    public void RefreshState()
    {
        _suppressSelectionEvents = true;
        try
        {
            var cfg = _owner.Config;

            // Account section
            if (cfg.UserMid > 0 && !string.IsNullOrWhiteSpace(cfg.CookieHeader))
            {
                AccountNameText.Text = string.IsNullOrWhiteSpace(cfg.UserName) ? $"UID {cfg.UserMid}" : cfg.UserName;
                AccountSubText.Text = "已登录 · 支持私密收藏夹与高码率音频";
                LoginLogoutButton.Content = "退出登录";
                LoginLogoutButton.Style = (Style)FindResource("SmallActionBtn");
            }
            else
            {
                AccountNameText.Text = "未登录";
                AccountSubText.Text = "可直接播公开收藏夹，或扫码同步账号";
                LoginLogoutButton.Content = "扫码登录";
                LoginLogoutButton.Style = (Style)FindResource("AccentBtn");
            }

            if (_owner.CurrentAvatarImage != null)
            {
                PopupAvatarBrush.ImageSource = _owner.CurrentAvatarImage;
            }
            else
            {
                PopupAvatarBrush.ImageSource = CreateDefaultCircleBadge();
            }

            // Folders
            var folders = _owner.Folders;
            FolderSection.Visibility = folders.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            FolderListBox.ItemsSource = null;
            FolderListBox.ItemsSource = folders;
            if (cfg.CurrentFavId > 0)
            {
                var currentFolder = folders.FirstOrDefault(f =>
                    f.Id == cfg.CurrentFavId && f.SourceType == cfg.CurrentSourceType);
                if (currentFolder != null)
                {
                    FolderListBox.SelectedItem = currentFolder;
                }
            }

            // Tracks
            var tracks = _owner.Tracks;
            TracksHeaderText.Text = string.IsNullOrWhiteSpace(cfg.CurrentFavTitle)
                ? "播放列表"
                : $"播放列表 · {cfg.CurrentFavTitle}";
            TrackCountText.Text = tracks.Count > 0 ? $"{tracks.Count} 首" : "空";
            TrackListBox.ItemsSource = null;
            TrackListBox.ItemsSource = tracks;

            if (_owner.CurrentTrackIndex >= 0 && _owner.CurrentTrackIndex < tracks.Count)
            {
                TrackListBox.SelectedIndex = _owner.CurrentTrackIndex;
                TrackListBox.ScrollIntoView(tracks[_owner.CurrentTrackIndex]);
            }

            // Bottom bar
            ModeButton.Content = cfg.PlayMode switch
            {
                PlayMode.Sequential => "顺序",
                PlayMode.Shuffle => "随机",
                PlayMode.RepeatOne => "单曲",
                _ => "顺序"
            };

            VolumeSlider.Value = cfg.Volume;
            VolumeValueText.Text = $"{(int)Math.Round(cfg.Volume * 100)}%";

            OpacitySlider.Value = Math.Clamp(cfg.BackgroundOpacity, 0.5, 1.0);
            OpacityValueText.Text = $"{(int)Math.Round(OpacitySlider.Value * 100)}%";

            UpdateSizeButtonHighlight(cfg.PillSize);

            TopmostButton.Content = cfg.Topmost ? "置顶" : "未置顶";
            TopmostButton.Foreground = cfg.Topmost
                ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFB, 0x72, 0x99))
                : new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF));
        }
        finally
        {
            _suppressSelectionEvents = false;
        }
    }

    public void ShowNotice(string message, bool isError = false)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            PopupNoticeText.Visibility = Visibility.Collapsed;
            return;
        }

        PopupNoticeText.Text = message;
        PopupNoticeText.Foreground = isError
            ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0x7A, 0x8A))
            : new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x98, 0xE6, 0xB8));
        PopupNoticeText.Visibility = Visibility.Visible;
    }

    public void ShowAnchoredTo(Window pill)
    {
        // Park off-screen and invisible until exact SizeToContent height is measured,
        // eliminating any visible jump/flash at the top of the screen.
        Opacity = 0;
        Left = -32000;
        Top = -32000;

        void OnContentRendered(object? s, EventArgs e)
        {
            ContentRendered -= OnContentRendered;
            PositionNearPill(pill);
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(95))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            BeginAnimation(OpacityProperty, fade);
        }

        ContentRendered += OnContentRendered;
        Show();
        Activate();
    }

    public void PositionNearPill(Window pill)
    {
        UpdateLayout();
        var workArea = SystemParameters.WorkArea;
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var desiredLeft = pill.Left - 4;
        if (desiredLeft + width > workArea.Right)
            desiredLeft = workArea.Right - width - 4;
        if (desiredLeft < workArea.Left)
            desiredLeft = workArea.Left + 4;

        var popupHeight = ActualHeight > 0 ? ActualHeight : 430;
        double desiredTop;
        if (pill.Top - popupHeight + 6 >= workArea.Top)
        {
            desiredTop = pill.Top - popupHeight + 6;
        }
        else
        {
            desiredTop = pill.Top + pill.ActualHeight - 6;
            if (desiredTop + popupHeight > workArea.Bottom)
                desiredTop = Math.Max(workArea.Top + 4, workArea.Bottom - popupHeight - 4);
        }

        Left = desiredLeft;
        Top = desiredTop;
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        CloseSafely();
    }

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseSafely();
            e.Handled = true;
        }
    }

    public void CloseSafely()
    {
        if (_isClosing) return;
        _isClosing = true;
        CancelQrPolling();
        try { Close(); } catch { }
    }

    private void CancelQrPolling()
    {
        try
        {
            _qrCts?.Cancel();
            _qrCts?.Dispose();
        }
        catch { }
        _qrCts = null;
    }

    private async void LoginLogoutButton_Click(object sender, RoutedEventArgs e)
    {
        if (_owner.Config.UserMid > 0 && !string.IsNullOrWhiteSpace(_owner.Config.CookieHeader))
        {
            _owner.Logout();
            RefreshState();
            ShowNotice("已退出登录，仍可直接加载公开收藏夹");
            return;
        }

        await StartQrLoginAsync();
    }

    private async void RefreshQrButton_Click(object sender, RoutedEventArgs e)
    {
        await StartQrLoginAsync();
    }

    private void CancelQrButton_Click(object sender, RoutedEventArgs e)
    {
        CancelQrPolling();
        QrPanel.Visibility = Visibility.Collapsed;
        PositionNearPill(_owner);
    }

    private async Task StartQrLoginAsync()
    {
        CancelQrPolling();
        _qrCts = new CancellationTokenSource();
        var ct = _qrCts.Token;

        QrPanel.Visibility = Visibility.Visible;
        QrStatusText.Text = "正在获取二维码...";
        QrImage.Source = null;
        ShowNotice("");
        PositionNearPill(_owner);

        try
        {
            var session = await _api.GenerateQrCodeAsync(ct);
            QrImage.Source = RenderQrBitmap(session.Url);
            QrStatusText.Text = "请用 B 站手机 App 扫码";

            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(1800, ct);
                var poll = await _api.PollQrCodeAsync(session.QrCodeKey, ct);
                QrStatusText.Text = poll.Message;

                if (poll.Status == QrPollStatus.Success)
                {
                    QrPanel.Visibility = Visibility.Collapsed;
                    await _owner.CompleteLoginAsync(poll);
                    RefreshState();
                    ShowNotice("登录成功！已同步你的收藏夹");
                    PositionNearPill(_owner);
                    break;
                }

                if (poll.Status == QrPollStatus.Expired || poll.Status == QrPollStatus.Error)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when cancelled
        }
        catch (Exception ex)
        {
            QrStatusText.Text = $"获取失败：{ex.Message}";
        }
    }

    private static BitmapImage RenderQrBitmap(string content)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(content, QRCodeGenerator.ECCLevel.M);
        var pngQr = new PngByteQRCode(data);
        var bytes = pngQr.GetGraphic(8);

        var bmp = new BitmapImage();
        using var ms = new MemoryStream(bytes);
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private void FavInputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        FavInputHint.Visibility = string.IsNullOrEmpty(FavInputBox.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void FavInputBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await LoadFromInputAsync();
        }
    }

    private async void LoadFavInputButton_Click(object sender, RoutedEventArgs e)
    {
        await LoadFromInputAsync();
    }

    private async Task LoadFromInputAsync()
    {
        var raw = FavInputBox.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(raw))
        {
            ShowNotice("请粘贴 B 站收藏夹、合集、系列或视频 BV 链接", isError: true);
            return;
        }

        ShowNotice("正在解析链接...");
        var source = await _api.ParseInputAsync(raw);
        if (source == null)
        {
            ShowNotice("无法识别该链接（支持收藏夹 / 合集 / 系列 / BV视频 / b23.tv）", isError: true);
            return;
        }

        ShowNotice("正在加载列表...");
        var err = await _owner.LoadPlaylistSourceAsync(source, autoPlay: true);
        RefreshState();
        if (err == null)
        {
            FavInputBox.Text = "";
            ShowNotice($"已加载 [{_owner.Config.CurrentFavTitle}]（共 {_owner.Tracks.Count} 首）");
        }
        else
        {
            ShowNotice(err, isError: true);
        }
    }

    private async void RefreshFoldersButton_Click(object sender, RoutedEventArgs e)
    {
        ShowNotice("正在刷新收藏夹与合集列表...");
        await _owner.RefreshUserFoldersAsync();
        RefreshState();
        ShowNotice("已刷新列表");
    }

    private async void FolderListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionEvents) return;
        if (FolderListBox.SelectedItem is FavFolder folder)
        {
            ShowNotice($"正在加载 [{folder.Title}]...");
            var err = await _owner.LoadPlaylistSourceAsync(folder.ToSource(), autoPlay: true);
            RefreshState();
            ShowNotice(err ?? "", isError: err != null);
        }
    }

    private async void TrackListBox_Click(object sender, MouseButtonEventArgs e)
    {
        if (_suppressSelectionEvents) return;
        if (TrackListBox.SelectedIndex >= 0 && TrackListBox.SelectedIndex < _owner.Tracks.Count)
        {
            await _owner.PlayTrackAtIndexAsync(TrackListBox.SelectedIndex);
            RefreshState();
        }
    }

    private void ModeButton_Click(object sender, RoutedEventArgs e)
    {
        _owner.CyclePlayMode();
        RefreshState();
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressSelectionEvents || !IsLoaded) return;
        _owner.SetVolume(e.NewValue, showPillOverlay: false);
        VolumeValueText.Text = $"{(int)Math.Round(e.NewValue * 100)}%";
    }

    private void OpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressSelectionEvents || !IsLoaded) return;
        _owner.ApplyBackgroundOpacity(e.NewValue, save: true);
        OpacityValueText.Text = $"{(int)Math.Round(e.NewValue * 100)}%";
    }

    private void SizeSmallBtn_Click(object sender, RoutedEventArgs e) => SelectSize(PillSizePreset.Small);
    private void SizeMediumBtn_Click(object sender, RoutedEventArgs e) => SelectSize(PillSizePreset.Medium);
    private void SizeLargeBtn_Click(object sender, RoutedEventArgs e) => SelectSize(PillSizePreset.Large);

    private void SelectSize(PillSizePreset preset)
    {
        _owner.ApplyPillSize(preset, save: true);
        UpdateSizeButtonHighlight(preset);
        PositionNearPill(_owner);
    }

    private void UpdateSizeButtonHighlight(PillSizePreset preset)
    {
        var accent = (Style)FindResource("AccentBtn");
        var normal = (Style)FindResource("SmallActionBtn");
        SizeSmallBtn.Style = preset == PillSizePreset.Small ? accent : normal;
        SizeMediumBtn.Style = preset == PillSizePreset.Medium ? accent : normal;
        SizeLargeBtn.Style = preset == PillSizePreset.Large ? accent : normal;
    }

    private void TopmostButton_Click(object sender, RoutedEventArgs e)
    {
        _owner.ToggleTopmost();
        RefreshState();
    }

    private void ExitButton_Click(object sender, RoutedEventArgs e)
    {
        CloseSafely();
        _owner.ExitApplication();
    }

    private static DrawingImage CreateDefaultCircleBadge()
    {
        var group = new DrawingGroup();
        var grad = new LinearGradientBrush(
            System.Windows.Media.Color.FromRgb(0xFB, 0x72, 0x99),
            System.Windows.Media.Color.FromRgb(0x7C, 0x6B, 0xFF),
            45);
        group.Children.Add(new GeometryDrawing(grad, null, new EllipseGeometry(new System.Windows.Point(16, 16), 16, 16)));
        return new DrawingImage(group);
    }
}
