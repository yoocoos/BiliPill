package com.yoocoos.bilipill.data

import android.text.Html
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.OkHttpClient
import okhttp3.Request
import org.json.JSONArray
import org.json.JSONObject
import java.net.URLEncoder
import java.security.MessageDigest
import java.util.TreeMap
import java.util.concurrent.TimeUnit
import kotlin.math.log10
import kotlin.math.max

class BiliApi {
    companion object {
        const val USER_AGENT =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36"
        const val REFERER = "https://www.bilibili.com/"

        private val MIXIN_KEY_ENC_TAB = intArrayOf(
            46, 47, 18, 2, 53, 8, 23, 32, 15, 50, 10, 31, 58, 3, 45, 35,
            27, 43, 5, 49, 33, 9, 42, 19, 29, 28, 14, 39, 12, 38, 41, 13,
            37, 48, 7, 16, 24, 55, 40, 61, 26, 17, 0, 1, 60, 51, 30, 4,
            22, 25, 54, 21, 56, 59, 6, 63, 57, 62, 11, 36, 20, 34, 44, 52
        )

        private val MUSIC_CATEGORY_KEYWORDS = listOf(
            "音乐", "翻唱", "演奏", "MV", "VOCALOID", "电音", "音乐现场", "音频"
        )
        private val POSITIVE_MUSIC_KEYWORDS = listOf(
            "纯音乐", "原曲", "原版", "无损", "hi-res", "hires", "flac", "ost", "bgm",
            "官方", "mv", "钢琴", "完整版", "歌词", "live", "主题曲", "片尾曲", "片头曲", "插曲", "伴奏"
        )
        private val NON_MUSIC_PENALTY_KEYWORDS = listOf(
            "解说", "拆解", "乐评", "reaction", "反应", "盘点", "教学", "教程", "鬼畜", "恶搞",
            "整活", "过审", "无码", "杂谈", "评测", "开箱", "吐槽", "科普", "配音", "广告", "切片"
        )
        private val LONG_PLAYLIST_INTENT_KEYWORDS = listOf(
            "歌单", "合集", "循环", "小时", "作业用", "学习", "助眠", "放松", "背景音", "bgm合集"
        )
    }

    val httpClient: OkHttpClient = OkHttpClient.Builder()
        .connectTimeout(12, TimeUnit.SECONDS)
        .readTimeout(15, TimeUnit.SECONDS)
        .build()

    private val noRedirectClient: OkHttpClient = OkHttpClient.Builder()
        .followRedirects(false)
        .followSslRedirects(false)
        .connectTimeout(8, TimeUnit.SECONDS)
        .readTimeout(8, TimeUnit.SECONDS)
        .build()

    @Volatile
    private var cookieHeader: String = ""

    @Volatile
    private var anonBuvid: String = ""

    @Volatile
    private var wbiMixinKey: String = ""

    @Volatile
    private var wbiFetchedAtMs: Long = 0L

    fun activeCookie(): String = cookieHeader.ifBlank { anonBuvid }

    fun setCookie(cookie: String) {
        cookieHeader = cookie.trim()
        wbiMixinKey = ""
        wbiFetchedAtMs = 0L
    }

    private fun ensureAnonBuvid() {
        if (cookieHeader.isNotBlank() || anonBuvid.isNotBlank()) return
        runCatching {
            val req = Request.Builder()
                .url("https://api.bilibili.com/x/frontend/finger/spi")
                .header("User-Agent", USER_AGENT)
                .header("Referer", REFERER)
                .build()
            httpClient.newCall(req).execute().use { resp ->
                if (!resp.isSuccessful) return
                val body = resp.body?.string() ?: return
                val data = JSONObject(body).optJSONObject("data") ?: return
                val b3 = data.optString("b_3", "")
                val b4 = data.optString("b_4", "")
                if (b3.isNotBlank()) {
                    anonBuvid = if (b4.isBlank()) "buvid3=$b3" else "buvid3=$b3; buvid4=$b4"
                }
            }
        }
    }

