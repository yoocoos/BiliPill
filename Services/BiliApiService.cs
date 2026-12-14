using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BiliPill.Models;

namespace BiliPill.Services;

public class BiliApiService : IDisposable
{
    public const string DefaultUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36";

    private static readonly int[] MixinKeyEncTab =
    [
        46, 47, 18, 2, 53, 8, 23, 32, 15, 50, 10, 31, 58, 3, 45, 35,
        27, 43, 5, 49, 33, 9, 42, 19, 29, 28, 14, 39, 12, 38, 41, 13,
        37, 48, 7, 16, 24, 55, 40, 61, 26, 17, 0, 1, 60, 51, 30, 4,
        22, 25, 54, 21, 56, 59, 6, 63, 57, 62, 11, 36, 20, 34, 44, 52
    ];

    private readonly HttpClient _http;
    private readonly HttpClient _noRedirectHttp;
    private string _cookieHeader = "";
    private string _anonBuvidCookie = "";
    private string _wbiMixinKey = "";
    private DateTime _wbiFetchedAt = DateTime.MinValue;

    public BiliApiService()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            UseCookies = false
        };
        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(15)
        };

        var noRedirHandler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false
        };
        _noRedirectHttp = new HttpClient(noRedirHandler)
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
    }

    public string CookieHeader => !string.IsNullOrWhiteSpace(_cookieHeader) ? _cookieHeader : _anonBuvidCookie;

    public void SetCookie(string cookieHeader)
    {
        _cookieHeader = cookieHeader?.Trim() ?? "";
        _wbiMixinKey = "";
        _wbiFetchedAt = DateTime.MinValue;
    }

    private async Task EnsureAnonBuvidAsync(CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(_cookieHeader) || !string.IsNullOrWhiteSpace(_anonBuvidCookie))
            return;

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.bilibili.com/x/frontend/finger/spi");
            req.Headers.TryAddWithoutValidation("User-Agent", DefaultUserAgent);
            req.Headers.TryAddWithoutValidation("Referer", "https://www.bilibili.com/");
            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return;

            await using var s = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(s, cancellationToken: ct);
            if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
            {
                var b3 = data.TryGetProperty("b_3", out var p3) ? p3.GetString() : null;
                var b4 = data.TryGetProperty("b_4", out var p4) ? p4.GetString() : null;
                if (!string.IsNullOrWhiteSpace(b3))
                {
                    _anonBuvidCookie = string.IsNullOrWhiteSpace(b4)
                        ? $"buvid3={b3}"
                        : $"buvid3={b3}; buvid4={b4}";
                }
            }
        }
        catch
        {
            // Optional anonymous fingerprint
        }
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string url)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.TryAddWithoutValidation("User-Agent", DefaultUserAgent);
        req.Headers.TryAddWithoutValidation("Referer", "https://www.bilibili.com/");
        var cookie = CookieHeader;
        if (!string.IsNullOrWhiteSpace(cookie))
        {
            req.Headers.TryAddWithoutValidation("Cookie", cookie);
        }
        return req;
    }

    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct = default)
    {
        await EnsureAnonBuvidAsync(ct);
        using var req = CreateRequest(HttpMethod.Get, url);
        using var resp = await _http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        var stream = await resp.Content.ReadAsStreamAsync(ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    public async Task<UserProfile> GetNavUserInfoAsync(CancellationToken ct = default)
    {
        using var doc = await GetJsonAsync("https://api.bilibili.com/x/web-interface/nav", ct);
        var root = doc.RootElement;
        var profile = new UserProfile();

        if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
        {
            ExtractWbiKeyFromNavData(data);

            if (data.TryGetProperty("isLogin", out var isLoginProp) && isLoginProp.GetBoolean())
            {
                profile.IsLoggedIn = true;
                profile.Mid = data.TryGetProperty("mid", out var midProp) ? midProp.GetInt64() : 0;
                profile.Name = data.TryGetProperty("uname", out var nameProp) ? (nameProp.GetString() ?? "") : "";
                profile.AvatarUrl = NormalizeImageUrl(
                    data.TryGetProperty("face", out var faceProp) ? (faceProp.GetString() ?? "") : "");
            }
        }

        return profile;
    }

    private void ExtractWbiKeyFromNavData(JsonElement data)
    {
        if (!data.TryGetProperty("wbi_img", out var wbiImg) || wbiImg.ValueKind != JsonValueKind.Object)
            return;

        var imgUrl = wbiImg.TryGetProperty("img_url", out var iu) ? iu.GetString() ?? "" : "";
        var subUrl = wbiImg.TryGetProperty("sub_url", out var su) ? su.GetString() ?? "" : "";
        if (string.IsNullOrEmpty(imgUrl) || string.IsNullOrEmpty(subUrl))
            return;

        var imgKey = ExtractKeyFromUrl(imgUrl);
        var subKey = ExtractKeyFromUrl(subUrl);
        var raw = imgKey + subKey;
        if (raw.Length < 64)
            return;

        var sb = new StringBuilder(32);
        for (int i = 0; i < 32; i++)
        {
            var idx = MixinKeyEncTab[i];
            if (idx < raw.Length)
                sb.Append(raw[idx]);
        }

        _wbiMixinKey = sb.ToString();
        _wbiFetchedAt = DateTime.UtcNow;
    }

    private static string ExtractKeyFromUrl(string url)
    {
        var lastSlash = url.LastIndexOf('/');
        var file = lastSlash >= 0 ? url[(lastSlash + 1)..] : url;
        var dot = file.IndexOf('.');
        return dot >= 0 ? file[..dot] : file;
    }

    private async Task EnsureWbiKeyAsync(CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(_wbiMixinKey) && (DateTime.UtcNow - _wbiFetchedAt).TotalHours < 8)
            return;

        try
        {
            await GetNavUserInfoAsync(ct);
        }
        catch { }
    }

    private string SignWbiQuery(Dictionary<string, string> parameters)
    {
        var dict = new SortedDictionary<string, string>(parameters, StringComparer.Ordinal)
        {
            ["wts"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString()
        };

        var queryBuilder = new StringBuilder();
        foreach (var kv in dict)
        {
            if (queryBuilder.Length > 0) queryBuilder.Append('&');
            var cleanVal = Regex.Replace(kv.Value, @"[!'()*]", "");
            queryBuilder.Append(Uri.EscapeDataString(kv.Key));
            queryBuilder.Append('=');
            queryBuilder.Append(Uri.EscapeDataString(cleanVal));
        }

        var query = queryBuilder.ToString();
        var md5Input = Encoding.UTF8.GetBytes(query + _wbiMixinKey);
        var hash = MD5.HashData(md5Input);
        var wRid = Convert.ToHexString(hash).ToLowerInvariant();
        return $"{query}&w_rid={wRid}";
    }

    public async Task<QrCodeSession> GenerateQrCodeAsync(CancellationToken ct = default)
    {
        using var doc = await GetJsonAsync("https://passport.bilibili.com/x/passport-login/web/qrcode/generate", ct);
        var data = doc.RootElement.GetProperty("data");
        return new QrCodeSession
        {
            Url = data.GetProperty("url").GetString() ?? "",
            QrCodeKey = data.GetProperty("qrcode_key").GetString() ?? ""
        };
    }

    public async Task<QrPollResult> PollQrCodeAsync(string qrcodeKey, CancellationToken ct = default)
    {
        var url = $"https://passport.bilibili.com/x/passport-login/web/qrcode/poll?qrcode_key={Uri.EscapeDataString(qrcodeKey)}";
        using var req = CreateRequest(HttpMethod.Get, url);
        using var resp = await _http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();

        var body = await resp.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(body);
        var data = doc.RootElement.GetProperty("data");
        var code = data.GetProperty("code").GetInt32();
        var msg = data.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";

        if (code == 86101)
            return new QrPollResult { Status = QrPollStatus.Waiting, Message = "请使用 B 站 App 扫码" };
        if (code == 86090)
            return new QrPollResult { Status = QrPollStatus.Scanned, Message = "已扫码，请在手机上确认登录" };
        if (code == 86038)
            return new QrPollResult { Status = QrPollStatus.Expired, Message = "二维码已过期，请刷新" };

        if (code == 0)
        {
            var cookies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (resp.Headers.TryGetValues("Set-Cookie", out var setCookies))
            {
                foreach (var sc in setCookies)
                {
                    var firstPart = sc.Split(';')[0];
                    var eq = firstPart.IndexOf('=');
                    if (eq > 0)
                    {
                        var k = firstPart[..eq].Trim();
                        var v = firstPart[(eq + 1)..].Trim();
                        cookies[k] = v;
                    }
                }
            }

            if (data.TryGetProperty("url", out var callbackUrlProp))
            {
                var cbUrl = callbackUrlProp.GetString() ?? "";
                if (Uri.TryCreate(cbUrl, UriKind.Absolute, out var uri))
                {
                    var query = uri.Query.TrimStart('?');
                    foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var eq = pair.IndexOf('=');
                        if (eq > 0)
                        {
                            var k = Uri.UnescapeDataString(pair[..eq]);
                            var v = Uri.UnescapeDataString(pair[(eq + 1)..]);
                            if (k is "SESSDATA" or "bili_jct" or "DedeUserID" or "DedeUserID__ckMd5")
                                cookies.TryAdd(k, v);
                        }
                    }
                }
            }

            var cookieHeader = string.Join("; ", cookies.Select(kv => $"{kv.Key}={kv.Value}"));
            return new QrPollResult
            {
                Status = QrPollStatus.Success,
                Message = "登录成功",
                CookieHeader = cookieHeader,
                SessData = cookies.GetValueOrDefault("SESSDATA", ""),
                BiliJct = cookies.GetValueOrDefault("bili_jct", ""),
                DedeUserId = cookies.GetValueOrDefault("DedeUserID", "")
            };
        }

        return new QrPollResult { Status = QrPollStatus.Error, Message = string.IsNullOrEmpty(msg) ? $"状态码 {code}" : msg };
    }

    /// <summary>
    /// Universal input parser: supports b23.tv short links, favorites (fid/media_id/ml/numeric),
    /// UP seasons/collections, UP series, and single/multi-P video BV links.
    /// </summary>
    public async Task<PlaylistSource?> ParseInputAsync(string rawInput, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawInput)) return null;
        var text = rawInput.Trim();

        // Expand b23.tv short link if present (common when copying from mobile app)
        var shortMatch = Regex.Match(text, @"https?://b23\.tv/[0-9A-Za-z]+", RegexOptions.IgnoreCase);
        if (shortMatch.Success)
        {
            var expanded = await ResolveShortUrlAsync(shortMatch.Value, ct);
            if (!string.IsNullOrWhiteSpace(expanded))
                text = expanded;
        }

        // Extract space mid if present in URL (e.g. space.bilibili.com/12345/...)
        long spaceMid = 0;
        var midMatch = Regex.Match(text, @"space\.bilibili\.com/(\d+)", RegexOptions.IgnoreCase);
        if (midMatch.Success)
            long.TryParse(midMatch.Groups[1].Value, out spaceMid);

        // 1. Season / Collection URLs:
        //    - space.bilibili.com/{mid}/lists/{sid}?type=season
        //    - space.bilibili.com/{mid}/channel/collectiondetail?sid={sid}
        //    - ...season_id={sid}
        var m = Regex.Match(text, @"/lists/(\d+)[^\s]*[?&]type=season", RegexOptions.IgnoreCase);
        if (m.Success && long.TryParse(m.Groups[1].Value, out var listSeasonId))
            return new PlaylistSource { Type = PlaylistSourceType.Season, Id = listSeasonId, Mid = spaceMid };

        m = Regex.Match(text, @"collectiondetail[^\s]*[?&]sid=(\d+)", RegexOptions.IgnoreCase);
        if (m.Success && long.TryParse(m.Groups[1].Value, out var colSid))
            return new PlaylistSource { Type = PlaylistSourceType.Season, Id = colSid, Mid = spaceMid };

        m = Regex.Match(text, @"[?&]season_id=(\d+)", RegexOptions.IgnoreCase);
        if (m.Success && long.TryParse(m.Groups[1].Value, out var qSeasonId))
            return new PlaylistSource { Type = PlaylistSourceType.Season, Id = qSeasonId, Mid = spaceMid };

        // 2. Series URLs:
        //    - space.bilibili.com/{mid}/lists/{sid}?type=series
        //    - space.bilibili.com/{mid}/channel/seriesdetail?sid={sid}
        //    - ...series_id={sid}
        m = Regex.Match(text, @"/lists/(\d+)[^\s]*[?&]type=series", RegexOptions.IgnoreCase);
        if (m.Success && long.TryParse(m.Groups[1].Value, out var listSeriesId))
            return new PlaylistSource { Type = PlaylistSourceType.Series, Id = listSeriesId, Mid = spaceMid };

        m = Regex.Match(text, @"seriesdetail[^\s]*[?&]sid=(\d+)", RegexOptions.IgnoreCase);
        if (m.Success && long.TryParse(m.Groups[1].Value, out var serSid))
            return new PlaylistSource { Type = PlaylistSourceType.Series, Id = serSid, Mid = spaceMid };

        m = Regex.Match(text, @"[?&]series_id=(\d+)", RegexOptions.IgnoreCase);
        if (m.Success && long.TryParse(m.Groups[1].Value, out var qSeriesId))
            return new PlaylistSource { Type = PlaylistSourceType.Series, Id = qSeriesId, Mid = spaceMid };

        // Default /lists/{id} without explicit type= defaults to season on Bilibili
        m = Regex.Match(text, @"/lists/(\d+)", RegexOptions.IgnoreCase);
        if (m.Success && long.TryParse(m.Groups[1].Value, out var defaultListId))
            return new PlaylistSource { Type = PlaylistSourceType.Season, Id = defaultListId, Mid = spaceMid };

        // 3. Favorite folder URLs: fid=, media_id=, /ml12345
        m = Regex.Match(text, @"(?:fid|media_id)=(\d+)", RegexOptions.IgnoreCase);
        if (m.Success && long.TryParse(m.Groups[1].Value, out var qFavId))
            return new PlaylistSource { Type = PlaylistSourceType.Favorite, Id = qFavId, Mid = spaceMid };

        m = Regex.Match(text, @"/ml(\d+)", RegexOptions.IgnoreCase);
        if (m.Success && long.TryParse(m.Groups[1].Value, out var mlFavId))
            return new PlaylistSource { Type = PlaylistSourceType.Favorite, Id = mlFavId, Mid = spaceMid };

        // 4. Video / Multi-P / Video-in-Season BV link or bare BV id
        m = Regex.Match(text, @"\b(BV[0-9A-Za-z]{10})\b");
        if (m.Success)
        {
            int? startPage = null;
            var pMatch = Regex.Match(text, @"[?&]p=(\d+)", RegexOptions.IgnoreCase);
            if (pMatch.Success && int.TryParse(pMatch.Groups[1].Value, out var pNum) && pNum > 0)
                startPage = pNum;

            return new PlaylistSource
            {
                Type = PlaylistSourceType.Video,
                Bvid = m.Groups[1].Value,
                StartPage = startPage
            };
        }

        // 5. Bare numeric ID -> Favorite folder ID
        if (long.TryParse(text, out var directId) && directId > 0)
            return new PlaylistSource { Type = PlaylistSourceType.Favorite, Id = directId };

        return null;
    }

    private async Task<string?> ResolveShortUrlAsync(string shortUrl, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, shortUrl);
            req.Headers.TryAddWithoutValidation("User-Agent", DefaultUserAgent);
            using var resp = await _noRedirectHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (resp.Headers.Location != null)
            {
                return resp.Headers.Location.IsAbsoluteUri
                    ? resp.Headers.Location.AbsoluteUri
                    : new Uri(new Uri(shortUrl), resp.Headers.Location).AbsoluteUri;
            }
        }
        catch { }
        return null;
    }

    public async Task<List<FavFolder>> GetUserFavFoldersAsync(long mid, CancellationToken ct = default)
    {
        var result = new List<FavFolder>();
        var seen = new HashSet<string>();

        // 1. Created favorite folders
        try
        {
            using var doc = await GetJsonAsync(
                $"https://api.bilibili.com/x/v3/fav/folder/created/list-all?up_mid={mid}", ct);
            if (doc.RootElement.TryGetProperty("data", out var data) &&
                data.ValueKind == JsonValueKind.Object &&
                data.TryGetProperty("list", out var list) &&
                list.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in list.EnumerateArray())
                {
                    var id = item.GetProperty("id").GetInt64();
                    var key = $"fav:{id}";
                    if (seen.Add(key))
                    {
                        result.Add(new FavFolder
                        {
                            Id = id,
                            Mid = mid,
                            SourceType = PlaylistSourceType.Favorite,
                            Title = item.GetProperty("title").GetString() ?? "未命名收藏夹",
                            MediaCount = item.TryGetProperty("media_count", out var mc) ? mc.GetInt32() : 0,
                            IsCollected = false
                        });
                    }
                }
            }
        }
        catch { }

        // 2. Collected / subscribed favorite folders (type 11) AND subscribed seasons/collections (type 21)
        try
        {
            using var doc = await GetJsonAsync(
                $"https://api.bilibili.com/x/v3/fav/folder/collected/list?up_mid={mid}&pn=1&ps=50&platform=web", ct);
            if (doc.RootElement.TryGetProperty("data", out var data) &&
                data.ValueKind == JsonValueKind.Object &&
                data.TryGetProperty("list", out var list) &&
                list.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in list.EnumerateArray())
                {
                    var type = item.TryGetProperty("type", out var tp) ? tp.GetInt32() : 11;
                    if (type != 11 && type != 21) continue;

                    var id = item.GetProperty("id").GetInt64();
                    var sourceType = type == 21 ? PlaylistSourceType.Season : PlaylistSourceType.Favorite;
                    var key = $"{sourceType}:{id}";

                    long upperMid = 0;
                    if (item.TryGetProperty("upper", out var up) && up.ValueKind == JsonValueKind.Object &&
                        up.TryGetProperty("mid", out var uMid))
                    {
                        upperMid = uMid.GetInt64();
                    }

                    if (seen.Add(key))
                    {
                        var rawTitle = item.GetProperty("title").GetString() ?? (type == 21 ? "订阅合集" : "订阅收藏夹");
                        result.Add(new FavFolder
                        {
                            Id = id,
                            Mid = upperMid,
                            SourceType = sourceType,
                            Title = rawTitle + (type == 21 ? " (合集)" : " (订阅)"),
                            MediaCount = item.TryGetProperty("media_count", out var mc) ? mc.GetInt32() : 0,
                            IsCollected = true
                        });
                    }
                }
            }
        }
        catch { }

        return result;
    }

    public Task<PlaylistLoadResult> LoadPlaylistAsync(PlaylistSource source, CancellationToken ct = default)
    {
        return source.Type switch
        {
            PlaylistSourceType.Favorite => LoadFavoriteAsync(source.Id, ct: ct),
            PlaylistSourceType.Season => LoadSeasonAsync(source.Id, source.Mid, ct: ct),
            PlaylistSourceType.Series => LoadSeriesAsync(source.Id, source.Mid, ct: ct),
            PlaylistSourceType.Video => LoadVideoOrMultiPAsync(source.Bvid, source.StartPage, ct: ct),
            _ => throw new InvalidOperationException("不支持的播放源类型")
        };
    }

    private async Task<PlaylistLoadResult> LoadFavoriteAsync(long mediaId, int maxPages = 20, CancellationToken ct = default)
    {
        var tracks = new List<TrackItem>();
        var folderTitle = $"收藏夹 {mediaId}";

        for (int pn = 1; pn <= maxPages; pn++)
        {
            var url = $"https://api.bilibili.com/x/v3/fav/resource/list?media_id={mediaId}&pn={pn}&ps=20&platform=web";
            using var doc = await GetJsonAsync(url, ct);
            var root = doc.RootElement;
            var code = root.TryGetProperty("code", out var c) ? c.GetInt32() : -1;
            if (code != 0)
            {
                var msg = root.TryGetProperty("message", out var m) ? m.GetString() : "无法访问该收藏夹";
                throw new InvalidOperationException(
                    code == -403 ? "该收藏夹为私密收藏夹，请先扫码登录" : $"获取收藏夹失败：{msg} ({code})");
            }

            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
                break;

            if (pn == 1 && data.TryGetProperty("info", out var info) && info.ValueKind == JsonValueKind.Object)
            {
                if (info.TryGetProperty("title", out var tProp) && !string.IsNullOrWhiteSpace(tProp.GetString()))
                    folderTitle = tProp.GetString()!;
            }

            if (!data.TryGetProperty("medias", out var medias) || medias.ValueKind != JsonValueKind.Array)
                break;

            AppendMediaItems(medias, tracks);

            var hasMore = data.TryGetProperty("has_more", out var hm) && hm.GetBoolean();
            if (!hasMore)
                break;
        }

        return new PlaylistLoadResult { Title = folderTitle, Tracks = tracks };
    }

    private async Task<PlaylistLoadResult> LoadSeasonAsync(long seasonId, long mid, int maxPages = 15, CancellationToken ct = default)
    {
        // Primary: x/space/fav/season/list (works even without mid, includes first_cid and upper name)
        try
        {
            var tracks = new List<TrackItem>();
            var title = $"合集 {seasonId}";
            for (int pn = 1; pn <= maxPages; pn++)
            {
                var url = $"https://api.bilibili.com/x/space/fav/season/list?season_id={seasonId}&pn={pn}&ps=20";
                using var doc = await GetJsonAsync(url, ct);
                var root = doc.RootElement;
                if (!root.TryGetProperty("code", out var c) || c.GetInt32() != 0)
                    break;

                if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
                    break;

                if (pn == 1 && data.TryGetProperty("info", out var info) && info.ValueKind == JsonValueKind.Object &&
                    info.TryGetProperty("title", out var tp) && !string.IsNullOrWhiteSpace(tp.GetString()))
                {
                    title = tp.GetString()!;
                }

                if (!data.TryGetProperty("medias", out var medias) || medias.ValueKind != JsonValueKind.Array)
                    break;

                int before = tracks.Count;
                AppendMediaItems(medias, tracks);
                if (medias.GetArrayLength() < 20 || tracks.Count == before)
                    break;
            }

            if (tracks.Count > 0)
                return new PlaylistLoadResult { Title = title, Tracks = tracks };
        }
        catch { }

        // Fallback: polymer/web-space/seasons_archives_list
        var fallbackTracks = new List<TrackItem>();
        var fallbackTitle = $"合集 {seasonId}";
        for (int pn = 1; pn <= maxPages; pn++)
        {
            var url = $"https://api.bilibili.com/x/polymer/web-space/seasons_archives_list?mid={mid}&season_id={seasonId}&sort_reverse=false&page_num={pn}&page_size=30";
            using var doc = await GetJsonAsync(url, ct);
            var root = doc.RootElement;
            var code = root.TryGetProperty("code", out var c) ? c.GetInt32() : -1;
            if (code != 0)
            {
                var msg = root.TryGetProperty("message", out var m) ? m.GetString() : "无法访问该合集";
                throw new InvalidOperationException($"获取合集失败：{msg} ({code})");
            }

            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
                break;

            if (pn == 1 && data.TryGetProperty("meta", out var meta) && meta.ValueKind == JsonValueKind.Object &&
                meta.TryGetProperty("name", out var np) && !string.IsNullOrWhiteSpace(np.GetString()))
            {
                fallbackTitle = np.GetString()!;
            }

            if (!data.TryGetProperty("archives", out var archives) || archives.ValueKind != JsonValueKind.Array)
                break;

            AppendArchiveItems(archives, fallbackTracks, defaultAuthor: "");
            if (archives.GetArrayLength() < 30)
                break;
        }

        return new PlaylistLoadResult { Title = fallbackTitle, Tracks = fallbackTracks };
    }

    private async Task<PlaylistLoadResult> LoadSeriesAsync(long seriesId, long mid, int maxPages = 15, CancellationToken ct = default)
    {
        var title = $"系列 {seriesId}";
        try
        {
            using var metaDoc = await GetJsonAsync($"https://api.bilibili.com/x/series/series?series_id={seriesId}", ct);
            if (metaDoc.RootElement.TryGetProperty("data", out var d) &&
                d.TryGetProperty("meta", out var meta) &&
                meta.TryGetProperty("name", out var np) && !string.IsNullOrWhiteSpace(np.GetString()))
            {
                title = np.GetString()!;
                if (mid == 0 && meta.TryGetProperty("mid", out var mp))
                    mid = mp.GetInt64();
            }
        }
        catch { }

        if (mid <= 0)
            throw new InvalidOperationException("系列链接缺少 UP 主 UID，请粘贴完整链接");

        var tracks = new List<TrackItem>();
        for (int pn = 1; pn <= maxPages; pn++)
        {
            var url = $"https://api.bilibili.com/x/series/archives?mid={mid}&series_id={seriesId}&only_normal=true&sort=desc&pn={pn}&ps=30";
            using var doc = await GetJsonAsync(url, ct);
            var root = doc.RootElement;
            var code = root.TryGetProperty("code", out var c) ? c.GetInt32() : -1;
            if (code != 0)
            {
                var msg = root.TryGetProperty("message", out var m) ? m.GetString() : "无法访问该系列";
                throw new InvalidOperationException($"获取系列失败：{msg} ({code})");
            }

            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
                !data.TryGetProperty("archives", out var archives) || archives.ValueKind != JsonValueKind.Array)
                break;

            AppendArchiveItems(archives, tracks, defaultAuthor: "");
            if (archives.GetArrayLength() < 30)
                break;
        }

        return new PlaylistLoadResult { Title = title, Tracks = tracks };
    }

    private static string GetSafeString(JsonElement obj, string prop, string fallback = "")
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String)
            return el.GetString() ?? fallback;
        return fallback;
    }

    private static long GetSafeInt64(JsonElement obj, string prop, long fallback = 0)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(prop, out var el)) return fallback;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var v)) return v;
        if (el.ValueKind == JsonValueKind.String && long.TryParse(el.GetString(), out var vs)) return vs;
        return fallback;
    }

    private static int GetSafeInt32(JsonElement obj, string prop, int fallback = 0)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(prop, out var el)) return fallback;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var v)) return v;
        if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), out var vs)) return vs;
        return fallback;
    }

    private async Task<PlaylistLoadResult> LoadVideoOrMultiPAsync(string bvid, int? startPage, CancellationToken ct = default)
    {
        using var doc = await GetJsonAsync($"https://api.bilibili.com/x/web-interface/view?bvid={Uri.EscapeDataString(bvid)}", ct);
        var root = doc.RootElement;
        var code = GetSafeInt32(root, "code", -1);
        if (code != 0)
        {
            var msg = GetSafeString(root, "message", "视频不存在或无法访问");
            throw new InvalidOperationException($"获取视频失败：{msg} ({code})");
        }

        var data = root.GetProperty("data");
        var videoTitle = GetSafeString(data, "title", bvid);
        var aid = GetSafeInt64(data, "aid");
        var realBvid = GetSafeString(data, "bvid", bvid);
        var cover = NormalizeImageUrl(GetSafeString(data, "pic"));
        var author = "";
        if (data.TryGetProperty("owner", out var owner) && owner.ValueKind == JsonValueKind.Object)
            author = GetSafeString(owner, "name");

        // Case 1: Multi-P video -> split every page into a playable track with its exact CID
        if (data.TryGetProperty("pages", out var pages) && pages.ValueKind == JsonValueKind.Array && pages.GetArrayLength() > 1)
        {
            var tracks = new List<TrackItem>();
            foreach (var pg in pages.EnumerateArray())
            {
                var pNum = GetSafeInt32(pg, "page", tracks.Count + 1);
                var partName = GetSafeString(pg, "part");
                var cid = GetSafeInt64(pg, "cid");
                var dur = GetSafeInt32(pg, "duration");

                var label = string.IsNullOrWhiteSpace(partName) ? $"P{pNum} {videoTitle}" : $"P{pNum} {partName}";
                tracks.Add(new TrackItem
                {
                    Bvid = realBvid,
                    Aid = aid,
                    Cid = cid,
                    Title = label,
                    Author = author,
                    CoverUrl = cover,
                    DurationSeconds = dur
                });
            }

            var startIdx = startPage.HasValue ? Math.Clamp(startPage.Value - 1, 0, tracks.Count - 1) : 0;
            return new PlaylistLoadResult
            {
                Title = videoTitle,
                Tracks = tracks,
                PreferredStartIndex = startIdx
            };
        }

        // Case 2: Single-P video that belongs to a ugc_season (video collection) -> expand the whole collection!
        if (data.TryGetProperty("ugc_season", out var season) && season.ValueKind == JsonValueKind.Object &&
            season.TryGetProperty("sections", out var sections) && sections.ValueKind == JsonValueKind.Array)
        {
            var seasonTitle = GetSafeString(season, "title");
            if (string.IsNullOrWhiteSpace(seasonTitle)) seasonTitle = videoTitle;

            var tracks = new List<TrackItem>();
            foreach (var sec in sections.EnumerateArray())
            {
                if (sec.ValueKind != JsonValueKind.Object ||
                    !sec.TryGetProperty("episodes", out var eps) || eps.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (var ep in eps.EnumerateArray())
                {
                    if (ep.ValueKind != JsonValueKind.Object) continue;
                    var epBvid = GetSafeString(ep, "bvid");
                    if (string.IsNullOrWhiteSpace(epBvid)) continue;

                    var epAid = GetSafeInt64(ep, "aid");
                    var epCid = GetSafeInt64(ep, "cid");
                    var epTitle = GetSafeString(ep, "title");
                    var epCover = cover;
                    var epAuthor = author;
                    var epDur = 0;

                    if (ep.TryGetProperty("arc", out var arc) && arc.ValueKind == JsonValueKind.Object)
                    {
                        if (string.IsNullOrWhiteSpace(epTitle))
                            epTitle = GetSafeString(arc, "title");
                        var arcPic = GetSafeString(arc, "pic");
                        if (!string.IsNullOrWhiteSpace(arcPic))
                            epCover = NormalizeImageUrl(arcPic);
                        epDur = GetSafeInt32(arc, "duration");
                        if (arc.TryGetProperty("author", out var aa) && aa.ValueKind == JsonValueKind.Object)
                        {
                            var aan = GetSafeString(aa, "name");
                            if (!string.IsNullOrWhiteSpace(aan)) epAuthor = aan;
                        }
                    }

                    tracks.Add(new TrackItem
                    {
                        Bvid = epBvid,
                        Aid = epAid,
                        Cid = epCid,
                        Title = string.IsNullOrWhiteSpace(epTitle) ? epBvid : epTitle,
                        Author = epAuthor,
                        CoverUrl = epCover,
                        DurationSeconds = epDur
                    });
                }
            }

            if (tracks.Count > 1)
            {
                var idx = tracks.FindIndex(x => x.Bvid.Equals(realBvid, StringComparison.OrdinalIgnoreCase));
                return new PlaylistLoadResult
                {
                    Title = seasonTitle,
                    Tracks = tracks,
                    PreferredStartIndex = idx >= 0 ? idx : 0
                };
            }
        }

        // Case 3: Plain single video
        var singleCid = GetSafeInt64(data, "cid");
        var singleDur = GetSafeInt32(data, "duration");
        return new PlaylistLoadResult
        {
            Title = "单曲",
            Tracks =
            [
                new TrackItem
                {
                    Bvid = realBvid,
                    Aid = aid,
                    Cid = singleCid,
                    Title = videoTitle,
                    Author = author,
                    CoverUrl = cover,
                    DurationSeconds = singleDur
                }
            ]
        };
    }

    private static void AppendMediaItems(JsonElement medias, List<TrackItem> tracks)
    {
        foreach (var item in medias.EnumerateArray())
        {
            var attr = item.TryGetProperty("attr", out var a) ? a.GetInt32() : 0;
            var title = item.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
            var bvid = item.TryGetProperty("bvid", out var bv) ? bv.GetString() ?? "" : "";

            if (attr == 9 || string.IsNullOrWhiteSpace(bvid) || title == "已失效视频")
                continue;

            var author = "";
            if (item.TryGetProperty("upper", out var up) && up.ValueKind == JsonValueKind.Object &&
                up.TryGetProperty("name", out var upName))
            {
                author = upName.GetString() ?? "";
            }

            long cid = 0;
            if (item.TryGetProperty("ugc", out var ugc) && ugc.ValueKind == JsonValueKind.Object &&
                ugc.TryGetProperty("first_cid", out var fcid))
            {
                cid = fcid.GetInt64();
            }

            tracks.Add(new TrackItem
            {
                Bvid = bvid,
                Aid = item.TryGetProperty("id", out var aid) ? aid.GetInt64() : 0,
                Cid = cid,
                Title = title,
                Author = author,
                CoverUrl = NormalizeImageUrl(item.TryGetProperty("cover", out var cov) ? cov.GetString() ?? "" : ""),
                DurationSeconds = item.TryGetProperty("duration", out var dur) ? dur.GetInt32() : 0
            });
        }
    }

    private static void AppendArchiveItems(JsonElement archives, List<TrackItem> tracks, string defaultAuthor)
    {
        foreach (var item in archives.EnumerateArray())
        {
            var bvid = item.TryGetProperty("bvid", out var bv) ? bv.GetString() ?? "" : "";
            var title = item.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
            if (string.IsNullOrWhiteSpace(bvid) || title == "已失效视频")
                continue;

            tracks.Add(new TrackItem
            {
                Bvid = bvid,
                Aid = item.TryGetProperty("aid", out var aid) ? aid.GetInt64() : 0,
                Cid = 0, // Fetched on demand before playing
                Title = title,
                Author = defaultAuthor,
                CoverUrl = NormalizeImageUrl(item.TryGetProperty("pic", out var pic) ? pic.GetString() ?? "" : ""),
                DurationSeconds = item.TryGetProperty("duration", out var dur) ? dur.GetInt32() : 0
            });
        }
    }

    private static readonly string[] MusicCategoryKeywords =
    [
        "音乐", "翻唱", "演奏", "MV", "VOCALOID", "电音", "音乐现场", "音频", "乐评盘点"
    ];

    private static readonly string[] PositiveMusicKeywords =
    [
        "纯音乐", "原曲", "原版", "无损", "hi-res", "hires", "flac", "ost", "bgm",
        "官方", "mv", "钢琴", "完整版", "歌词", "live", "主题曲", "片尾曲", "片头曲", "插曲", "伴奏"
    ];

    private static readonly string[] NonMusicPenaltyKeywords =
    [
        "解说", "拆解", "乐评", "reaction", "反应", "盘点", "教学", "教程", "鬼畜", "恶搞",
        "整活", "过审", "无码", "杂谈", "评测", "开箱", "吐槽", "科普", "配音", "广告", "切片", "科普"
    ];

    private static readonly string[] LongPlaylistIntentKeywords =
    [
        "歌单", "合集", "循环", "小时", "作业用", "学习", "助眠", "放松", "背景音", "bgm合集"
    ];

    public async Task<List<TrackItem>> SearchVideosAsync(
        string keyword, int limit = 10, bool musicOnly = false, bool smartRank = true, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(keyword))
            return [];

        limit = Math.Clamp(limit, 1, 20);
        int fetchSize = smartRank ? Math.Max(limit, 15) : limit;
        fetchSize = Math.Clamp(fetchSize, 1, 20);

        await EnsureWbiKeyAsync(ct);

        var param = new Dictionary<string, string>
        {
            ["search_type"] = "video",
            ["keyword"] = keyword.Trim(),
            ["page"] = "1",
            ["page_size"] = fetchSize.ToString()
        };
        if (musicOnly)
            param["tids"] = "3";

        List<TrackItem>? parsed = null;
        JsonDocument? doc = null;
        try
        {
            var url = !string.IsNullOrEmpty(_wbiMixinKey)
                ? $"https://api.bilibili.com/x/web-interface/wbi/search/type?{SignWbiQuery(param)}"
                : $"https://api.bilibili.com/x/web-interface/search/type?search_type=video&keyword={Uri.EscapeDataString(keyword.Trim())}&page=1&page_size={fetchSize}{(musicOnly ? "&tids=3" : "")}";
            doc = await GetJsonAsync(url, ct);
            parsed = ParseSearchResults(doc.RootElement, fetchSize);
        }
        catch { }
        finally
        {
            doc?.Dispose();
        }

        if (parsed == null || parsed.Count == 0)
        {
            using var fallbackDoc = await GetJsonAsync(
                $"https://api.bilibili.com/x/web-interface/search/type?search_type=video&keyword={Uri.EscapeDataString(keyword.Trim())}&page=1&page_size={fetchSize}{(musicOnly ? "&tids=3" : "")}",
                ct);
            parsed = ParseSearchResults(fallbackDoc.RootElement, fetchSize);
        }

        if (!smartRank || parsed.Count <= 1)
            return parsed.Take(limit).ToList();

        return RankTracksForMusic(parsed, keyword).Take(limit).ToList();
    }

    private static List<TrackItem> RankTracksForMusic(List<TrackItem> tracks, string query)
    {
        var qLower = query.ToLowerInvariant();
        bool wantsLong = LongPlaylistIntentKeywords.Any(k => qLower.Contains(k, StringComparison.OrdinalIgnoreCase));

        return tracks
            .Select((track, originalIndex) => (track, score: ScoreTrackForMusic(track, qLower, wantsLong, originalIndex)))
            .OrderByDescending(x => x.score)
            .Select(x => x.track)
            .ToList();
    }

    private static double ScoreTrackForMusic(TrackItem track, string queryLower, bool wantsLong, int originalIndex)
    {
        double score = Math.Max(0, 12.0 - originalIndex * 0.8); // Mild preference for Bilibili's relevance order
        var titleLower = track.Title.ToLowerInvariant();
        var typeName = track.TypeName ?? "";

        // 1. Music category boost (exclude "乐评盘点" which is talk/commentary)
        if (!string.IsNullOrEmpty(typeName))
        {
            if (typeName.Contains("乐评") || typeName.Contains("鬼畜") || typeName.Contains("搞笑"))
                score -= 35;
            else if (MusicCategoryKeywords.Any(k => typeName.Contains(k, StringComparison.OrdinalIgnoreCase)))
                score += 28;
        }

        // 2. Positive music title keywords
        int posHits = 0;
        foreach (var kw in PositiveMusicKeywords)
        {
            if (titleLower.Contains(kw))
            {
                posHits++;
                if (posHits >= 3) break;
            }
        }
        score += posHits * 10;

        // 3. Strong penalty for commentary / tutorial / parody / non-listening videos
        //    (unless the user explicitly searched for that word)
        foreach (var bad in NonMusicPenaltyKeywords)
        {
            if (titleLower.Contains(bad) && !queryLower.Contains(bad))
                score -= 48;
        }

        // 4. Duration heuristics
        if (track.DurationSeconds > 0)
        {
            if (wantsLong)
            {
                if (track.DurationSeconds >= 600) score += 16;
                else if (track.DurationSeconds < 120) score -= 10;
            }
            else
            {
                if (track.DurationSeconds is >= 90 and <= 480) score += 14;
                else if (track.DurationSeconds < 45) score -= 24;
                else if (track.DurationSeconds > 1800) score -= 8;
            }
        }

        // 5. Popularity log boost (favors canonical uploads over tiny reuploads)
        if (track.PlayCount > 0)
            score += Math.Log10(track.PlayCount + 1) * 3.5;

        return score;
    }

    private static List<TrackItem> ParseSearchResults(JsonElement root, int limit)
    {
        var tracks = new List<TrackItem>();
        if (!root.TryGetProperty("code", out var c) || c.GetInt32() != 0)
            return tracks;
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            return tracks;
        if (!data.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Array)
            return tracks;

        foreach (var item in result.EnumerateArray())
        {
            if (tracks.Count >= limit) break;
            var bvid = item.TryGetProperty("bvid", out var bv) ? bv.GetString() ?? "" : "";
            if (string.IsNullOrWhiteSpace(bvid)) continue;

            var rawTitle = item.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
            var cleanTitle = WebUtility.HtmlDecode(Regex.Replace(rawTitle, "<[^>]+>", "")).Trim();
            var author = item.TryGetProperty("author", out var au) ? au.GetString() ?? "" : "";
            var pic = NormalizeImageUrl(item.TryGetProperty("pic", out var p) ? p.GetString() ?? "" : "");
            var aid = item.TryGetProperty("aid", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetInt64() : 0;
            var typeName = item.TryGetProperty("typename", out var tn) ? tn.GetString() ?? "" : "";

            long playCount = 0;
            if (item.TryGetProperty("play", out var playProp))
            {
                if (playProp.ValueKind == JsonValueKind.Number)
                    playCount = playProp.GetInt64();
                else if (playProp.ValueKind == JsonValueKind.String)
                    long.TryParse(playProp.GetString(), out playCount);
            }

            int durationSeconds = 0;
            if (item.TryGetProperty("duration", out var durProp))
            {
                if (durProp.ValueKind == JsonValueKind.Number)
                    durationSeconds = durProp.GetInt32();
                else if (durProp.ValueKind == JsonValueKind.String)
                    durationSeconds = ParseDurationText(durProp.GetString() ?? "");
            }

            tracks.Add(new TrackItem
            {
                Bvid = bvid,
                Aid = aid,
                Cid = 0,
                Title = string.IsNullOrWhiteSpace(cleanTitle) ? bvid : cleanTitle,
                Author = author,
                CoverUrl = pic,
                DurationSeconds = durationSeconds,
                PlayCount = playCount,
                TypeName = typeName
            });
        }

        return tracks;
    }

    private static int ParseDurationText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        var parts = text.Trim().Split(':');
        int total = 0;
        foreach (var p in parts)
        {
            if (!int.TryParse(p, out var val)) return 0;
            total = total * 60 + val;
        }
        return total;
    }

    public async Task<List<string>> GetAudioStreamUrlsAsync(TrackItem track, CancellationToken ct = default)
    {
        if (track.Cid <= 0)
        {
            track.Cid = await GetFirstCidAsync(track.Bvid, ct);
        }

        await EnsureWbiKeyAsync(ct);

        JsonDocument? doc = null;
        try
        {
            var param = new Dictionary<string, string>
            {
                ["bvid"] = track.Bvid,
                ["cid"] = track.Cid.ToString(),
                ["fnval"] = "16",
                ["fnver"] = "0",
                ["fourk"] = "1"
            };

            string url;
            if (!string.IsNullOrEmpty(_wbiMixinKey))
            {
                var signed = SignWbiQuery(param);
                url = $"https://api.bilibili.com/x/player/wbi/playurl?{signed}";
            }
            else
            {
                url = $"https://api.bilibili.com/x/player/playurl?bvid={track.Bvid}&cid={track.Cid}&fnval=16&fnver=0&fourk=1";
            }

            doc = await GetJsonAsync(url, ct);
            var urls = ExtractBestAudioUrls(doc.RootElement);
            if (urls.Count > 0)
                return urls;
        }
        catch { }
        finally
        {
            doc?.Dispose();
        }

        using var fallbackDoc = await GetJsonAsync(
            $"https://api.bilibili.com/x/player/playurl?bvid={track.Bvid}&cid={track.Cid}&fnval=16&fnver=0&fourk=1", ct);
        var fallbackUrls = ExtractBestAudioUrls(fallbackDoc.RootElement);
        if (fallbackUrls.Count == 0)
            throw new InvalidOperationException("未找到可用的纯音频流（该视频可能受地区/版权限制）");

        return fallbackUrls;
    }

    private async Task<long> GetFirstCidAsync(string bvid, CancellationToken ct)
    {
        using var doc = await GetJsonAsync($"https://api.bilibili.com/x/web-interface/view?bvid={Uri.EscapeDataString(bvid)}", ct);
        var data = doc.RootElement.GetProperty("data");
        if (data.TryGetProperty("cid", out var cidProp))
            return cidProp.GetInt64();
        if (data.TryGetProperty("pages", out var pages) && pages.ValueKind == JsonValueKind.Array && pages.GetArrayLength() > 0)
            return pages[0].GetProperty("cid").GetInt64();
        throw new InvalidOperationException("无法获取视频分P信息");
    }

    private static List<string> ExtractBestAudioUrls(JsonElement root)
    {
        var urls = new List<string>();
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            return urls;

        if (!data.TryGetProperty("dash", out var dash) || dash.ValueKind != JsonValueKind.Object)
            return urls;

        if (!dash.TryGetProperty("audio", out var audioArr) || audioArr.ValueKind != JsonValueKind.Array)
            return urls;

        var candidates = new List<(int Bandwidth, List<string> Urls)>();
        foreach (var item in audioArr.EnumerateArray())
        {
            var mime = item.TryGetProperty("mimeType", out var mt) ? mt.GetString() ?? "" : "";
            if (!string.IsNullOrEmpty(mime) && !mime.Contains("mp4", StringComparison.OrdinalIgnoreCase))
                continue;

            var bw = item.TryGetProperty("bandwidth", out var b) ? b.GetInt32() : 0;
            var itemUrls = new List<string>();

            if (item.TryGetProperty("baseUrl", out var bu) && !string.IsNullOrWhiteSpace(bu.GetString()))
                itemUrls.Add(bu.GetString()!);
            else if (item.TryGetProperty("base_url", out var bu2) && !string.IsNullOrWhiteSpace(bu2.GetString()))
                itemUrls.Add(bu2.GetString()!);

            if (item.TryGetProperty("backupUrl", out var backups) && backups.ValueKind == JsonValueKind.Array)
            {
                foreach (var bk in backups.EnumerateArray())
                {
                    var s = bk.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) itemUrls.Add(s);
                }
            }
            else if (item.TryGetProperty("backup_url", out var backups2) && backups2.ValueKind == JsonValueKind.Array)
            {
                foreach (var bk in backups2.EnumerateArray())
                {
                    var s = bk.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) itemUrls.Add(s);
                }
            }

            if (itemUrls.Count > 0)
                candidates.Add((bw, itemUrls));
        }

        var best = candidates.OrderByDescending(c => c.Bandwidth).FirstOrDefault();
        if (best.Urls != null)
            urls.AddRange(best.Urls.Distinct());

        return urls;
    }

    public async Task<byte[]?> DownloadImageBytesAsync(string url, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        try
        {
            using var req = CreateRequest(HttpMethod.Get, NormalizeImageUrl(url));
            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadAsByteArrayAsync(ct);
        }
        catch
        {
            return null;
        }
    }

    private static string NormalizeImageUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        if (url.StartsWith("//")) return "https:" + url;
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            return "https://" + url[7..];
        return url;
    }

    public void Dispose()
    {
        _http.Dispose();
        _noRedirectHttp.Dispose();
    }
}
