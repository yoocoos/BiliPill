using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using BiliPill.Models;

namespace BiliPill.Services;

/// <summary>
/// Loopback-only (127.0.0.1) HTTP/1.1 JSON control server for AI assistants, scripts, and MCP bridges.
/// Uses TcpListener so zero administrator privileges or URLACL reservations are required.
/// </summary>
public class LocalControlApi : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly MainWindow _controller;
    private readonly BiliApiService _api;
    private readonly CancellationTokenSource _cts = new();
    private TcpListener? _listener;

    public int Port { get; private set; }
    public bool IsRunning => _listener != null;

    public LocalControlApi(MainWindow controller, BiliApiService api)
    {
        _controller = controller;
        _api = api;
    }

    public bool TryStart(int preferredPort)
    {
        try
        {
            _listener = new TcpListener(IPAddress.Loopback, preferredPort);
            _listener.Start();
            Port = preferredPort;
        }
        catch
        {
            try
            {
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            }
            catch
            {
                _listener = null;
                return false;
            }
        }

        _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
        return true;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener != null)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Keep accepting
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            client.NoDelay = true;
            client.ReceiveTimeout = 5000;
            client.SendTimeout = 10000;

            using var stream = client.GetStream();
            var req = await ReadHttpRequestAsync(stream, ct);
            if (req == null) return;

            if (req.Method == "OPTIONS")
            {
                await WriteResponseAsync(stream, 204, "No Content", "", ct);
                return;
            }

            try
            {
                var (statusCode, payload) = await DispatchAsync(req, ct);
                var json = JsonSerializer.Serialize(payload, JsonOptions);
                await WriteResponseAsync(stream, statusCode, statusCode == 200 ? "OK" : "Bad Request", json, ct);
            }
            catch (Exception ex)
            {
                var errJson = JsonSerializer.Serialize(new { ok = false, message = ex.Message }, JsonOptions);
                await WriteResponseAsync(stream, 500, "Internal Server Error", errJson, ct);
            }
        }
    }

    private async Task<(int StatusCode, object Payload)> DispatchAsync(HttpRequest req, CancellationToken ct)
    {
        var path = req.Path.TrimEnd('/').ToLowerInvariant();
        if (string.IsNullOrEmpty(path)) path = "/";

        switch (path)
        {
            case "/":
            case "/api":
            case "/api/health":
                return (200, new
                {
                    ok = true,
                    app = "BiliPill",
                    port = Port,
                    endpoints = new[]
                    {
                        "GET  /api/status",
                        "GET  /api/folders",
                        "GET  /api/tracks",
                        "GET  /api/search?query=...",
                        "POST /api/search-play  {query, pickIndex?, limit?, musicOnly?}",
                        "POST /api/play         {url? | bvid? | index? | keyword?}",
                        "POST /api/queue/add    {query? | url? | bvid? | items?: [...], position?: end|next, replace?, playNow?, playlistTitle?}",
                        "POST /api/queue/remove {index? | bvid? | keyword?}",
                        "POST /api/queue/clear",
                        "POST /api/folder       {id? | name?, autoPlay?}",
                        "POST /api/pause | /api/resume | /api/toggle | /api/next | /api/prev",
                        "POST /api/volume       {volume? | percent? | delta?}",
                        "POST /api/mode         {mode: sequential|shuffle|repeat_one}",
                        "POST /api/show | /api/hide | /api/quit",
                        "GET  /api/schema"
                    }
                });

            case "/api/schema":
                return (200, BuildOpenAiToolsSchema());

            case "/api/status":
                var status = await _controller.Dispatcher.InvokeAsync(() => _controller.GetStatusSnapshot());
                return (200, new { ok = true, data = status });

            case "/api/folders":
                var folders = await _controller.Dispatcher.InvokeAsync(() =>
                    _controller.Folders.Select((f, i) => new
                    {
                        index = i,
                        id = f.Id,
                        title = f.Title,
                        type = f.SourceType.ToString().ToLowerInvariant(),
                        mediaCount = f.MediaCount
                    }).ToList());
                return (200, new { ok = true, data = folders });

            case "/api/tracks":
                var limit = Math.Clamp(req.GetInt("limit") ?? 50, 1, 200);
                var tracks = await _controller.Dispatcher.InvokeAsync(() =>
                    _controller.Tracks.Take(limit).Select((t, i) => new
                    {
                        index = i,
                        bvid = t.Bvid,
                        cid = t.Cid,
                        title = t.Title,
                        author = t.Author,
                        duration = t.DurationText,
                        isCurrent = i == _controller.CurrentTrackIndex
                    }).ToList());
                return (200, new { ok = true, total = _controller.Tracks.Count, data = tracks });

            case "/api/search":
                {
                    var query = req.GetString("query") ?? req.GetString("keyword") ?? req.GetString("q") ?? "";
                    if (string.IsNullOrWhiteSpace(query))
                        return (400, new { ok = false, message = "缺少参数 query（歌名或关键词）" });

                    var lim = Math.Clamp(req.GetInt("limit") ?? 8, 1, 20);
                    var musicOnly = req.GetBool("musicOnly") ?? false;
                    var smartRank = req.GetBool("smartRank") ?? true;
                    var results = await _api.SearchVideosAsync(query, lim, musicOnly, smartRank, ct);
                    return (200, new
                    {
                        ok = true,
                        query,
                        smartRanked = smartRank,
                        data = results.Select((t, i) => new
                        {
                            index = i,
                            bvid = t.Bvid,
                            title = t.Title,
                            author = t.Author,
                            category = t.TypeName,
                            duration = t.DurationText,
                            durationSeconds = t.DurationSeconds,
                            playCount = t.PlayCount,
                            playCountText = t.PlayCountText
                        }).ToList()
                    });
                }

            case "/api/search-play":
                {
                    var query = req.GetString("query") ?? req.GetString("keyword") ?? req.GetString("q") ?? "";
                    if (string.IsNullOrWhiteSpace(query))
                        return (400, new { ok = false, message = "缺少参数 query（歌名或关键词）" });

                    var lim = Math.Clamp(req.GetInt("limit") ?? 10, 1, 20);
                    var pickIndex = Math.Max(0, req.GetInt("pickIndex") ?? 0);
                    var musicOnly = req.GetBool("musicOnly") ?? false;

                    var results = await _api.SearchVideosAsync(query, lim, musicOnly, smartRank: true, ct: ct);
                    if (results.Count == 0)
                        return (404, new { ok = false, message = $"未在 B 站搜索到与“{query}”相关的歌曲" });

                    if (pickIndex >= results.Count) pickIndex = 0;

                    var played = await _controller.Dispatcher.InvokeAsync(async () =>
                    {
                        await _controller.LoadSearchResultsAndPlayAsync(query, results, pickIndex);
                        return _controller.GetStatusSnapshot();
                    }).Task.Unwrap();

                    return (200, new
                    {
                        ok = true,
                        message = $"已搜索并播放：{results[pickIndex].Title}",
                        data = played
                    });
                }

            case "/api/play":
                {
                    var url = req.GetString("url");
                    var bvid = req.GetString("bvid");
                    var index = req.GetInt("index");
                    var keyword = req.GetString("keyword") ?? req.GetString("title");

                    if (!string.IsNullOrWhiteSpace(url) || !string.IsNullOrWhiteSpace(bvid))
                    {
                        var raw = !string.IsNullOrWhiteSpace(url) ? url : bvid!;
                        var src = await _api.ParseInputAsync(raw, ct);
                        if (src == null)
                            return (400, new { ok = false, message = $"无法识别的链接或 BV 号：{raw}" });

                        var err = await _controller.Dispatcher.InvokeAsync(
                            () => _controller.LoadPlaylistSourceAsync(src, autoPlay: true)).Task.Unwrap();
                        if (err != null)
                            return (400, new { ok = false, message = err });

                        var st = await _controller.Dispatcher.InvokeAsync(() => _controller.GetStatusSnapshot());
                        return (200, new { ok = true, message = "已开始播放", data = st });
                    }

                    if (index.HasValue)
                    {
                        var st = await _controller.Dispatcher.InvokeAsync(async () =>
                        {
                            if (_controller.Tracks.Count == 0)
                                throw new InvalidOperationException("当前播放列表为空");
                            await _controller.PlayTrackAtIndexAsync(index.Value);
                            return _controller.GetStatusSnapshot();
                        }).Task.Unwrap();
                        return (200, new { ok = true, message = "已切换曲目", data = st });
                    }

                    if (!string.IsNullOrWhiteSpace(keyword))
                    {
                        var matchIdx = await _controller.Dispatcher.InvokeAsync(() =>
                            _controller.Tracks.FindIndex(t =>
                                t.Title.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                                t.Author.Contains(keyword, StringComparison.OrdinalIgnoreCase)));

                        if (matchIdx >= 0)
                        {
                            var st = await _controller.Dispatcher.InvokeAsync(async () =>
                            {
                                await _controller.PlayTrackAtIndexAsync(matchIdx);
                                return _controller.GetStatusSnapshot();
                            }).Task.Unwrap();
                            return (200, new { ok = true, message = $"已在当前列表找到并播放", data = st });
                        }

                        // Not in current playlist -> fall back to Bilibili search!
                        var results = await _api.SearchVideosAsync(keyword, 10, false, smartRank: true, ct: ct);
                        if (results.Count == 0)
                            return (404, new { ok = false, message = $"未找到与“{keyword}”相关的歌曲" });

                        var st2 = await _controller.Dispatcher.InvokeAsync(async () =>
                        {
                            await _controller.LoadSearchResultsAndPlayAsync(keyword, results, 0);
                            return _controller.GetStatusSnapshot();
                        }).Task.Unwrap();
                        return (200, new { ok = true, message = $"已从 B 站搜索并播放：{results[0].Title}", data = st2 });
                    }

                    // No params -> simply resume/start playback
                    var cur = await _controller.Dispatcher.InvokeAsync(async () =>
                    {
                        await _controller.ResumeOrStartAsync();
                        return _controller.GetStatusSnapshot();
                    }).Task.Unwrap();
                    return (200, new { ok = true, message = "已继续播放", data = cur });
                }

            case "/api/queue/add":
            case "/api/playlist/add":
                return await HandleQueueAddAsync(req, ct);

            case "/api/queue/remove":
            case "/api/playlist/remove":
                {
                    var idx = req.GetInt("index");
                    var bvid = req.GetString("bvid");
                    var kw = req.GetString("keyword") ?? req.GetString("title");
                    if (!idx.HasValue && string.IsNullOrWhiteSpace(bvid) && string.IsNullOrWhiteSpace(kw))
                        return (400, new { ok = false, message = "请提供 index、bvid 或 keyword 以指定要移除的歌曲" });

                    var (removed, st) = await _controller.Dispatcher.InvokeAsync(() =>
                    {
                        var r = _controller.RemoveTrackFromPlaylist(idx, bvid, kw);
                        return (r, _controller.GetStatusSnapshot());
                    });

                    if (removed == null)
                        return (404, new { ok = false, message = "当前列表中未找到匹配的歌曲" });

                    return (200, new
                    {
                        ok = true,
                        message = $"已从列表移除：{removed.Title}",
                        removed = new { bvid = removed.Bvid, title = removed.Title, author = removed.Author },
                        data = st
                    });
                }

            case "/api/queue/clear":
            case "/api/playlist/clear":
                {
                    var st = await _controller.Dispatcher.InvokeAsync(() =>
                    {
                        _controller.ClearPlaylist();
                        return _controller.GetStatusSnapshot();
                    });
                    return (200, new { ok = true, message = "已清空当前播放列表", data = st });
                }

            case "/api/folder":
                {
                    var id = req.GetLong("id");
                    var name = req.GetString("name") ?? req.GetString("title");
                    var autoPlay = req.GetBool("autoPlay") ?? true;

                    FavFolder? matched = await _controller.Dispatcher.InvokeAsync(() =>
                    {
                        if (id.HasValue)
                            return _controller.Folders.FirstOrDefault(f => f.Id == id.Value);
                        if (!string.IsNullOrWhiteSpace(name))
                            return _controller.Folders.FirstOrDefault(f =>
                                f.Title.Contains(name, StringComparison.OrdinalIgnoreCase));
                        return null;
                    });

                    PlaylistSource? source = matched?.ToSource();
                    if (source == null && id.HasValue)
                        source = new PlaylistSource { Type = PlaylistSourceType.Favorite, Id = id.Value };

                    if (source == null)
                        return (404, new { ok = false, message = $"未找到匹配的收藏夹或合集：{name ?? id?.ToString()}" });

                    var err = await _controller.Dispatcher.InvokeAsync(
                        () => _controller.LoadPlaylistSourceAsync(source, autoPlay)).Task.Unwrap();
                    if (err != null)
                        return (400, new { ok = false, message = err });

                    var st = await _controller.Dispatcher.InvokeAsync(() => _controller.GetStatusSnapshot());
                    return (200, new { ok = true, message = $"已切换至 [{_controller.Config.CurrentFavTitle}]", data = st });
                }

            case "/api/pause":
                await _controller.Dispatcher.InvokeAsync(() => _controller.PausePlayback());
                return (200, new { ok = true, message = "已暂停" });

            case "/api/resume":
                var resumed = await _controller.Dispatcher.InvokeAsync(async () =>
                {
                    await _controller.ResumeOrStartAsync();
                    return _controller.GetStatusSnapshot();
                }).Task.Unwrap();
                return (200, new { ok = true, message = "已继续播放", data = resumed });

            case "/api/toggle":
                var toggled = await _controller.Dispatcher.InvokeAsync(async () =>
                {
                    await _controller.TogglePlayPauseAsync();
                    return _controller.GetStatusSnapshot();
                }).Task.Unwrap();
                return (200, new { ok = true, message = "已切换播放状态", data = toggled });

            case "/api/next":
                var nextSt = await _controller.Dispatcher.InvokeAsync(async () =>
                {
                    await _controller.PlayNextTrackAsync();
                    return _controller.GetStatusSnapshot();
                }).Task.Unwrap();
                return (200, new { ok = true, message = "已切换下一首", data = nextSt });

            case "/api/prev":
            case "/api/previous":
                var prevSt = await _controller.Dispatcher.InvokeAsync(async () =>
                {
                    await _controller.PlayPreviousTrackAsync();
                    return _controller.GetStatusSnapshot();
                }).Task.Unwrap();
                return (200, new { ok = true, message = "已切换上一首", data = prevSt });

            case "/api/volume":
                {
                    var vol = req.GetDouble("volume");
                    var percent = req.GetDouble("percent");
                    var delta = req.GetDouble("delta");

                    var newVol = await _controller.Dispatcher.InvokeAsync(() =>
                    {
                        double target = _controller.Config.Volume;
                        if (percent.HasValue)
                            target = percent.Value / 100.0;
                        else if (vol.HasValue)
                            target = vol.Value > 1.0 ? vol.Value / 100.0 : vol.Value;
                        else if (delta.HasValue)
                            target += Math.Abs(delta.Value) > 1.0 ? delta.Value / 100.0 : delta.Value;

                        _controller.SetVolume(target, showPillOverlay: true);
                        return _controller.Config.Volume;
                    });
                    return (200, new { ok = true, volume = Math.Round(newVol, 2), percent = (int)Math.Round(newVol * 100) });
                }

            case "/api/mode":
                {
                    var modeStr = (req.GetString("mode") ?? "").Trim().ToLowerInvariant();
                    PlayMode? mode = modeStr switch
                    {
                        "sequential" or "order" or "顺序" => PlayMode.Sequential,
                        "shuffle" or "random" or "随机" => PlayMode.Shuffle,
                        "repeat_one" or "repeat" or "single" or "单曲" => PlayMode.RepeatOne,
                        _ => null
                    };
                    if (!mode.HasValue)
                        return (400, new { ok = false, message = "mode 参数仅支持 sequential / shuffle / repeat_one" });

                    await _controller.Dispatcher.InvokeAsync(() => _controller.SetPlayModePublic(mode.Value));
                    return (200, new { ok = true, mode = mode.Value.ToString().ToLowerInvariant() });
                }

            case "/api/show":
                await _controller.Dispatcher.InvokeAsync(() => _controller.ShowPill());
                return (200, new { ok = true, isVisible = true, message = "已显示悬浮药丸" });

            case "/api/hide":
            case "/api/minimize":
                await _controller.Dispatcher.InvokeAsync(() => _controller.HidePill());
                return (200, new { ok = true, isVisible = false, message = "已隐藏药丸到托盘（音乐继续后台播放）" });

            case "/api/quit":
            case "/api/exit":
            case "/api/close":
                // Respond 200 OK first, then gracefully exit so caller receives clean confirmation
                _ = Task.Run(async () =>
                {
                    await Task.Delay(120);
                    _ = _controller.Dispatcher.BeginInvoke(() => _controller.ExitApplication());
                });
                return (200, new { ok = true, message = "正在关闭 BiliPill" });

            default:
                return (404, new { ok = false, message = $"未知接口路径：{req.Path}" });
        }
    }

    private async Task<(int StatusCode, object Payload)> HandleQueueAddAsync(HttpRequest req, CancellationToken ct)
    {
        var position = (req.GetString("position") ?? "end").Trim().ToLowerInvariant();
        bool insertNext = position is "next" or "front" or "insert_next";
        bool replace = req.GetBool("replace") ?? false;
        bool playNow = req.GetBool("playNow") ?? replace;
        bool musicOnly = req.GetBool("musicOnly") ?? false;
        var playlistTitle = req.GetString("playlistTitle") ?? req.GetString("title");

        // Collect raw entries from `items` array AND/OR single `query`/`url`/`bvid` fields
        var specs = new List<(string? UrlOrBvid, string? Query)>();

        if (req.JsonBody.HasValue && req.JsonBody.Value.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in req.JsonBody.Value.EnumerateObject())
            {
                if (prop.Name.Equals("items", StringComparison.OrdinalIgnoreCase) &&
                    prop.Value.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in prop.Value.EnumerateArray())
                    {
                        if (el.ValueKind == JsonValueKind.String)
                        {
                            var s = el.GetString()?.Trim();
                            if (!string.IsNullOrWhiteSpace(s))
                                specs.Add(ClassifyRawSpec(s));
                        }
                        else if (el.ValueKind == JsonValueKind.Object)
                        {
                            string? u = TryGetPropString(el, "url") ?? TryGetPropString(el, "bvid");
                            string? q = TryGetPropString(el, "query") ?? TryGetPropString(el, "keyword") ?? TryGetPropString(el, "title");
                            if (!string.IsNullOrWhiteSpace(u) || !string.IsNullOrWhiteSpace(q))
                                specs.Add((u, q));
                        }
                    }
                }
            }
        }

        var singleUrl = req.GetString("url") ?? req.GetString("bvid");
        var singleQuery = req.GetString("query") ?? req.GetString("keyword") ?? req.GetString("q");
        if (!string.IsNullOrWhiteSpace(singleUrl) || !string.IsNullOrWhiteSpace(singleQuery))
            specs.Add((singleUrl, singleQuery));

        if (specs.Count == 0)
            return (400, new { ok = false, message = "请提供 query、url、bvid 或 items 数组来添加歌曲" });

        // Resolve up to 20 entries cleanly
        var resolvedTracks = new List<TrackItem>();
        var failed = new List<string>();
        foreach (var (urlOrBvid, query) in specs.Take(20))
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(urlOrBvid))
                {
                    var src = await _api.ParseInputAsync(urlOrBvid, ct);
                    if (src == null)
                    {
                        failed.Add($"无法识别：{urlOrBvid}");
                        continue;
                    }

                    // If user passed a single BV directly, add just that track (or multi-P pages) without accidentally pulling whole ugc_season when building a mixed playlist
                    var loaded = await _api.LoadPlaylistAsync(src, ct);
                    if (loaded.Tracks.Count == 0)
                    {
                        failed.Add($"列表为空：{urlOrBvid}");
                        continue;
                    }

                    if (src.Type == PlaylistSourceType.Video && specs.Count > 1 && loaded.Tracks.Count > 1)
                    {
                        // In a multi-item mixed queue, pick the exact requested BV/page instead of dumping an entire ugc_season
                        resolvedTracks.Add(loaded.Tracks[Math.Clamp(loaded.PreferredStartIndex, 0, loaded.Tracks.Count - 1)]);
                    }
                    else
                    {
                        resolvedTracks.AddRange(loaded.Tracks);
                    }
                }
                else if (!string.IsNullOrWhiteSpace(query))
                {
                    var searchList = await _api.SearchVideosAsync(query, limit: 3, musicOnly: musicOnly, smartRank: true, ct: ct);
                    if (searchList.Count == 0)
                    {
                        failed.Add($"未搜到：{query}");
                        continue;
                    }
                    resolvedTracks.Add(searchList[0]);
                }
            }
            catch (Exception ex)
            {
                failed.Add($"{urlOrBvid ?? query}: {ex.Message}");
            }
        }

        if (resolvedTracks.Count == 0)
            return (404, new { ok = false, message = "未能解析出任何可添加的歌曲", failed });

        var (added, firstIdx, status) = await _controller.Dispatcher.InvokeAsync(async () =>
        {
            var (a, idx) = await _controller.AddTracksToPlaylistAsync(
                resolvedTracks,
                insertNext: insertNext,
                replace: replace,
                playNow: playNow,
                playlistTitle: playlistTitle);
            return (a, idx, _controller.GetStatusSnapshot());
        }).Task.Unwrap();

        return (200, new
        {
            ok = true,
            message = added.Count > 0
                ? $"已成功添加 {added.Count} 首歌曲到播放列表"
                : "这些歌曲已在播放列表中（已自动去重）",
            addedCount = added.Count,
            firstAddedIndex = firstIdx,
            added = added.Select(t => new { bvid = t.Bvid, title = t.Title, author = t.Author, duration = t.DurationText }).ToList(),
            failed,
            data = status
        });
    }

    private static (string? UrlOrBvid, string? Query) ClassifyRawSpec(string raw)
    {
        if (raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("bilibili.com", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("b23.tv", StringComparison.OrdinalIgnoreCase) ||
            System.Text.RegularExpressions.Regex.IsMatch(raw, @"^BV[0-9A-Za-z]{10}$"))
        {
            return (raw, null);
        }
        return (null, raw);
    }

    private static string? TryGetPropString(JsonElement obj, string name)
    {
        foreach (var p in obj.EnumerateObject())
        {
            if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                return p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.ToString();
        }
        return null;
    }

    private static object BuildOpenAiToolsSchema() => new
    {
        ok = true,
        tools = new object[]
        {
            new
            {
                type = "function",
                function = new
                {
                    name = "bilipill_search",
                    description = "在 B 站搜索歌曲候选列表（已按音乐相关性智能重排，返回标题、UP主、分区、时长、播放量与 bvid）。点歌时建议优先调用本工具查看前几条候选，自行辨别过滤掉解说/拆解/教学/鬼畜/剪辑等非纯听歌视频，挑选最准确的原曲/纯音乐/歌单后，再把 bvid 传给 bilipill_play_url 播放。",
                    parameters = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["query"] = new { type = "string", description = "歌名、歌手或风格关键词，例如 '晴天 周杰伦' 或 '缘之空 纯音乐'" },
                            ["limit"] = new { type = "integer", description = "返回候选数量 (1-15)，默认 6" },
                            ["musicOnly"] = new { type = "boolean", description = "是否仅限 B 站音乐区，默认 false（游戏/动漫 OST 建议 false，流行歌可 true）" }
                        },
                        required = new[] { "query" }
                    }
                }
            },
            new
            {
                type = "function",
                function = new
                {
                    name = "bilipill_search_and_play",
                    description = "一键在 B 站搜索并立即播放智能重排后的第 1 首结果（已内置音乐分区加权与解说/鬼畜降权）。适合极速点歌；若对版本精准度要求高，请优先使用 bilipill_search + bilipill_play_url。",
                    parameters = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["query"] = new { type = "string", description = "歌名、歌手或风格关键词" },
                            ["musicOnly"] = new { type = "boolean", description = "是否仅限 B 站音乐区，默认 false" }
                        },
                        required = new[] { "query" }
                    }
                }
            },
            new
            {
                type = "function",
                function = new
                {
                    name = "bilipill_control",
                    description = "控制 BiliPill 音乐播放与窗口状态：暂停、继续、下一首、上一首、调节音量、切换播放模式、查询状态、隐藏药丸到托盘(hide)、显示药丸(show)或关闭软件(quit)。",
                    parameters = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["action"] = new
                            {
                                type = "string",
                                @enum = new[] { "status", "pause", "resume", "toggle", "next", "prev", "volume", "mode", "hide", "show", "quit" },
                                description = "要执行的操作"
                            },
                            ["percent"] = new { type = "integer", description = "当 action 为 volume 时指定的音量百分比 (0-100)" },
                            ["delta"] = new { type = "integer", description = "当 action 为 volume 时相对增减音量，例如 +10 或 -10" },
                            ["mode"] = new
                            {
                                type = "string",
                                @enum = new[] { "sequential", "shuffle", "repeat_one" },
                                description = "当 action 为 mode 时的播放模式"
                            }
                        },
                        required = new[] { "action" }
                    }
                }
            },
            new
            {
                type = "function",
                function = new
                {
                    name = "bilipill_switch_folder",
                    description = "切换并播放用户 B 站账号下的指定收藏夹或订阅合集，或者列出所有收藏夹。",
                    parameters = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["name"] = new { type = "string", description = "收藏夹名称关键词（留空则返回全部收藏夹列表）" }
                        }
                    }
                }
            },
            new
            {
                type = "function",
                function = new
                {
                    name = "bilipill_manage_playlist",
                    description = "向当前播放列表添加一首或多首不同的歌曲（支持歌名关键词、BV 号或 B 站链接）、插播为下一首、一次性创建全新 AI 推荐歌单、移除歌曲、清空或查看当前歌单。",
                    parameters = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["action"] = new
                            {
                                type = "string",
                                @enum = new[] { "add", "add_next", "create_playlist", "remove", "clear", "list" },
                                description = "add=追加到末尾，add_next=插播到下一首，create_playlist=清空并新建歌单立即播，remove=移除歌曲，clear=清空列表，list=查看当前歌单"
                            },
                            ["items"] = new
                            {
                                type = "array",
                                items = new { type = "string" },
                                description = "要添加的歌曲列表，每项可以是歌名关键词（如 '晴天 周杰伦'）、BV 号（如 'BV1LLwseoEYr'）或 B 站链接，可一次传多首"
                            },
                            ["playlistTitle"] = new { type = "string", description = "创建新歌单时的名称，例如 '柚柚的深夜纯音乐'" },
                            ["playNow"] = new { type = "boolean", description = "添加后是否立即切换播放新加入的第一首，默认 false（create_playlist 默认 true）" },
                            ["musicOnly"] = new { type = "boolean", description = "按关键词搜歌时是否仅限 B 站音乐区，默认 false" },
                            ["keyword"] = new { type = "string", description = "当 action 为 remove 时按歌名关键词移除" },
                            ["index"] = new { type = "integer", description = "当 action 为 remove 时按列表序号移除（从 0 开始）" }
                        },
                        required = new[] { "action" }
                    }
                }
            },
            new
            {
                type = "function",
                function = new
                {
                    name = "bilipill_play_url",
                    description = "播放指定的 B 站链接（收藏夹、合集、系列、多P视频 BV 号或 b23.tv 短链），或在当前歌单内按歌名关键词切歌。",
                    parameters = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["url"] = new { type = "string", description = "B 站链接或 BV 号" },
                            ["keyword"] = new { type = "string", description = "当前歌单内的歌名关键词" }
                        }
                    }
                }
            }
        }
    };

    private sealed class HttpRequest
    {
        public string Method { get; init; } = "GET";
        public string Path { get; init; } = "/";
        public Dictionary<string, string> Query { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public JsonElement? JsonBody { get; init; }

        public string? GetString(string key)
        {
            if (JsonBody.HasValue && JsonBody.Value.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in JsonBody.Value.EnumerateObject())
                {
                    if (prop.Name.Equals(key, StringComparison.OrdinalIgnoreCase))
                    {
                        return prop.Value.ValueKind == JsonValueKind.String
                            ? prop.Value.GetString()
                            : prop.Value.ToString();
                    }
                }
            }
            return Query.TryGetValue(key, out var val) ? val : null;
        }

        public int? GetInt(string key) => int.TryParse(GetString(key), out var v) ? v : null;
        public long? GetLong(string key) => long.TryParse(GetString(key), out var v) ? v : null;
        public double? GetDouble(string key) => double.TryParse(GetString(key), System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;
        public bool? GetBool(string key) => bool.TryParse(GetString(key), out var v) ? v : null;
    }

    private static async Task<HttpRequest?> ReadHttpRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        var headerBuf = new MemoryStream();
        var one = new byte[1];
        int matched = 0;
        while (headerBuf.Length < 16384)
        {
            int n = await stream.ReadAsync(one, ct);
            if (n == 0) return null;
            headerBuf.WriteByte(one[0]);
            byte b = one[0];
            if ((matched == 0 || matched == 2) && b == '\r') matched++;
            else if ((matched == 1 || matched == 3) && b == '\n') matched++;
            else matched = b == '\r' ? 1 : 0;
            if (matched == 4) break;
        }

        var headerText = Encoding.UTF8.GetString(headerBuf.ToArray());
        var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return null;

        var firstParts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (firstParts.Length < 2) return null;

        var method = firstParts[0].ToUpperInvariant();
        var rawTarget = firstParts[1];
        var qIdx = rawTarget.IndexOf('?');
        var path = qIdx >= 0 ? rawTarget[..qIdx] : rawTarget;
        var queryDict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (qIdx >= 0 && qIdx + 1 < rawTarget.Length)
        {
            foreach (var pair in rawTarget[(qIdx + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=');
                if (eq > 0)
                    queryDict[Uri.UnescapeDataString(pair[..eq])] = Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
            }
        }

        int contentLength = 0;
        for (int i = 1; i < lines.Length; i++)
        {
            var colon = lines[i].IndexOf(':');
            if (colon > 0 && lines[i][..colon].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                int.TryParse(lines[i][(colon + 1)..].Trim(), out contentLength);
            }
        }

        JsonElement? jsonBody = null;
        if (contentLength > 0 && contentLength <= 256 * 1024)
        {
            var bodyBytes = new byte[contentLength];
            int read = 0;
            while (read < contentLength)
            {
                int n = await stream.ReadAsync(bodyBytes.AsMemory(read, contentLength - read), ct);
                if (n == 0) break;
                read += n;
            }
            var bodyStr = Encoding.UTF8.GetString(bodyBytes, 0, read).Trim();
            if (!string.IsNullOrEmpty(bodyStr))
            {
                try
                {
                    using var doc = JsonDocument.Parse(bodyStr);
                    jsonBody = doc.RootElement.Clone();
                }
                catch { }
            }
        }

        return new HttpRequest
        {
            Method = method,
            Path = path,
            Query = queryDict,
            JsonBody = jsonBody
        };
    }

    private static async Task WriteResponseAsync(NetworkStream stream, int code, string reason, string jsonBody, CancellationToken ct)
    {
        var bodyBytes = Encoding.UTF8.GetBytes(jsonBody);
        var headers =
            $"HTTP/1.1 {code} {reason}\r\n" +
            "Content-Type: application/json; charset=utf-8\r\n" +
            "Access-Control-Allow-Origin: *\r\n" +
            "Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n" +
            "Access-Control-Allow-Headers: Content-Type\r\n" +
            $"Content-Length: {bodyBytes.Length}\r\n" +
            "Connection: close\r\n\r\n";
        var headerBytes = Encoding.ASCII.GetBytes(headers);
        await stream.WriteAsync(headerBytes, ct);
        if (bodyBytes.Length > 0)
            await stream.WriteAsync(bodyBytes, ct);
        await stream.FlushAsync(ct);
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener?.Stop(); } catch { }
        _listener = null;
        _cts.Dispose();
    }
}
