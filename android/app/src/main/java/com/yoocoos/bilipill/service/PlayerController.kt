package com.yoocoos.bilipill.service

import android.content.ComponentName
import android.content.Context
import android.media.AudioManager
import android.net.Uri
import androidx.media3.common.MediaItem
import androidx.media3.common.MediaMetadata
import androidx.media3.common.Player
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.session.MediaController
import androidx.media3.session.SessionToken
import com.yoocoos.bilipill.data.AppSettings
import com.yoocoos.bilipill.data.AppThemeMode
import com.yoocoos.bilipill.data.BiliApi
import com.yoocoos.bilipill.data.FavFolder
import com.yoocoos.bilipill.data.PlayMode
import com.yoocoos.bilipill.data.PlaylistSource
import com.yoocoos.bilipill.data.PlaylistSourceType
import com.yoocoos.bilipill.data.SettingsStore
import com.yoocoos.bilipill.data.TrackItem
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.net.Inet4Address
import java.net.NetworkInterface
import kotlin.math.roundToInt
import kotlin.random.Random

data class PlayerUiState(
    val settings: AppSettings = AppSettings(),
    val folders: List<FavFolder> = emptyList(),
    val tracks: List<TrackItem> = emptyList(),
    val currentIndex: Int = -1,
    val searchQuery: String = "",
    val searchResults: List<TrackItem> = emptyList(),
    val isSearching: Boolean = false,
    val showingSearchTab: Boolean = false,
    val isPlaying: Boolean = false,
    val isLoading: Boolean = false,
    val positionMs: Long = 0L,
    val durationMs: Long = 0L,
    val statusNotice: String = "",
    val apiRunning: Boolean = false,
    val localIp: String = "127.0.0.1"
) {
    val currentTrack: TrackItem?
        get() = tracks.getOrNull(currentIndex)

    val progress: Float
        get() = if (durationMs > 0L) (positionMs.toFloat() / durationMs.toFloat()).coerceIn(0f, 1f) else 0f

    fun isInQueue(track: TrackItem): Boolean = tracks.any {
        it.bvid.equals(track.bvid, ignoreCase = true) &&
            (track.cid <= 0L || it.cid <= 0L || it.cid == track.cid)
    }
}

class PlayerController(private val appContext: Context) {
    val api = BiliApi()
    private val store = SettingsStore(appContext)
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private val audioManager = appContext.getSystemService(Context.AUDIO_SERVICE) as AudioManager

    private val _state = MutableStateFlow(PlayerUiState(settings = store.load()))
    val state: StateFlow<PlayerUiState> = _state.asStateFlow()

    @Volatile
    private var exoPlayer: ExoPlayer? = null
    private var sessionController: MediaController? = null
    private var playJob: Job? = null
    private var noticeJob: Job? = null
    private var consecutiveErrors = 0
    private var pendingBackupUrls: List<String> = emptyList()
    private var currentMediaMetadata: MediaMetadata? = null

    private val remoteServer = RemoteControlServer(this)

    init {
        val cfg = _state.value.settings
        if (cfg.cookieHeader.isNotBlank()) {
            api.setCookie(cfg.cookieHeader)
        }
        ensureServiceStarted()
        if (cfg.apiEnabled) {
            setRemoteApiEnabled(true, persist = false)
        }
        startProgressLoop()
        scope.launch { bootstrap() }
    }

    private fun ensureServiceStarted() {
        runCatching {
            val token = SessionToken(appContext, ComponentName(appContext, BiliPlaybackService::class.java))
            val future = MediaController.Builder(appContext, token).buildAsync()
            future.addListener({
                runCatching { sessionController = future.get() }
            }, appContext.mainExecutor)
        }
    }

    internal fun attachExoPlayer(player: ExoPlayer) {
        exoPlayer = player
    }

    internal fun detachExoPlayer() {
        exoPlayer = null
    }

    private fun startProgressLoop() {
        scope.launch {
            while (isActive) {
                val p = exoPlayer
                if (p != null) {
                    val pos = p.currentPosition.coerceAtLeast(0L)
                    val dur = p.duration.takeIf { it > 0L }
                        ?: ((_state.value.currentTrack?.durationSeconds ?: 0) * 1000L)
                    if (pos != _state.value.positionMs || dur != _state.value.durationMs) {
                        _state.update { it.copy(positionMs = pos, durationMs = dur) }
                    }
                }
                delay(400L)
            }
        }
    }