    private fun getJson(url: String, retryOn412: Boolean = true): JSONObject {
        ensureAnonBuvid()
        val builder = Request.Builder()
            .url(url)
            .header("User-Agent", USER_AGENT)
            .header("Referer", REFERER)
            .header("Origin", "https://www.bilibili.com")
            .header("Accept", "application/json, text/plain, */*")
            .header("Accept-Language", "zh-CN,zh;q=0.9")
        val ck = activeCookie()
        if (ck.isNotBlank()) builder.header("Cookie", ck)
        httpClient.newCall(builder.build()).execute().use { resp ->
            if (resp.code == 412 && retryOn412 && cookieHeader.isBlank()) {
                // Refresh anonymous buvid fingerprint and retry once on anti-bot 412
                anonBuvid = ""
                ensureAnonBuvid()
                return getJson(url, retryOn412 = false)
            }
            if (!resp.isSuccessful) {
                throw IllegalStateException(
                    if (resp.code == 412) "触发 B 站风控 (412)，登录 B 站账号可大幅避免" else "HTTP ${resp.code}"
                )
            }
            val body = resp.body?.string() ?: "{}"
            return JSONObject(body)
        }
    }

    suspend fun getNavUserInfo(): UserProfile = withContext(Dispatchers.IO) {
        val root = getJson("https://api.bilibili.com/x/web-interface/nav")
        val data = root.optJSONObject("data") ?: return@withContext UserProfile()
        extractWbiKey(data)
        if (!data.optBoolean("isLogin", false)) {
            return@withContext UserProfile()
        }
        UserProfile(
            isLoggedIn = true,
            mid = data.optLong("mid", 0L),
            name = data.optString("uname", ""),
            avatarUrl = normalizeImageUrl(data.optString("face", ""))
        )
    }

    data class QrSession(val url: String, val qrcodeKey: String)
    data class QrPoll(val status: String, val message: String, val cookieHeader: String = "")

    suspend fun generateQrCode(): QrSession = withContext(Dispatchers.IO) {
        val root = getJson("https://passport.bilibili.com/x/passport-login/web/qrcode/generate")
        val data = root.optJSONObject("data") ?: throw IllegalStateException("无法获取登录二维码")
        QrSession(
            url = data.optString("url", ""),
            qrcodeKey = data.optString("qrcode_key", "")
        )
    }

    suspend fun pollQrCode(qrcodeKey: String): QrPoll = withContext(Dispatchers.IO) {
        val url = "https://passport.bilibili.com/x/passport-login/web/qrcode/poll?qrcode_key=${encodeUri(qrcodeKey)}"
        val req = Request.Builder()
            .url(url)
            .header("User-Agent", USER_AGENT)
            .header("Referer", REFERER)
            .build()
        httpClient.newCall(req).execute().use { resp ->
            val body = resp.body?.string() ?: "{}"
            val data = JSONObject(body).optJSONObject("data") ?: return@withContext QrPoll("error", "响应异常")
            val code = data.optInt("code", -1)
            val msg = data.optString("message", "")
            when (code) {
                86101 -> QrPoll("waiting", "等待在 B 站 App 中确认登录")
                86090 -> QrPoll("scanned", "已识别，请在 B 站 App 点击「确认登录」")
                86038 -> QrPoll("expired", "二维码已过期，请点刷新")
                0 -> {
                    val cookies = linkedMapOf<String, String>()
                    for (sc in resp.headers("Set-Cookie")) {
                        val first = sc.substringBefore(';').trim()
                        val eq = first.indexOf('=')
                        if (eq > 0) {
                            cookies[first.substring(0, eq).trim()] = first.substring(eq + 1).trim()
                        }
                    }
                    // Also parse callback URL params as backup
                    val cbUrl = data.optString("url", "")
                    if (cbUrl.contains("?")) {
                        cbUrl.substringAfter('?').split('&').forEach { pair ->
                            val eq = pair.indexOf('=')
                            if (eq > 0) {
                                val k = pair.substring(0, eq)
                                val v = java.net.URLDecoder.decode(pair.substring(eq + 1), "UTF-8")
                                if (k in listOf("SESSDATA", "bili_jct", "DedeUserID", "DedeUserID__ckMd5")) {
                                    cookies.putIfAbsent(k, v)
                                }
                            }
                        }
                    }
                    val header = cookies.entries.joinToString("; ") { "${it.key}=${it.value}" }
                    QrPoll("success", "登录成功", header)
                }
                else -> QrPoll("error", msg.ifBlank { "状态码 $code" })
            }
        }
    }

    private fun extractWbiKey(data: JSONObject) {
        val wbiImg = data.optJSONObject("wbi_img") ?: return
        val imgUrl = wbiImg.optString("img_url", "")
        val subUrl = wbiImg.optString("sub_url", "")
        if (imgUrl.isBlank() || subUrl.isBlank()) return
        val raw = extractKey(imgUrl) + extractKey(subUrl)
        if (raw.length < 64) return
        val sb = StringBuilder(32)
        for (i in 0 until 32) {
            val idx = MIXIN_KEY_ENC_TAB[i]
            if (idx < raw.length) sb.append(raw[idx])
        }
        wbiMixinKey = sb.toString()
        wbiFetchedAtMs = System.currentTimeMillis()
    }

