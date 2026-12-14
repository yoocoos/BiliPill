namespace BiliPill.Models;

public enum PlayMode
{
    Sequential = 0,
    Shuffle = 1,
    RepeatOne = 2
}

public enum PillSizePreset
{
    Small = 0,
    Medium = 1,
    Large = 2
}

public enum PlaylistSourceType
{
    Favorite = 0,
    Season = 1,
    Series = 2,
    Video = 3
}

public class PlaylistSource
{
    public PlaylistSourceType Type { get; set; } = PlaylistSourceType.Favorite;
    public long Id { get; set; }
    public long Mid { get; set; }
    public string Bvid { get; set; } = "";
    public int? StartPage { get; set; }

    public string Key => Type == PlaylistSourceType.Video
        ? $"video:{Bvid}"
        : $"{Type}:{Id}";
}

public class AppConfig
{
    public string CookieHeader { get; set; } = "";
    public string SessData { get; set; } = "";
    public string BiliJct { get; set; } = "";
    public string DedeUserId { get; set; } = "";

    public long UserMid { get; set; }
    public string UserName { get; set; } = "";
    public string UserAvatarUrl { get; set; } = "";

    public PlaylistSourceType CurrentSourceType { get; set; } = PlaylistSourceType.Favorite;
    public long CurrentFavId { get; set; }
    public long CurrentSourceMid { get; set; }
    public string CurrentSourceBvid { get; set; } = "";
    public string CurrentFavTitle { get; set; } = "";

    public string LastBvid { get; set; } = "";
    public long LastCid { get; set; }

    public PlayMode PlayMode { get; set; } = PlayMode.Sequential;
    public double Volume { get; set; } = 0.65;
    public PillSizePreset PillSize { get; set; } = PillSizePreset.Small;
    public double BackgroundOpacity { get; set; } = 0.85;
    public bool Topmost { get; set; } = true;
    public bool ShowSongCover { get; set; } = false;

    public bool ApiEnabled { get; set; } = true;
    public int ApiPort { get; set; } = 22333;

    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
}

public class FavFolder
{
    public long Id { get; set; }
    public long Mid { get; set; }
    public PlaylistSourceType SourceType { get; set; } = PlaylistSourceType.Favorite;
    public string Title { get; set; } = "";
    public int MediaCount { get; set; }
    public bool IsCollected { get; set; }

    public string DisplayCount => MediaCount > 0 ? $"{MediaCount} 首" : "";

    public PlaylistSource ToSource() => new()
    {
        Type = SourceType,
        Id = Id,
        Mid = Mid
    };
}

public class TrackItem
{
    public string Bvid { get; set; } = "";
    public long Aid { get; set; }
    public long Cid { get; set; }
    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public string CoverUrl { get; set; } = "";
    public int DurationSeconds { get; set; }
    public long PlayCount { get; set; }
    public string TypeName { get; set; } = "";

    public string PlayCountText => PlayCount switch
    {
        <= 0 => "",
        >= 10000 => $"{PlayCount / 10000.0:0.0}万",
        _ => PlayCount.ToString()
    };

    public string DurationText
    {
        get
        {
            if (DurationSeconds <= 0) return "";
            var ts = TimeSpan.FromSeconds(DurationSeconds);
            return ts.TotalHours >= 1
                ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
                : $"{ts.Minutes:D2}:{ts.Seconds:D2}";
        }
    }
}

public class PlaylistLoadResult
{
    public string Title { get; set; } = "";
    public List<TrackItem> Tracks { get; set; } = [];
    public int PreferredStartIndex { get; set; } = 0;
}

public class QrCodeSession
{
    public string Url { get; set; } = "";
    public string QrCodeKey { get; set; } = "";
}

public enum QrPollStatus
{
    Waiting,
    Scanned,
    Expired,
    Success,
    Error
}

public class QrPollResult
{
    public QrPollStatus Status { get; set; }
    public string Message { get; set; } = "";
    public string CookieHeader { get; set; } = "";
    public string SessData { get; set; } = "";
    public string BiliJct { get; set; } = "";
    public string DedeUserId { get; set; } = "";
}

public class UserProfile
{
    public bool IsLoggedIn { get; set; }
    public long Mid { get; set; }
    public string Name { get; set; } = "";
    public string AvatarUrl { get; set; } = "";
}