    private suspend fun bootstrap() {
        val cfg = _state.value.settings
        if (cfg.cookieHeader.isNotBlank()) {
            runCatching {
                val profile = api.getNavUserInfo()
                if (profile.isLoggedIn) {
                    updateSettings {
                        it.copy(
                            userMid = profile.mid,
                            userName = profile.name,
                            userAvatarUrl = profile.avatarUrl
                        )
                    }
                    refreshFolders()
                } else {
                    logout()
                }
            }
        }

        val (savedQueueTitle, savedQueueTracks) = store.loadQueue()
        if (savedQueueTracks.isNotEmpty()) {
            val idx = savedQueueTracks.indexOfFirst {
                it.bvid == cfg.lastBvid && (cfg.lastCid <= 0L || it.cid == cfg.lastCid)
            }.takeIf { it >= 0 }
                ?: savedQueueTracks.indexOfFirst { it.bvid == cfg.lastBvid }.takeIf { it >= 0 }
                ?: 0
            if (savedQueueTitle.isNotBlank() && cfg.currentFavTitle.isBlank()) {
                updateSettings { it.copy(currentFavTitle = savedQueueTitle) }
            }
            _state.update { it.copy(tracks = savedQueueTracks, currentIndex = idx) }
        } else {
            val saved = buildSavedSource(_state.value.settings)
            if (saved != null) {
                loadPlaylistSource(saved, autoPlay = false, restoreLastTrack = true)
            }
        }
    }

    private fun persistCurrentQueue() {
        val st = _state.value
        store.saveQueue(st.tracks, st.settings.currentFavTitle.ifBlank { "我的播放列表" })
    }

    private fun buildSavedSource(cfg: AppSettings): PlaylistSource? {
        return if (cfg.currentSourceType == PlaylistSourceType.VIDEO) {
            cfg.currentSourceBvid.takeIf { it.isNotBlank() }?.let {
                PlaylistSource(type = PlaylistSourceType.VIDEO, bvid = it)
            }
        } else {
            cfg.currentFavId.takeIf { it > 0L }?.let {
                PlaylistSource(type = cfg.currentSourceType, id = it, mid = cfg.currentSourceMid)
            }
        }
    }

    fun showNotice(msg: String) {
        noticeJob?.cancel()
        _state.update { it.copy(statusNotice = msg) }
        if (msg.isNotBlank()) {
            noticeJob = scope.launch {
                delay(2800L)
                _state.update { it.copy(statusNotice = "") }
            }
        }
    }

    private fun updateSettings(transform: (AppSettings) -> AppSettings) {
        val updated = transform(_state.value.settings)
        store.save(updated)
        _state.update { it.copy(settings = updated) }
    }

    fun setThemeMode(mode: AppThemeMode) {
        updateSettings { it.copy(themeMode = mode) }
    }

    fun cyclePlayMode() {
        val next = when (_state.value.settings.playMode) {
            PlayMode.SEQUENTIAL -> PlayMode.SHUFFLE
            PlayMode.SHUFFLE -> PlayMode.REPEAT_ONE
            PlayMode.REPEAT_ONE -> PlayMode.SEQUENTIAL
        }
        setPlayMode(next)
    }

    fun setPlayMode(mode: PlayMode) {
        updateSettings { it.copy(playMode = mode) }
        showNotice("播放模式：${mode.label}")
    }

    fun setRemoteApiEnabled(enabled: Boolean, persist: Boolean = true) {
        val port = _state.value.settings.apiPort
        if (enabled) {
            val started = remoteServer.start(port)
            val ip = detectLocalIp()
            _state.update { it.copy(apiRunning = started, localIp = ip) }
            if (persist) {
                updateSettings { it.copy(apiEnabled = started) }
                showNotice(if (started) "AI 远程接口已开启：$ip:$port" else "端口 $port 启动失败")
            }
        } else {
            remoteServer.stop()
            _state.update { it.copy(apiRunning = false) }
            if (persist) {
                updateSettings { it.copy(apiEnabled = false) }
                showNotice("AI 远程接口已关闭")
            }
        }
    }

    fun getVolumePercent(): Int {
        val max = audioManager.getStreamMaxVolume(AudioManager.STREAM_MUSIC).coerceAtLeast(1)
        val cur = audioManager.getStreamVolume(AudioManager.STREAM_MUSIC)
        return ((cur.toDouble() / max.toDouble()) * 100.0).roundToInt().coerceIn(0, 100)
    }