    private fun extractKey(url: String): String {
        val file = url.substringAfterLast('/')
        return file.substringBefore('.')
    }

    private fun ensureWbiKey() {
        if (wbiMixinKey.isNotBlank() && System.currentTimeMillis() - wbiFetchedAtMs < 8 * 3600 * 1000L) return
        runCatching {
            val root = getJson("https://api.bilibili.com/x/web-interface/nav")
            root.optJSONObject("data")?.let { extractWbiKey(it) }
        }
    }

    private fun signWbiQuery(params: Map<String, String>): String {
        val sorted = TreeMap<String, String>(params)
        sorted["wts"] = (System.currentTimeMillis() / 1000L).toString()
        val filterRegex = Regex("[!'()*]")
        val query = sorted.entries.joinToString("&") { (k, v) ->
            val clean = v.replace(filterRegex, "")
            "${encodeUri(k)}=${encodeUri(clean)}"
        }
        val md5 = MessageDigest.getInstance("MD5")
            .digest((query + wbiMixinKey).toByteArray(Charsets.UTF_8))
            .joinToString("") { "%02x".format(it) }
        return "$query&w_rid=$md5"
    }

    private fun encodeUri(s: String): String =
        URLEncoder.encode(s, "UTF-8").replace("+", "%20")

    suspend fun parseInput(rawInput: String): PlaylistSource? = withContext(Dispatchers.IO) {
        var text = rawInput.trim()
        if (text.isBlank()) return@withContext null

        // Expand b23.tv short URL
        val shortMatch = Regex("https?://b23\\.tv/[0-9A-Za-z]+", RegexOption.IGNORE_CASE).find(text)
        if (shortMatch != null) {
            val expanded = resolveShortUrl(shortMatch.value)
            if (!expanded.isNullOrBlank()) text = expanded
        }

        val spaceMid = Regex("space\\.bilibili\\.com/(\\d+)", RegexOption.IGNORE_CASE)
            .find(text)?.groupValues?.get(1)?.toLongOrNull() ?: 0L

        // Season
        Regex("/lists/(\\d+)[^\\s]*[?&]type=season", RegexOption.IGNORE_CASE).find(text)?.let {
            return@withContext PlaylistSource(PlaylistSourceType.SEASON, it.groupValues[1].toLong(), spaceMid)
        }
        Regex("collectiondetail[^\\s]*[?&]sid=(\\d+)", RegexOption.IGNORE_CASE).find(text)?.let {
            return@withContext PlaylistSource(PlaylistSourceType.SEASON, it.groupValues[1].toLong(), spaceMid)
        }
        Regex("[?&]season_id=(\\d+)", RegexOption.IGNORE_CASE).find(text)?.let {
            return@withContext PlaylistSource(PlaylistSourceType.SEASON, it.groupValues[1].toLong(), spaceMid)
        }

        // Series
        Regex("/lists/(\\d+)[^\\s]*[?&]type=series", RegexOption.IGNORE_CASE).find(text)?.let {
            return@withContext PlaylistSource(PlaylistSourceType.SERIES, it.groupValues[1].toLong(), spaceMid)
        }
        Regex("seriesdetail[^\\s]*[?&]sid=(\\d+)", RegexOption.IGNORE_CASE).find(text)?.let {
            return@withContext PlaylistSource(PlaylistSourceType.SERIES, it.groupValues[1].toLong(), spaceMid)
        }
        Regex("[?&]series_id=(\\d+)", RegexOption.IGNORE_CASE).find(text)?.let {
            return@withContext PlaylistSource(PlaylistSourceType.SERIES, it.groupValues[1].toLong(), spaceMid)
        }
        Regex("/lists/(\\d+)", RegexOption.IGNORE_CASE).find(text)?.let {
            return@withContext PlaylistSource(PlaylistSourceType.SEASON, it.groupValues[1].toLong(), spaceMid)
        }

        // Favorite
        Regex("(?:fid|media_id)=(\\d+)", RegexOption.IGNORE_CASE).find(text)?.let {
            return@withContext PlaylistSource(PlaylistSourceType.FAVORITE, it.groupValues[1].toLong(), spaceMid)
        }
        Regex("/ml(\\d+)", RegexOption.IGNORE_CASE).find(text)?.let {
            return@withContext PlaylistSource(PlaylistSourceType.FAVORITE, it.groupValues[1].toLong(), spaceMid)
        }

        // Video BV
        Regex("\\b(BV[0-9A-Za-z]{10})\\b").find(text)?.let { bv ->
            val p = Regex("[?&]p=(\\d+)", RegexOption.IGNORE_CASE)
                .find(text)?.groupValues?.get(1)?.toIntOrNull()?.takeIf { it > 0 }
            return@withContext PlaylistSource(PlaylistSourceType.VIDEO, bvid = bv.groupValues[1], startPage = p)
        }

        // Bare numeric ID -> Favorite folder
        text.toLongOrNull()?.takeIf { it > 0 }?.let {
            return@withContext PlaylistSource(PlaylistSourceType.FAVORITE, id = it)
        }

        null
    }

