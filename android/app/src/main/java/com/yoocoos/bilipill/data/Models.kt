package com.yoocoos.bilipill.data

enum class AppThemeMode(val label: String) {
    DARK_GRADIENT("暗色过渡"),
    DARK_SOLID("纯色暗色"),
    LIGHT("亮色")
}

enum class PlayMode(val label: String) {
    SEQUENTIAL("顺序"),
    SHUFFLE("随机"),
    REPEAT_ONE("单曲")
}

enum class PlaylistSourceType {
    FAVORITE,
    SEASON,
    SERIES,
    VIDEO
}

data class PlaylistSource(
    val type: PlaylistSourceType = PlaylistSourceType.FAVORITE,
    val id: Long = 0L,
    val mid: Long = 0L,
    val bvid: String = "",
    val startPage: Int? = null
)

data class FavFolder(
    val id: Long,
    val mid: Long,
    val sourceType: PlaylistSourceType,
    val title: String,
    val mediaCount: Int,
    val isCollected: Boolean = false
) {
    val displayCount: String get() = if (mediaCount > 0) "${mediaCount}首" else ""
    fun toSource() = PlaylistSource(type = sourceType, id = id, mid = mid)
}

data class TrackItem(
    val bvid: String,
    val aid: Long = 0L,
    val cid: Long = 0L,
    val title: String,
    val author: String = "",
    val coverUrl: String = "",
    val durationSeconds: Int = 0,
    val playCount: Long = 0L,
    val typeName: String = ""
) {
    val durationText: String
        get() {
            if (durationSeconds <= 0) return ""
            val h = durationSeconds / 3600
            val m = (durationSeconds % 3600) / 60
            val s = durationSeconds % 60
            return if (h > 0) String.format("%d:%02d:%02d", h, m, s)
            else String.format("%02d:%02d", m, s)
        }

    val playCountText: String
        get() = when {
            playCount <= 0 -> ""
            playCount >= 10000 -> String.format("%.1f万", playCount / 10000.0)
            else -> playCount.toString()
        }
}

data class PlaylistLoadResult(
    val title: String,
    val tracks: List<TrackItem>,
    val preferredStartIndex: Int = 0
)

data class UserProfile(
    val isLoggedIn: Boolean = false,
    val mid: Long = 0L,
    val name: String = "",
    val avatarUrl: String = ""
)

data class AppSettings(
    val cookieHeader: String = "",
    val userMid: Long = 0L,
    val userName: String = "",
    val userAvatarUrl: String = "",
    val currentSourceType: PlaylistSourceType = PlaylistSourceType.FAVORITE,
    val currentFavId: Long = 0L,
    val currentSourceMid: Long = 0L,
    val currentSourceBvid: String = "",
    val currentFavTitle: String = "",
    val lastBvid: String = "",
    val lastCid: Long = 0L,
    val playMode: PlayMode = PlayMode.SEQUENTIAL,
    val themeMode: AppThemeMode = AppThemeMode.DARK_GRADIENT,
    val apiEnabled: Boolean = false,
    val apiPort: Int = 22333
)