    fun setVolumePercent(percent: Int): Int {
        val clamped = percent.coerceIn(0, 100)
        val max = audioManager.getStreamMaxVolume(AudioManager.STREAM_MUSIC).coerceAtLeast(1)
        val target = ((clamped / 100.0) * max).roundToInt().coerceIn(0, max)
        audioManager.setStreamVolume(AudioManager.STREAM_MUSIC, target, 0)
        return getVolumePercent()
    }

    fun adjustVolumeDelta(deltaPercent: Int): Int = setVolumePercent(getVolumePercent() + deltaPercent)

    suspend fun completeWebLogin(cookieHeader: String): Boolean {
        api.setCookie(cookieHeader)
        return runCatching {
            val profile = api.getNavUserInfo()
            if (profile.isLoggedIn) {
                updateSettings {
                    it.copy(
                        cookieHeader = cookieHeader,
                        userMid = profile.mid,
                        userName = profile.name,
                        userAvatarUrl = profile.avatarUrl
                    )
                }
                refreshFolders()
                showNotice("欢迎回来，${profile.name}")
                true
            } else {
                false
            }
        }.getOrDefault(false)
    }

    fun logout() {
        api.setCookie("")
        updateSettings {
            it.copy(
                cookieHeader = "",
                userMid = 0L,
                userName = "",
                userAvatarUrl = ""
            )
        }
        _state.update { it.copy(folders = emptyList()) }
        showNotice("已退出登录，仍可直接播放公开链接与搜歌")
    }

    suspend fun refreshFolders() {
        val mid = _state.value.settings.userMid
        if (mid <= 0L) return
        runCatching {
            val list = api.getUserFavFolders(mid)
            _state.update { it.copy(folders = list) }
        }
    }

    fun setShowingSearchTab(showSearch: Boolean) {
        _state.update { it.copy(showingSearchTab = showSearch && it.searchResults.isNotEmpty()) }
    }

    fun clearSearchResults() {
        _state.update { it.copy(searchQuery = "", searchResults = emptyList(), showingSearchTab = false) }
    }

    /**
     * Smart input handler:
     * - Bilibili URLs (fav/season/series/BV/b23.tv) -> load directly into playlist and play
     * - Plain song keywords -> open Search Results tab WITHOUT overwriting the user's current playlist,
     *   so the user can freely pick songs with "+" to build a custom mixed playlist!
     */
    suspend fun handleSmartInput(raw: String): String? {
        val trimmed = raw.trim()
        if (trimmed.isBlank()) return "请输入链接或歌名"
        val source = api.parseInput(trimmed)
        if (source != null) {
            _state.update { it.copy(showingSearchTab = false) }
            return loadPlaylistSource(source, autoPlay = true)
        }
        // Plain keyword -> search into dedicated Search Results panel without clobbering current queue
        _state.update { it.copy(isSearching = true, searchQuery = trimmed) }
        return runCatching {
            val results = api.searchVideos(trimmed, limit = 15, musicOnly = false, smartRank = true)
            _state.update {
                it.copy(
                    isSearching = false,
                    searchResults = results,
                    showingSearchTab = results.isNotEmpty()
                )
            }
            if (results.isEmpty()) "未搜索到与“$trimmed”相关的歌曲" else null
        }.getOrElse {
            _state.update { s -> s.copy(isSearching = false) }
            it.message ?: "搜索失败"
        }
    }

    /**
     * Click a track from Search Results: add it to the playback queue (if not already present) and play it immediately.
     */
    fun playTrackFromSearch(track: TrackItem) {
        val existingIdx = _state.value.tracks.indexOfFirst {
            it.bvid.equals(track.bvid, ignoreCase = true) && (track.cid <= 0L || it.cid <= 0L || it.cid == track.cid)
        }
        if (existingIdx >= 0) {
            playTrackAtIndex(existingIdx)
            return
        }
        val (_, idx) = addTracksToPlaylist(
            incoming = listOf(track),
            insertNext = true,
            replace = false,
            playNow = true,
            playlistTitle = if (_state.value.tracks.isEmpty()) "我的播放列表" else null
        )
        if (idx >= 0) {
            showNotice("已加入队列并播放：${track.title}")
        }
    }