    private fun resolveShortUrl(shortUrl: String): String? = runCatching {
        val req = Request.Builder().url(shortUrl).header("User-Agent", USER_AGENT).build()
        noRedirectClient.newCall(req).execute().use { resp ->
            resp.header("Location")
        }
    }.getOrNull()

    suspend fun getUserFavFolders(mid: Long): List<FavFolder> = withContext(Dispatchers.IO) {
        val result = mutableListOf<FavFolder>()
        val seen = mutableSetOf<String>()

        // Created folders
        runCatching {
            val root = getJson("https://api.bilibili.com/x/v3/fav/folder/created/list-all?up_mid=$mid")
            val list = root.optJSONObject("data")?.optJSONArray("list") ?: JSONArray()
            for (i in 0 until list.length()) {
                val item = list.optJSONObject(i) ?: continue
                val id = item.optLong("id", 0L)
                if (id > 0 && seen.add("fav:$id")) {
                    result.add(
                        FavFolder(
                            id = id,
                            mid = mid,
                            sourceType = PlaylistSourceType.FAVORITE,
                            title = item.optString("title", "未命名收藏夹"),
                            mediaCount = item.optInt("media_count", 0),
                            isCollected = false
                        )
                    )
                }
            }
        }

        // Subscribed folders (11) and seasons (21)
        runCatching {
            val root = getJson("https://api.bilibili.com/x/v3/fav/folder/collected/list?up_mid=$mid&pn=1&ps=50&platform=web")
            val list = root.optJSONObject("data")?.optJSONArray("list") ?: JSONArray()
            for (i in 0 until list.length()) {
                val item = list.optJSONObject(i) ?: continue
                val type = item.optInt("type", 11)
                if (type != 11 && type != 21) continue
                val id = item.optLong("id", 0L)
                val sourceType = if (type == 21) PlaylistSourceType.SEASON else PlaylistSourceType.FAVORITE
                val upMid = item.optJSONObject("upper")?.optLong("mid", 0L) ?: 0L
                if (id > 0 && seen.add("$sourceType:$id")) {
                    val rawTitle = item.optString("title", if (type == 21) "订阅合集" else "订阅收藏夹")
                    result.add(
                        FavFolder(
                            id = id,
                            mid = upMid,
                            sourceType = sourceType,
                            title = rawTitle + if (type == 21) " (合集)" else " (订阅)",
                            mediaCount = item.optInt("media_count", 0),
                            isCollected = true
                        )
                    )
                }
            }
        }
        result
    }

    suspend fun loadPlaylist(source: PlaylistSource): PlaylistLoadResult = withContext(Dispatchers.IO) {
        when (source.type) {
            PlaylistSourceType.FAVORITE -> loadFavorite(source.id)
            PlaylistSourceType.SEASON -> loadSeason(source.id, source.mid)
            PlaylistSourceType.SERIES -> loadSeries(source.id, source.mid)
            PlaylistSourceType.VIDEO -> loadVideoOrMultiP(source.bvid, source.startPage)
        }
    }

    private fun loadFavorite(mediaId: Long, maxPages: Int = 20): PlaylistLoadResult {
        val tracks = mutableListOf<TrackItem>()
        var title = "收藏夹 $mediaId"
        for (pn in 1..maxPages) {
            val root = getJson("https://api.bilibili.com/x/v3/fav/resource/list?media_id=$mediaId&pn=$pn&ps=20&platform=web")
            val code = root.optInt("code", -1)
            if (code != 0) {
                val msg = root.optString("message", "无法访问该收藏夹")
                throw IllegalStateException(
                    if (code == -403) "该收藏夹为私密收藏夹，请先登录 B 站" else "获取收藏夹失败：$msg ($code)"
                )
            }
            val data = root.optJSONObject("data") ?: break
            if (pn == 1) {
                data.optJSONObject("info")?.optString("title", "")?.takeIf { it.isNotBlank() }?.let { title = it }
            }
            val medias = data.optJSONArray("medias") ?: break
            appendMediaItems(medias, tracks)
            if (!data.optBoolean("has_more", false)) break
        }
        return PlaylistLoadResult(title, tracks)
    }

