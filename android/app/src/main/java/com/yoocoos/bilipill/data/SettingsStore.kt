package com.yoocoos.bilipill.data

import android.content.Context
import android.content.SharedPreferences
import org.json.JSONArray
import org.json.JSONObject

class SettingsStore(context: Context) {
    private val prefs: SharedPreferences =
        context.getSharedPreferences("bilipill_prefs", Context.MODE_PRIVATE)

    fun saveQueue(tracks: List<TrackItem>, title: String) {
        val arr = JSONArray()
        for (t in tracks) {
            arr.put(
                JSONObject()
                    .put("bvid", t.bvid)
                    .put("aid", t.aid)
                    .put("cid", t.cid)
                    .put("title", t.title)
                    .put("author", t.author)
                    .put("coverUrl", t.coverUrl)
                    .put("durationSeconds", t.durationSeconds)
            )
        }
        prefs.edit()
            .putString("savedQueueJson", arr.toString())
            .putString("savedQueueTitle", title)
            .apply()
    }

    fun loadQueue(): Pair<String, List<TrackItem>> {
        val raw = prefs.getString("savedQueueJson", null) ?: return "" to emptyList()
        val title = prefs.getString("savedQueueTitle", "我的播放列表") ?: "我的播放列表"
        return runCatching {
            val arr = JSONArray(raw)
            val list = mutableListOf<TrackItem>()
            for (i in 0 until arr.length()) {
                val o = arr.optJSONObject(i) ?: continue
                val bvid = o.optString("bvid", "")
                if (bvid.isBlank()) continue
                list.add(
                    TrackItem(
                        bvid = bvid,
                        aid = o.optLong("aid", 0L),
                        cid = o.optLong("cid", 0L),
                        title = o.optString("title", bvid),
                        author = o.optString("author", ""),
                        coverUrl = o.optString("coverUrl", ""),
                        durationSeconds = o.optInt("durationSeconds", 0)
                    )
                )
            }
            title to list
        }.getOrDefault("" to emptyList())
    }

    fun load(): AppSettings {
        val playMode = runCatching {
            PlayMode.valueOf(prefs.getString("playMode", PlayMode.SEQUENTIAL.name)!!)
        }.getOrDefault(PlayMode.SEQUENTIAL)

        val themeMode = runCatching {
            AppThemeMode.valueOf(prefs.getString("themeMode", AppThemeMode.DARK_GRADIENT.name)!!)
        }.getOrDefault(AppThemeMode.DARK_GRADIENT)

        val sourceType = runCatching {
            PlaylistSourceType.valueOf(prefs.getString("currentSourceType", PlaylistSourceType.FAVORITE.name)!!)
        }.getOrDefault(PlaylistSourceType.FAVORITE)

        val port = prefs.getInt("apiPort", 22333).let { if (it in 1024..65535) it else 22333 }

        return AppSettings(
            cookieHeader = prefs.getString("cookieHeader", "") ?: "",
            userMid = prefs.getLong("userMid", 0L),
            userName = prefs.getString("userName", "") ?: "",
            userAvatarUrl = prefs.getString("userAvatarUrl", "") ?: "",
            currentSourceType = sourceType,
            currentFavId = prefs.getLong("currentFavId", 0L),
            currentSourceMid = prefs.getLong("currentSourceMid", 0L),
            currentSourceBvid = prefs.getString("currentSourceBvid", "") ?: "",
            currentFavTitle = prefs.getString("currentFavTitle", "") ?: "",
            lastBvid = prefs.getString("lastBvid", "") ?: "",
            lastCid = prefs.getLong("lastCid", 0L),
            playMode = playMode,
            themeMode = themeMode,
            apiEnabled = prefs.getBoolean("apiEnabled", false),
            apiPort = port
        )
    }

    fun save(settings: AppSettings) {
        prefs.edit()
            .putString("cookieHeader", settings.cookieHeader)
            .putLong("userMid", settings.userMid)
            .putString("userName", settings.userName)
            .putString("userAvatarUrl", settings.userAvatarUrl)
            .putString("currentSourceType", settings.currentSourceType.name)
            .putLong("currentFavId", settings.currentFavId)
            .putLong("currentSourceMid", settings.currentSourceMid)
            .putString("currentSourceBvid", settings.currentSourceBvid)
            .putString("currentFavTitle", settings.currentFavTitle)
            .putString("lastBvid", settings.lastBvid)
            .putLong("lastCid", settings.lastCid)
            .putString("playMode", settings.playMode.name)
            .putString("themeMode", settings.themeMode.name)
            .putBoolean("apiEnabled", settings.apiEnabled)
            .putInt("apiPort", settings.apiPort)
            .apply()
    }
}