    /**
     * Tap "+" on a search result: append to playback queue without interrupting current playback.
     */
    fun addSingleTrackToQueue(track: TrackItem, insertNext: Boolean = false) {
        if (_state.value.isInQueue(track)) {
            showNotice("已在播放列表中")
            return
        }
        val (added, _) = addTracksToPlaylist(
            incoming = listOf(track),
            insertNext = insertNext,
            replace = false,
            playNow = false,
            playlistTitle = if (_state.value.tracks.isEmpty()) "我的播放列表" else null
        )
        if (added.isNotEmpty()) {
            showNotice(if (insertNext) "已插播到下一首：${track.title}" else "已加入播放列表：${track.title}")
        }
    }

    suspend fun loadPlaylistSource(
        source: PlaylistSource,
        autoPlay: Boolean,
        restoreLastTrack: Boolean = false
    ): String? {
        _state.update { it.copy(isLoading = true) }
        return runCatching {
            val result = api.loadPlaylist(source)
            if (result.tracks.isEmpty()) {
                _state.update { it.copy(isLoading = false) }
                return "该列表没有可播放的有效视频"
            }

            val cfg = _state.value.settings
            val targetIdx = if (restoreLastTrack) {
                result.tracks.indexOfFirst {
                    it.bvid == cfg.lastBvid && (cfg.lastCid <= 0L || it.cid == cfg.lastCid)
                }.takeIf { it >= 0 }
                    ?: result.tracks.indexOfFirst { it.bvid == cfg.lastBvid }.takeIf { it >= 0 }
                    ?: result.preferredStartIndex
            } else if (autoPlay && result.preferredStartIndex == 0 && cfg.playMode == PlayMode.SHUFFLE) {
                Random.nextInt(result.tracks.size)
            } else {
                result.preferredStartIndex.coerceIn(0, result.tracks.lastIndex)
            }

            updateSettings {
                it.copy(
                    currentSourceType = source.type,
                    currentFavId = source.id,
                    currentSourceMid = source.mid,
                    currentSourceBvid = source.bvid,
                    currentFavTitle = result.title
                )
            }

            _state.update {
                it.copy(
                    tracks = result.tracks,
                    currentIndex = targetIdx,
                    showingSearchTab = false,
                    isLoading = false
                )
            }
            persistCurrentQueue()

            if (autoPlay) {
                playTrackAtIndex(targetIdx)
            }
            null
        }.getOrElse { e ->
            _state.update { it.copy(isLoading = false) }
            e.message ?: "加载列表失败"
        }
    }

    fun loadSearchResultsAndPlay(query: String, results: List<TrackItem>, pickIndex: Int) {
        if (results.isEmpty()) return
        val idx = pickIndex.coerceIn(0, results.lastIndex)
        updateSettings {
            it.copy(
                currentSourceType = PlaylistSourceType.VIDEO,
                currentFavId = 0L,
                currentSourceMid = 0L,
                currentSourceBvid = results[idx].bvid,
                currentFavTitle = "搜索: $query"
            )
        }
        _state.update { it.copy(tracks = results, currentIndex = idx, showingSearchTab = false, isLoading = false) }
        persistCurrentQueue()
        playTrackAtIndex(idx)
    }

    fun addTracksToPlaylist(
        incoming: List<TrackItem>,
        insertNext: Boolean = false,
        replace: Boolean = false,
        playNow: Boolean = false,
        playlistTitle: String? = null
    ): Pair<List<TrackItem>, Int> {
        if (incoming.isEmpty()) return emptyList<TrackItem>() to -1

        val currentTracks = if (replace) mutableListOf() else _state.value.tracks.toMutableList()
        var currentIdx = if (replace) -1 else _state.value.currentIndex

        if (replace) {
            updateSettings {
                it.copy(
                    currentSourceType = PlaylistSourceType.VIDEO,
                    currentFavId = 0L,
                    currentSourceMid = 0L,
                    currentFavTitle = playlistTitle?.takeIf { t -> t.isNotBlank() } ?: "AI 推荐歌单"
                )
            }
        } else if (currentTracks.isEmpty() && !playlistTitle.isNullOrBlank()) {
            updateSettings { it.copy(currentFavTitle = playlistTitle.trim()) }
        }

        val unique = mutableListOf<TrackItem>()
        for (t in incoming) {
            if (t.bvid.isBlank()) continue
            val exists = currentTracks.any {
                it.bvid.equals(t.bvid, ignoreCase = true) && (t.cid <= 0L || it.cid <= 0L || it.cid == t.cid)
            } || unique.any {
                it.bvid.equals(t.bvid, ignoreCase = true) && (t.cid <= 0L || it.cid <= 0L || it.cid == t.cid)
            }
            if (!exists) unique.add(t)
        }

        if (unique.isEmpty()) return emptyList<TrackItem>() to -1

        val insertAt = if (insertNext && currentIdx in currentTracks.indices) {
            currentIdx + 1
        } else {
            currentTracks.size
        }
        currentTracks.addAll(insertAt, unique)
        if (currentIdx < 0) currentIdx = 0

        _state.update { it.copy(tracks = currentTracks, currentIndex = currentIdx) }
        persistCurrentQueue()

        if (playNow || replace) {
            playTrackAtIndex(insertAt)
        } else {
            showNotice(
                if (insertNext) "已插播 ${unique.size} 首到下一首" else "已加入 ${unique.size} 首到列表"
            )
        }
        return unique to insertAt
    }