    private fun loadSeason(seasonId: Long, mid: Long, maxPages: Int = 15): PlaylistLoadResult {
        runCatching {
            val tracks = mutableListOf<TrackItem>()
            var title = "合集 $seasonId"
            for (pn in 1..maxPages) {
                val root = getJson("https://api.bilibili.com/x/space/fav/season/list?season_id=$seasonId&pn=$pn&ps=20")
                if (root.optInt("code", -1) != 0) break
                val data = root.optJSONObject("data") ?: break
                if (pn == 1) {
                    data.optJSONObject("info")?.optString("title", "")?.takeIf { it.isNotBlank() }?.let { title = it }
                }
                val medias = data.optJSONArray("medias") ?: break
                val before = tracks.size
                appendMediaItems(medias, tracks)
                if (medias.length() < 20 || tracks.size == before) break
            }
            if (tracks.isNotEmpty()) return PlaylistLoadResult(title, tracks)
        }

        val fallbackTracks = mutableListOf<TrackItem>()
        var fallbackTitle = "合集 $seasonId"
        for (pn in 1..maxPages) {
            val root = getJson(
                "https://api.bilibili.com/x/polymer/web-space/seasons_archives_list?mid=$mid&season_id=$seasonId&sort_reverse=false&page_num=$pn&page_size=30"
            )
            val code = root.optInt("code", -1)
            if (code != 0) throw IllegalStateException("获取合集失败：${root.optString("message")} ($code)")
            val data = root.optJSONObject("data") ?: break
            if (pn == 1) {
                data.optJSONObject("meta")?.optString("name", "")?.takeIf { it.isNotBlank() }?.let { fallbackTitle = it }
            }
            val archives = data.optJSONArray("archives") ?: break
            appendArchiveItems(archives, fallbackTracks)
            if (archives.length() < 30) break
        }
        return PlaylistLoadResult(fallbackTitle, fallbackTracks)
    }

    private fun loadSeries(seriesId: Long, initialMid: Long, maxPages: Int = 15): PlaylistLoadResult {
        var title = "系列 $seriesId"
        var mid = initialMid
        runCatching {
            val meta = getJson("https://api.bilibili.com/x/series/series?series_id=$seriesId")
                .optJSONObject("data")?.optJSONObject("meta")
            if (meta != null) {
                meta.optString("name", "").takeIf { it.isNotBlank() }?.let { title = it }
                if (mid <= 0) mid = meta.optLong("mid", 0L)
            }
        }
        if (mid <= 0) throw IllegalStateException("系列链接缺少 UP 主 UID，请粘贴完整链接")

        val tracks = mutableListOf<TrackItem>()
        for (pn in 1..maxPages) {
            val root = getJson(
                "https://api.bilibili.com/x/series/archives?mid=$mid&series_id=$seriesId&only_normal=true&sort=desc&pn=$pn&ps=30"
            )
            val code = root.optInt("code", -1)
            if (code != 0) throw IllegalStateException("获取系列失败：${root.optString("message")} ($code)")
            val archives = root.optJSONObject("data")?.optJSONArray("archives") ?: break
            appendArchiveItems(archives, tracks)
            if (archives.length() < 30) break
        }
        return PlaylistLoadResult(title, tracks)
    }

