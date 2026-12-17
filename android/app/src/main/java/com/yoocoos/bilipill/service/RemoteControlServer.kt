package com.yoocoos.bilipill.service

import com.yoocoos.bilipill.data.PlayMode
import com.yoocoos.bilipill.data.PlaylistSource
import com.yoocoos.bilipill.data.PlaylistSourceType
import com.yoocoos.bilipill.data.TrackItem
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import org.json.JSONArray
import org.json.JSONObject
import java.io.BufferedInputStream
import java.io.ByteArrayOutputStream
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.URLDecoder

/**
 * Lightweight embedded HTTP/1.1 JSON server (port 22333) compatible with the Windows BiliPill AI API,
 * allowing LAN AI assistants (such as Yoyo) to search, queue, and control playback on Android.
 */
class RemoteControlServer(private val controller: PlayerController) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    @Volatile
    private var serverSocket: ServerSocket? = null
    @Volatile
    var port: Int = 22333
        private set

    fun start(bindPort: Int = 22333): Boolean {
        stop()
        return runCatching {
            val ss = ServerSocket(bindPort, 16, InetAddress.getByName("0.0.0.0"))
            serverSocket = ss
            port = ss.localPort
            scope.launch {
                while (!ss.isClosed) {
                    try {
                        val client = ss.accept()
                        scope.launch { handleClient(client) }
                    } catch (_: Exception) {
                        if (ss.isClosed) break
                    }
                }
            }
            true
        }.getOrDefault(false)
    }

    fun stop() {
        runCatching { serverSocket?.close() }
        serverSocket = null
    }

    private fun handleClient(socket: Socket) {
        socket.use { s ->
            s.soTimeout = 8000
            val input = BufferedInputStream(s.getInputStream())
            val req = readHttpRequest(input) ?: return
            if (req.method == "OPTIONS") {
                writeResponse(s, 204, "No Content", "")
                return
            }

            try {
                val (code, json) = runBlocking { dispatch(req) }
                writeResponse(s, code, if (code == 200) "OK" else "Error", json.toString())
            } catch (e: Exception) {
                val err = JSONObject().put("ok", false).put("message", e.message ?: "Internal error")
                writeResponse(s, 500, "Internal Server Error", err.toString())
            }
        }
    }

    private suspend fun dispatch(req: HttpReq): Pair<Int, JSONObject> {
        val path = req.path.trimEnd('/').lowercase().ifEmpty { "/" }
        return when (path) {
            "/", "/api", "/api/health" -> 200 to JSONObject()
                .put("ok", true)
                .put("app", "BiliPill-Android")
                .put("port", port)

            "/api/status" -> 200 to JSONObject().put("ok", true).put("data", buildStatusJson())

            "/api/folders" -> {
                val arr = JSONArray()
                controller.state.value.folders.forEachIndexed { idx, f ->
                    arr.put(
                        JSONObject()
                            .put("index", idx)
                            .put("id", f.id)
                            .put("title", f.title)
                            .put("type", f.sourceType.name.lowercase())
                            .put("mediaCount", f.mediaCount)
                    )
                }
                200 to JSONObject().put("ok", true).put("data", arr)
            }

            "/api/tracks" -> {
                val lim = (req.getInt("limit") ?: 50).coerceIn(1, 200)
                val st = controller.state.value
                val arr = JSONArray()
                st.tracks.take(lim).forEachIndexed { idx, t ->
                    arr.put(
                        JSONObject()
                            .put("index", idx)
                            .put("bvid", t.bvid)
                            .put("cid", t.cid)
                            .put("title", t.title)
                            .put("author", t.author)
                            .put("duration", t.durationText)
                            .put("isCurrent", idx == st.currentIndex)
                    )
                }
                200 to JSONObject().put("ok", true).put("total", st.tracks.size).put("data", arr)
            }

            "/api/search" -> {
                val q = req.getString("query") ?: req.getString("keyword") ?: req.getString("q") ?: ""
                if (q.isBlank()) return 400 to JSONObject().put("ok", false).put("message", "缺少 query 参数")
                val lim = (req.getInt("limit") ?: 8).coerceIn(1, 20)
                val musicOnly = req.getBool("musicOnly") ?: false
                val smartRank = req.getBool("smartRank") ?: true
                val list = controller.api.searchVideos(q, lim, musicOnly, smartRank)
                val arr = JSONArray()
                list.forEachIndexed { idx, t ->
                    arr.put(
                        JSONObject()
                            .put("index", idx)
                            .put("bvid", t.bvid)
                            .put("title", t.title)
                            .put("author", t.author)
                            .put("category", t.typeName)
                            .put("duration", t.durationText)
                            .put("durationSeconds", t.durationSeconds)
                            .put("playCount", t.playCount)
                            .put("playCountText", t.playCountText)
                    )
                }
                200 to JSONObject().put("ok", true).put("query", q).put("smartRanked", smartRank).put("data", arr)
            }

            "/api/search-play" -> {
                val q = req.getString("query") ?: req.getString("keyword") ?: req.getString("q") ?: ""
                if (q.isBlank()) return 400 to JSONObject().put("ok", false).put("message", "缺少 query 参数")
                val lim = (req.getInt("limit") ?: 10).coerceIn(1, 20)
                val pick = (req.getInt("pickIndex") ?: 0).coerceAtLeast(0)
                val musicOnly = req.getBool("musicOnly") ?: false
                val list = controller.api.searchVideos(q, lim, musicOnly, smartRank = true)
                if (list.isEmpty()) return 404 to JSONObject().put("ok", false).put("message", "未搜索到：$q")
                val safePick = pick.coerceAtMost(list.lastIndex)
                controller.loadSearchResultsAndPlay(q, list, safePick)
                200 to JSONObject().put("ok", true).put("message", "已搜索并播放：${list[safePick].title}").put("data", buildStatusJson())
            }

            "/api/play" -> {
                val url = req.getString("url") ?: req.getString("bvid")
                val idx = req.getInt("index")
                val kw = req.getString("keyword") ?: req.getString("title")
                when {
                    !url.isNullOrBlank() -> {
                        val src = controller.api.parseInput(url)
                            ?: return 400 to JSONObject().put("ok", false).put("message", "无法识别链接：$url")
                        val err = controller.loadPlaylistSource(src, autoPlay = true)
                        if (err != null) return 400 to JSONObject().put("ok", false).put("message", err)
                        200 to JSONObject().put("ok", true).put("message", "已开始播放").put("data", buildStatusJson())
                    }
                    idx != null -> {
                        controller.playTrackAtIndex(idx)
                        200 to JSONObject().put("ok", true).put("message", "已切歌").put("data", buildStatusJson())
                    }
                    !kw.isNullOrBlank() -> {
                        val match = controller.state.value.tracks.indexOfFirst {
                            it.title.contains(kw, ignoreCase = true) || it.author.contains(kw, ignoreCase = true)
                        }
                        if (match >= 0) {
                            controller.playTrackAtIndex(match)
                            200 to JSONObject().put("ok", true).put("message", "已在当前列表找到并播放").put("data", buildStatusJson())
                        } else {
                            val list = controller.api.searchVideos(kw, 10, false, true)
                            if (list.isEmpty()) return 404 to JSONObject().put("ok", false).put("message", "未找到：$kw")
                            controller.loadSearchResultsAndPlay(kw, list, 0)
                            200 to JSONObject().put("ok", true).put("message", "已搜索并播放：${list[0].title}").put("data", buildStatusJson())
                        }
                    }
                    else -> {
                        controller.resume()
                        200 to JSONObject().put("ok", true).put("message", "已继续播放").put("data", buildStatusJson())
                    }
                }
            }

            "/api/queue/add", "/api/playlist/add" -> handleQueueAdd(req)

            "/api/queue/remove", "/api/playlist/remove" -> {
                val removed = controller.removeTrack(
                    index = req.getInt("index"),
                    bvid = req.getString("bvid"),
                    keyword = req.getString("keyword") ?: req.getString("title")
                ) ?: return 404 to JSONObject().put("ok", false).put("message", "未找到匹配的歌曲")
                200 to JSONObject().put("ok", true).put("message", "已移除：${removed.title}").put("data", buildStatusJson())
            }

            "/api/queue/clear", "/api/playlist/clear" -> {
                controller.clearPlaylist()
                200 to JSONObject().put("ok", true).put("message", "已清空播放列表").put("data", buildStatusJson())
            }

            "/api/folder" -> {
                val id = req.getLong("id")
                val name = req.getString("name") ?: req.getString("title")
                val autoPlay = req.getBool("autoPlay") ?: true
                val folders = controller.state.value.folders
                val matched = when {
                    id != null -> folders.firstOrNull { it.id == id }
                    !name.isNullOrBlank() -> folders.firstOrNull { it.title.contains(name, ignoreCase = true) }
                    else -> null
                }
                val src = matched?.toSource() ?: id?.let { PlaylistSource(PlaylistSourceType.FAVORITE, it) }
                    ?: return 404 to JSONObject().put("ok", false).put("message", "未找到匹配的收藏夹")
                val err = controller.loadPlaylistSource(src, autoPlay = autoPlay)
                if (err != null) return 400 to JSONObject().put("ok", false).put("message", err)
                200 to JSONObject().put("ok", true).put("message", "已切换收藏夹").put("data", buildStatusJson())
            }

            "/api/pause" -> {
                controller.pause()
                200 to JSONObject().put("ok", true).put("message", "已暂停")
            }

            "/api/resume" -> {
                controller.resume()
                200 to JSONObject().put("ok", true).put("message", "已继续播放").put("data", buildStatusJson())
            }

            "/api/toggle" -> {
                controller.togglePlayPause()
                200 to JSONObject().put("ok", true).put("message", "已切换播放状态").put("data", buildStatusJson())
            }

            "/api/next" -> {
                controller.playNext()
                200 to JSONObject().put("ok", true).put("message", "已切下一首").put("data", buildStatusJson())
            }

            "/api/prev", "/api/previous" -> {
                controller.playPrevious()
                200 to JSONObject().put("ok", true).put("message", "已切上一首").put("data", buildStatusJson())
            }

            "/api/volume" -> {
                val pct = req.getInt("percent")
                val vol = req.getDouble("volume")
                val delta = req.getInt("delta")
                val finalPct = when {
                    pct != null -> controller.setVolumePercent(pct)
                    vol != null -> controller.setVolumePercent(if (vol > 1.0) vol.toInt() else (vol * 100).toInt())
                    delta != null -> controller.adjustVolumeDelta(delta)
                    else -> controller.getVolumePercent()
                }
                200 to JSONObject().put("ok", true).put("percent", finalPct).put("volume", finalPct / 100.0)
            }

            "/api/mode" -> {
                val m = when ((req.getString("mode") ?: "").lowercase()) {
                    "sequential", "order", "顺序" -> PlayMode.SEQUENTIAL
                    "shuffle", "random", "随机" -> PlayMode.SHUFFLE
                    "repeat_one", "repeat", "single", "单曲" -> PlayMode.REPEAT_ONE
                    else -> return 400 to JSONObject().put("ok", false).put("message", "mode 仅支持 sequential/shuffle/repeat_one")
                }
                controller.setPlayMode(m)
                200 to JSONObject().put("ok", true).put("mode", m.name.lowercase())
            }

            else -> 404 to JSONObject().put("ok", false).put("message", "未知接口：${req.path}")
        }
    }

    private suspend fun handleQueueAdd(req: HttpReq): Pair<Int, JSONObject> {
        val pos = (req.getString("position") ?: "end").lowercase()
        val insertNext = pos == "next" || pos == "front" || pos == "insert_next"
        val replace = req.getBool("replace") ?: false
        val playNow = req.getBool("playNow") ?: replace
        val musicOnly = req.getBool("musicOnly") ?: false
        val playlistTitle = req.getString("playlistTitle") ?: req.getString("title")

        val rawItems = mutableListOf<String>()
        req.body?.optJSONArray("items")?.let { arr ->
            for (i in 0 until arr.length()) {
                val el = arr.opt(i)
                when (el) {
                    is String -> if (el.isNotBlank()) rawItems.add(el.trim())
                    is JSONObject -> {
                        val s = el.optString("url", "")
                            .ifBlank { el.optString("bvid", "") }
                            .ifBlank { el.optString("query", "") }
                            .ifBlank { el.optString("keyword", "") }
                        if (s.isNotBlank()) rawItems.add(s.trim())
                    }
                }
            }
        }
        (req.getString("url") ?: req.getString("bvid") ?: req.getString("query") ?: req.getString("keyword"))
            ?.takeIf { it.isNotBlank() }?.let { rawItems.add(it.trim()) }

        if (rawItems.isEmpty()) return 400 to JSONObject().put("ok", false).put("message", "请提供 items / query / url / bvid")

        val resolved = mutableListOf<TrackItem>()
        for (raw in rawItems.take(20)) {
            runCatching {
                val src = controller.api.parseInput(raw)
                if (src != null) {
                    val loaded = controller.api.loadPlaylist(src)
                    if (src.type == PlaylistSourceType.VIDEO && rawItems.size > 1 && loaded.tracks.size > 1) {
                        resolved.add(loaded.tracks[loaded.preferredStartIndex.coerceIn(0, loaded.tracks.lastIndex)])
                    } else {
                        resolved.addAll(loaded.tracks)
                    }
                } else {
                    val found = controller.api.searchVideos(raw, 3, musicOnly, true)
                    if (found.isNotEmpty()) resolved.add(found.first())
                }
            }
        }
        if (resolved.isEmpty()) return 404 to JSONObject().put("ok", false).put("message", "未能解析出任何可添加的歌曲")

        val (added, firstIdx) = controller.addTracksToPlaylist(resolved, insertNext, replace, playNow, playlistTitle)
        val addedArr = JSONArray()
        added.forEach { t ->
            addedArr.put(JSONObject().put("bvid", t.bvid).put("title", t.title).put("author", t.author).put("duration", t.durationText))
        }
        return 200 to JSONObject()
            .put("ok", true)
            .put("message", "已添加 ${added.size} 首歌曲")
            .put("addedCount", added.size)
            .put("firstAddedIndex", firstIdx)
            .put("added", addedArr)
            .put("data", buildStatusJson())
    }

    private fun buildStatusJson(): JSONObject {
        val st = controller.state.value
        val cur = st.currentTrack
        val pct = controller.getVolumePercent()
        return JSONObject()
            .put("isPlaying", st.isPlaying)
            .put("isLoading", st.isLoading)
            .put("folderTitle", st.settings.currentFavTitle)
            .put("trackIndex", st.currentIndex)
            .put("trackCount", st.tracks.size)
            .put("volume", pct / 100.0)
            .put("volumePercent", pct)
            .put("playMode", st.settings.playMode.name.lowercase())
            .put("progress", st.progress.toDouble())
            .put("apiPort", port)
            .put(
                "currentTrack",
                if (cur == null) JSONObject.NULL else JSONObject()
                    .put("bvid", cur.bvid)
                    .put("cid", cur.cid)
                    .put("title", cur.title)
                    .put("author", cur.author)
                    .put("duration", cur.durationText)
            )
    }

    private class HttpReq(
        val method: String,
        val path: String,
        val query: Map<String, String>,
        val body: JSONObject?
    ) {
        fun getString(key: String): String? {
            body?.let { obj ->
                val keys = obj.keys()
                while (keys.hasNext()) {
                    val k = keys.next()
                    if (k.equals(key, ignoreCase = true) && !obj.isNull(k)) {
                        return obj.optString(k)
                    }
                }
            }
            return query.entries.firstOrNull { it.key.equals(key, ignoreCase = true) }?.value
        }

        fun getInt(key: String): Int? = getString(key)?.toIntOrNull()
        fun getLong(key: String): Long? = getString(key)?.toLongOrNull()
        fun getDouble(key: String): Double? = getString(key)?.toDoubleOrNull()
        fun getBool(key: String): Boolean? = getString(key)?.lowercase()?.let {
            when (it) {
                "true", "1" -> true
                "false", "0" -> false
                else -> null
            }
        }
    }

    private fun readHttpRequest(input: BufferedInputStream): HttpReq? {
        val headerOut = ByteArrayOutputStream()
        var matched = 0
        while (headerOut.size() < 16384) {
            val b = input.read()
            if (b == -1) return null
            headerOut.write(b)
            matched = when {
                (matched == 0 || matched == 2) && b == '\r'.code -> matched + 1
                (matched == 1 || matched == 3) && b == '\n'.code -> matched + 1
                b == '\r'.code -> 1
                else -> 0
            }
            if (matched == 4) break
        }
        val lines = headerOut.toString("UTF-8").split("\r\n").filter { it.isNotEmpty() }
        if (lines.isEmpty()) return null
        val parts = lines[0].split(' ').filter { it.isNotEmpty() }
        if (parts.size < 2) return null

        val method = parts[0].uppercase()
        val rawTarget = parts[1]
        val qIdx = rawTarget.indexOf('?')
        val path = if (qIdx >= 0) rawTarget.substring(0, qIdx) else rawTarget
        val query = mutableMapOf<String, String>()
        if (qIdx >= 0 && qIdx + 1 < rawTarget.length) {
            for (pair in rawTarget.substring(qIdx + 1).split('&')) {
                val eq = pair.indexOf('=')
                if (eq > 0) {
                    val k = URLDecoder.decode(pair.substring(0, eq), "UTF-8")
                    val v = URLDecoder.decode(pair.substring(eq + 1), "UTF-8")
                    query[k] = v
                }
            }
        }

        var contentLength = 0
        for (i in 1 until lines.size) {
            val colon = lines[i].indexOf(':')
            if (colon > 0 && lines[i].substring(0, colon).trim().equals("Content-Length", ignoreCase = true)) {
                contentLength = lines[i].substring(colon + 1).trim().toIntOrNull() ?: 0
            }
        }

        var bodyJson: JSONObject? = null
        if (contentLength in 1..262144) {
            val buf = ByteArray(contentLength)
            var read = 0
            while (read < contentLength) {
                val n = input.read(buf, read, contentLength - read)
                if (n <= 0) break
                read += n
            }
            val raw = String(buf, 0, read, Charsets.UTF_8).trim()
            if (raw.startsWith("{")) {
                bodyJson = runCatching { JSONObject(raw) }.getOrNull()
            }
        }
        return HttpReq(method, path, query, bodyJson)
    }

    private fun writeResponse(socket: Socket, code: Int, reason: String, body: String) {
        val bytes = body.toByteArray(Charsets.UTF_8)
        val headers = buildString {
            append("HTTP/1.1 $code $reason\r\n")
            append("Content-Type: application/json; charset=utf-8\r\n")
            append("Access-Control-Allow-Origin: *\r\n")
            append("Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n")
            append("Access-Control-Allow-Headers: Content-Type\r\n")
            append("Content-Length: ${bytes.size}\r\n")
            append("Connection: close\r\n\r\n")
        }
        val out = socket.getOutputStream()
        out.write(headers.toByteArray(Charsets.US_ASCII))
        if (bytes.isNotEmpty()) out.write(bytes)
        out.flush()
    }
}