    fun removeTrack(index: Int? = null, bvid: String? = null, keyword: String? = null): TrackItem? {
        val list = _state.value.tracks.toMutableList()
        if (list.isEmpty()) return null

        val target = when {
            index != null && index in list.indices -> index
            !bvid.isNullOrBlank() -> list.indexOfFirst { it.bvid.equals(bvid.trim(), ignoreCase = true) }
            !keyword.isNullOrBlank() -> list.indexOfFirst {
                it.title.contains(keyword.trim(), ignoreCase = true) ||
                    it.author.contains(keyword.trim(), ignoreCase = true)
            }
            else -> -1
        }
        if (target < 0) return null

        val removed = list.removeAt(target)
        var curIdx = _state.value.currentIndex
        if (list.isEmpty()) {
            curIdx = -1
            exoPlayer?.stop()
            exoPlayer?.clearMediaItems()
        } else if (target < curIdx) {
            curIdx -= 1
        } else if (target == curIdx) {
            curIdx = curIdx.coerceAtMost(list.lastIndex)
            _state.update { it.copy(tracks = list, currentIndex = curIdx) }
            if (_state.value.isPlaying) playTrackAtIndex(curIdx)
            showNotice("已移除：${removed.title}")
            return removed
        }

        _state.update { it.copy(tracks = list, currentIndex = curIdx) }
        persistCurrentQueue()
        showNotice("已移除：${removed.title}")
        return removed
    }

    fun clearPlaylist() {
        exoPlayer?.stop()
        exoPlayer?.clearMediaItems()
        _state.update {
            it.copy(
                tracks = emptyList(),
                currentIndex = -1,
                isPlaying = false,
                positionMs = 0L,
                durationMs = 0L
            )
        }
        persistCurrentQueue()
        showNotice("已清空播放列表")
    }

    fun playTrackAtIndex(index: Int) {
        val tracks = _state.value.tracks
        if (tracks.isEmpty()) return
        val safeIdx = ((index % tracks.size) + tracks.size) % tracks.size
        val track = tracks[safeIdx]

        playJob?.cancel()
        _state.update { it.copy(currentIndex = safeIdx, isLoading = true, positionMs = 0L) }
        updateSettings { it.copy(lastBvid = track.bvid, lastCid = track.cid) }

        playJob = scope.launch {
            ensureServiceStarted()
            var waitCount = 0
            while (exoPlayer == null && waitCount < 30) {
                delay(100L)
                waitCount++
            }
            val player = exoPlayer ?: run {
                _state.update { it.copy(isLoading = false) }
                showNotice("播放器服务初始化中，请重试")
                return@launch
            }

            try {
                val (resolvedCid, urls) = api.getAudioStreamUrls(track)
                if (resolvedCid != track.cid && resolvedCid > 0L) {
                    val updatedList = _state.value.tracks.toMutableList()
                    if (safeIdx in updatedList.indices) {
                        updatedList[safeIdx] = track.copy(cid = resolvedCid)
                        _state.update { it.copy(tracks = updatedList) }
                    }
                    updateSettings { it.copy(lastCid = resolvedCid) }
                }

                val metadata = MediaMetadata.Builder()
                    .setTitle(track.title)
                    .setArtist(track.author.ifBlank { "Bilibili" })
                    .setAlbumTitle(_state.value.settings.currentFavTitle)
                    .apply {
                        if (track.coverUrl.isNotBlank()) {
                            setArtworkUri(Uri.parse(track.coverUrl))
                        }
                    }
                    .build()

                val mediaItem = MediaItem.Builder()
                    .setUri(urls.first())
                    .setMediaId(track.bvid)
                    .setMediaMetadata(metadata)
                    .build()

                pendingBackupUrls = urls.drop(1)
                currentMediaMetadata = metadata
                consecutiveErrors = 0
                player.setMediaItem(mediaItem)
                player.prepare()
                player.play()
            } catch (e: Exception) {
                if (e is kotlinx.coroutines.CancellationException) return@launch
                handleFailure(e.message ?: "音频加载失败")
            }
        }
    }