    private fun loadVideoOrMultiP(bvid: String, startPage: Int?): PlaylistLoadResult {
        val root = getJson("https://api.bilibili.com/x/web-interface/view?bvid=${encodeUri(bvid)}")
        val code = root.optInt("code", -1)
        if (code != 0) throw IllegalStateException("获取视频失败：${root.optString("message")} ($code)")
        val data = root.optJSONObject("data") ?: throw IllegalStateException("视频数据为空")

        val videoTitle = data.optString("title", bvid)
        val aid = data.optLong("aid", 0L)
        val realBvid = data.optString("bvid", bvid)
        val cover = normalizeImageUrl(data.optString("pic", ""))
        val author = data.optJSONObject("owner")?.optString("name", "") ?: ""

        // Case 1: Multi-P video
        val pages = data.optJSONArray("pages")
        if (pages != null && pages.length() > 1) {
            val tracks = mutableListOf<TrackItem>()
            for (i in 0 until pages.length()) {
                val pg = pages.optJSONObject(i) ?: continue
                val pNum = pg.optInt("page", i + 1)
                val part = pg.optString("part", "")
                val cid = pg.optLong("cid", 0L)
                val dur = pg.optInt("duration", 0)
                val label = if (part.isBlank()) "P$pNum $videoTitle" else "P$pNum $part"
                tracks.add(TrackItem(realBvid, aid, cid, label, author, cover, dur))
            }
            val startIdx = startPage?.let { (it - 1).coerceIn(0, tracks.lastIndex) } ?: 0
            return PlaylistLoadResult(videoTitle, tracks, startIdx)
        }

        // Case 2: Single-P inside ugc_season
        val season = data.optJSONObject("ugc_season")
        val sections = season?.optJSONArray("sections")
        if (season != null && sections != null) {
            val seasonTitle = season.optString("title", "").ifBlank { videoTitle }
            val tracks = mutableListOf<TrackItem>()
            for (si in 0 until sections.length()) {
                val eps = sections.optJSONObject(si)?.optJSONArray("episodes") ?: continue
                for (ei in 0 until eps.length()) {
                    val ep = eps.optJSONObject(ei) ?: continue
                    val epBvid = ep.optString("bvid", "")
                    if (epBvid.isBlank()) continue
                    val arc = ep.optJSONObject("arc")
                    val epTitle = ep.optString("title", "").ifBlank { arc?.optString("title", "") ?: epBvid }
                    val epCover = arc?.optString("pic", "")?.takeIf { it.isNotBlank() }?.let { normalizeImageUrl(it) } ?: cover
                    val epAuthor = arc?.optJSONObject("author")?.optString("name", "")?.takeIf { it.isNotBlank() } ?: author
                    val epDur = arc?.optInt("duration", 0) ?: 0
                    tracks.add(
                        TrackItem(
                            bvid = epBvid,
                            aid = ep.optLong("aid", 0L),
                            cid = ep.optLong("cid", 0L),
                            title = epTitle,
                            author = epAuthor,
                            coverUrl = epCover,
                            durationSeconds = epDur
                        )
                    )
                }
            }
            if (tracks.size > 1) {
                val idx = tracks.indexOfFirst { it.bvid.equals(realBvid, ignoreCase = true) }.coerceAtLeast(0)
                return PlaylistLoadResult(seasonTitle, tracks, idx)
            }
        }

        // Case 3: Plain single video
        return PlaylistLoadResult(
            title = "单曲",
            tracks = listOf(
                TrackItem(
                    bvid = realBvid,
                    aid = aid,
                    cid = data.optLong("cid", 0L),
                    title = videoTitle,
                    author = author,
                    coverUrl = cover,
                    durationSeconds = data.optInt("duration", 0)
                )
            )
        )
    }

    private fun appendMediaItems(medias: JSONArray, tracks: MutableList<TrackItem>) {
        for (i in 0 until medias.length()) {
            val item = medias.optJSONObject(i) ?: continue
            val attr = item.optInt("attr", 0)
            val title = item.optString("title", "")
            val bvid = item.optString("bvid", "")
            if (attr == 9 || bvid.isBlank() || title == "已失效视频") continue
            tracks.add(
                TrackItem(
                    bvid = bvid,
                    aid = item.optLong("id", 0L),
                    cid = item.optJSONObject("ugc")?.optLong("first_cid", 0L) ?: 0L,
                    title = title,
                    author = item.optJSONObject("upper")?.optString("name", "") ?: "",
                    coverUrl = normalizeImageUrl(item.optString("cover", "")),
                    durationSeconds = item.optInt("duration", 0)
                )
            )
        }
    }

    private fun appendArchiveItems(archives: JSONArray, tracks: MutableList<TrackItem>) {
        for (i in 0 until archives.length()) {
            val item = archives.optJSONObject(i) ?: continue
            val bvid = item.optString("bvid", "")
            val title = item.optString("title", "")
            if (bvid.isBlank() || title == "已失效视频") continue
            tracks.add(
                TrackItem(
                    bvid = bvid,
                    aid = item.optLong("aid", 0L),
                    cid = 0L,
                    title = title,
                    author = "",
                    coverUrl = normalizeImageUrl(item.optString("pic", "")),
                    durationSeconds = item.optInt("duration", 0)
                )
            )
        }
    }