    fun togglePlayPause() {
        val tracks = _state.value.tracks
        if (tracks.isEmpty()) {
            showNotice("请先登录选收藏夹，或在下方搜歌/贴链接")
            return
        }
        val player = exoPlayer
        if (player == null || player.mediaItemCount == 0) {
            playTrackAtIndex(_state.value.currentIndex.coerceAtLeast(0))
            return
        }
        if (player.isPlaying) player.pause() else player.play()
    }

    fun pause() {
        exoPlayer?.pause()
    }

    fun resume() {
        val player = exoPlayer
        if (player == null || player.mediaItemCount == 0) {
            if (_state.value.tracks.isNotEmpty()) {
                playTrackAtIndex(_state.value.currentIndex.coerceAtLeast(0))
            }
        } else {
            player.play()
        }
    }

    fun playNext() {
        val tracks = _state.value.tracks
        if (tracks.isEmpty()) return
        val cur = _state.value.currentIndex
        val next = if (_state.value.settings.playMode == PlayMode.SHUFFLE && tracks.size > 1) {
            var candidate: Int
            do {
                candidate = Random.nextInt(tracks.size)
            } while (candidate == cur)
            candidate
        } else {
            (cur + 1) % tracks.size
        }
        playTrackAtIndex(next)
    }

    fun playPrevious() {
        val tracks = _state.value.tracks
        if (tracks.isEmpty()) return
        val prev = (_state.value.currentIndex - 1 + tracks.size) % tracks.size
        playTrackAtIndex(prev)
    }

    fun seekToFraction(fraction: Float) {
        val p = exoPlayer ?: return
        val dur = p.duration.takeIf { it > 0L } ?: _state.value.durationMs
        if (dur > 0L) {
            val target = (dur * fraction.coerceIn(0f, 1f)).toLong()
            p.seekTo(target)
            _state.update { it.copy(positionMs = target) }
        }
    }

    internal fun onPlayerStateChanged(isPlaying: Boolean, playbackState: Int) {
        val loading = playbackState == Player.STATE_BUFFERING
        _state.update { it.copy(isPlaying = isPlaying, isLoading = loading) }
    }

    internal fun onTrackEnded() {
        if (_state.value.settings.playMode == PlayMode.REPEAT_ONE && _state.value.currentIndex >= 0) {
            playTrackAtIndex(_state.value.currentIndex)
        } else {
            playNext()
        }
    }

    internal fun onPlayerError(msg: String) {
        val nextUrl = pendingBackupUrls.firstOrNull()
        val player = exoPlayer
        if (nextUrl != null && player != null) {
            pendingBackupUrls = pendingBackupUrls.drop(1)
            val meta = currentMediaMetadata
            val item = MediaItem.Builder()
                .setUri(nextUrl)
                .apply { if (meta != null) setMediaMetadata(meta) }
                .build()
            player.setMediaItem(item)
            player.prepare()
            player.play()
            return
        }
        handleFailure(msg)
    }

    private fun handleFailure(msg: String) {
        consecutiveErrors++
        if (consecutiveErrors <= 3 && _state.value.tracks.size > 1) {
            showNotice("当前音频不可用，自动切下一首…")
            scope.launch {
                delay(600L)
                playNext()
            }
        } else {
            _state.update { it.copy(isLoading = false, isPlaying = false) }
            showNotice("播放失败：$msg")
        }
    }

    private fun detectLocalIp(): String {
        return runCatching {
            val interfaces = NetworkInterface.getNetworkInterfaces() ?: return "127.0.0.1"
            for (ni in interfaces) {
                if (!ni.isUp || ni.isLoopback) continue
                for (addr in ni.inetAddresses) {
                    if (addr is Inet4Address && !addr.isLoopbackAddress) {
                        val ip = addr.hostAddress ?: continue
                        if (ip.startsWith("192.168.") || ip.startsWith("10.") || ip.startsWith("172.")) {
                            return ip
                        }
                    }
                }
            }
            "127.0.0.1"
        }.getOrDefault("127.0.0.1")
    }
}