    suspend fun searchVideos(
        keyword: String,
        limit: Int = 10,
        musicOnly: Boolean = false,
        smartRank: Boolean = true
    ): List<TrackItem> = withContext(Dispatchers.IO) {
        val kw = keyword.trim()
        if (kw.isBlank()) return@withContext emptyList()
        val safeLimit = limit.coerceIn(1, 20)
        val fetchSize = (if (smartRank) max(safeLimit, 15) else safeLimit).coerceIn(1, 20)

        ensureWbiKey()
        val params = mutableMapOf(
            "search_type" to "video",
            "keyword" to kw,
            "page" to "1",
            "page_size" to fetchSize.toString()
        )
        if (musicOnly) params["tids"] = "3"

        var parsed = runCatching {
            val url = if (wbiMixinKey.isNotBlank()) {
                "https://api.bilibili.com/x/web-interface/wbi/search/type?${signWbiQuery(params)}"
            } else {
                "https://api.bilibili.com/x/web-interface/search/type?search_type=video&keyword=${encodeUri(kw)}&page=1&page_size=$fetchSize${if (musicOnly) "&tids=3" else ""}"
            }
            parseSearchResults(getJson(url), fetchSize)
        }.getOrDefault(emptyList())

        if (parsed.isEmpty()) {
            parsed = parseSearchResults(
                getJson("https://api.bilibili.com/x/web-interface/search/type?search_type=video&keyword=${encodeUri(kw)}&page=1&page_size=$fetchSize${if (musicOnly) "&tids=3" else ""}"),
                fetchSize
            )
        }

        if (!smartRank || parsed.size <= 1) return@withContext parsed.take(safeLimit)
        rankTracksForMusic(parsed, kw).take(safeLimit)
    }

    private fun parseSearchResults(root: JSONObject, limit: Int): List<TrackItem> {
        if (root.optInt("code", -1) != 0) return emptyList()
        val arr = root.optJSONObject("data")?.optJSONArray("result") ?: return emptyList()
        val list = mutableListOf<TrackItem>()
        for (i in 0 until arr.length()) {
            if (list.size >= limit) break
            val item = arr.optJSONObject(i) ?: continue
            val bvid = item.optString("bvid", "")
            if (bvid.isBlank()) continue
            val rawTitle = item.optString("title", "")
            val cleanTitle = Html.fromHtml(rawTitle.replace(Regex("<[^>]+>"), ""), Html.FROM_HTML_MODE_LEGACY).toString().trim()
            val durStr = item.optString("duration", "")
            val durSec = parseDurationText(durStr)
            list.add(
                TrackItem(
                    bvid = bvid,
                    aid = item.optLong("aid", 0L),
                    cid = 0L,
                    title = cleanTitle.ifBlank { bvid },
                    author = item.optString("author", ""),
                    coverUrl = normalizeImageUrl(item.optString("pic", "")),
                    durationSeconds = durSec,
                    playCount = item.optLong("play", 0L),
                    typeName = item.optString("typename", "")
                )
            )
        }
        return list
    }

    private fun rankTracksForMusic(tracks: List<TrackItem>, query: String): List<TrackItem> {
        val qLower = query.lowercase()
        val wantsLong = LONG_PLAYLIST_INTENT_KEYWORDS.any { qLower.contains(it) }
        return tracks.mapIndexed { idx, t -> t to scoreTrack(t, qLower, wantsLong, idx) }
            .sortedByDescending { it.second }
            .map { it.first }
    }

    private fun scoreTrack(track: TrackItem, qLower: String, wantsLong: Boolean, idx: Int): Double {
        var score = max(0.0, 12.0 - idx * 0.8)
        val tLower = track.title.lowercase()
        val cat = track.typeName

        if (cat.isNotBlank()) {
            if (cat.contains("乐评") || cat.contains("鬼畜") || cat.contains("搞笑")) score -= 35.0
            else if (MUSIC_CATEGORY_KEYWORDS.any { cat.contains(it, ignoreCase = true) }) score += 28.0
        }

        var posHits = 0
        for (kw in POSITIVE_MUSIC_KEYWORDS) {
            if (tLower.contains(kw)) {
                posHits++
                if (posHits >= 3) break
            }
        }
        score += posHits * 10.0

        for (bad in NON_MUSIC_PENALTY_KEYWORDS) {
            if (tLower.contains(bad) && !qLower.contains(bad)) score -= 48.0
        }

        val dur = track.durationSeconds
        if (dur > 0) {
            if (wantsLong) {
                if (dur >= 600) score += 16.0 else if (dur < 120) score -= 10.0
            } else {
                when {
                    dur in 90..480 -> score += 14.0
                    dur < 45 -> score -= 24.0
                    dur > 1800 -> score -= 8.0
                }
            }
        }

        if (track.playCount > 0) {
            score += log10(track.playCount + 1.0) * 3.5
        }
        return score
    }

    suspend fun getAudioStreamUrls(track: TrackItem): Pair<Long, List<String>> = withContext(Dispatchers.IO) {
        val cid = if (track.cid > 0) track.cid else fetchFirstCid(track.bvid)
        ensureWbiKey()

        val wbiUrls = runCatching {
            val params = mapOf(
                "bvid" to track.bvid,
                "cid" to cid.toString(),
                "fnval" to "16",
                "fnver" to "0",
                "fourk" to "1"
            )
            val url = if (wbiMixinKey.isNotBlank()) {
                "https://api.bilibili.com/x/player/wbi/playurl?${signWbiQuery(params)}"
            } else {
                "https://api.bilibili.com/x/player/playurl?bvid=${track.bvid}&cid=$cid&fnval=16&fnver=0&fourk=1"
            }
            extractBestAudioUrls(getJson(url))
        }.getOrDefault(emptyList())

        if (wbiUrls.isNotEmpty()) return@withContext cid to wbiUrls

        val fallback = extractBestAudioUrls(
            getJson("https://api.bilibili.com/x/player/playurl?bvid=${track.bvid}&cid=$cid&fnval=16&fnver=0&fourk=1")
        )
        if (fallback.isEmpty()) throw IllegalStateException("未找到可用的纯音频流")
        cid to fallback
    }

    private fun fetchFirstCid(bvid: String): Long {
        // Primary: /x/player/pagelist is much lighter and far less prone to 412 than /x/web-interface/view
        runCatching {
            val root = getJson("https://api.bilibili.com/x/player/pagelist?bvid=${encodeUri(bvid)}")
            val arr = root.optJSONArray("data")
            if (arr != null && arr.length() > 0) {
                val cid = arr.optJSONObject(0)?.optLong("cid", 0L) ?: 0L
                if (cid > 0L) return cid
            }
        }

        val data = getJson("https://api.bilibili.com/x/web-interface/view?bvid=${encodeUri(bvid)}")
            .optJSONObject("data") ?: throw IllegalStateException("无法获取视频信息")
        val cid = data.optLong("cid", 0L)
        if (cid > 0) return cid
        val pages = data.optJSONArray("pages")
        if (pages != null && pages.length() > 0) {
            return pages.optJSONObject(0)?.optLong("cid", 0L) ?: 0L
        }
        throw IllegalStateException("无法获取视频分P信息")
    }

    private fun extractBestAudioUrls(root: JSONObject): List<String> {
        val audioArr = root.optJSONObject("data")
            ?.optJSONObject("dash")
            ?.optJSONArray("audio") ?: return emptyList()

        val candidates = mutableListOf<Pair<Int, List<String>>>()
        for (i in 0 until audioArr.length()) {
            val item = audioArr.optJSONObject(i) ?: continue
            val mime = item.optString("mimeType", "")
            if (mime.isNotBlank() && !mime.contains("mp4", ignoreCase = true)) continue
            val bw = item.optInt("bandwidth", 0)
            val urls = mutableListOf<String>()
            val base = item.optString("baseUrl", "").ifBlank { item.optString("base_url", "") }
            if (base.isNotBlank()) urls.add(base)
            val backups = item.optJSONArray("backupUrl") ?: item.optJSONArray("backup_url")
            if (backups != null) {
                for (j in 0 until backups.length()) {
                    backups.optString(j, "").takeIf { it.isNotBlank() }?.let { urls.add(it) }
                }
            }
            if (urls.isNotEmpty()) candidates.add(bw to urls.distinct())
        }
        return candidates.maxByOrNull { it.first }?.second ?: emptyList()
    }

    private fun parseDurationText(text: String): Int {
        if (text.isBlank()) return 0
        var total = 0
        for (p in text.trim().split(':')) {
            val v = p.toIntOrNull() ?: return 0
            total = total * 60 + v
        }
        return total
    }

    private fun normalizeImageUrl(url: String): String {
        val u = url.trim()
        return when {
            u.isBlank() -> ""
            u.startsWith("//") -> "https:$u"
            u.startsWith("http://", ignoreCase = true) -> "https://" + u.substring(7)
            else -> u
        }
    }
}
