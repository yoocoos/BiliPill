package com.yoocoos.bilipill.ui

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.basicMarquee
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.ContentCopy
import androidx.compose.material.icons.rounded.DeleteOutline
import androidx.compose.material.icons.rounded.MusicNote
import androidx.compose.material.icons.rounded.Palette
import androidx.compose.material.icons.rounded.Pause
import androidx.compose.material.icons.rounded.PlayArrow
import androidx.compose.material.icons.rounded.Refresh
import androidx.compose.material.icons.rounded.Repeat
import androidx.compose.material.icons.rounded.RepeatOne
import androidx.compose.material.icons.rounded.Search
import androidx.compose.material.icons.rounded.Settings
import androidx.compose.material.icons.rounded.Shuffle
import androidx.compose.material.icons.rounded.SkipNext
import androidx.compose.material.icons.rounded.SkipPrevious
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.gestures.detectHorizontalDragGestures
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.material.icons.rounded.Add
import androidx.compose.material.icons.rounded.Check
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import coil.compose.AsyncImage
import com.yoocoos.bilipill.data.AppThemeMode
import com.yoocoos.bilipill.data.FavFolder
import com.yoocoos.bilipill.data.PlayMode
import com.yoocoos.bilipill.data.TrackItem
import com.yoocoos.bilipill.service.PlayerController
import com.yoocoos.bilipill.service.PlayerUiState
import kotlinx.coroutines.launch

@OptIn(ExperimentalFoundationApi::class)
@Composable
fun MainScreen(controller: PlayerController) {
    val state by controller.state.collectAsState()
    val palette = remember(state.settings.themeMode) { paletteFor(state.settings.themeMode) }
    val scope = rememberCoroutineScope()
    val keyboard = LocalSoftwareKeyboardController.current
    val context = LocalContext.current

    var inputText by remember { mutableStateOf("") }
    var showLoginDialog by remember { mutableStateOf(false) }
    var showSettingsDialog by remember { mutableStateOf(false) }

    val backgroundModifier = if (palette.useRadialGradient) {
        Modifier
            .fillMaxSize()
            .background(palette.bgEdge)
            .background(
                Brush.radialGradient(
                    colorStops = arrayOf(
                        0.0f to palette.bgCenter,
                        0.48f to palette.bgMid,
                        1.0f to palette.bgEdge
                    ),
                    center = Offset(540f, 520f),
                    radius = 1280f
                )
            )
    } else {
        Modifier
            .fillMaxSize()
            .background(palette.bgEdge)
    }

    Box(modifier = backgroundModifier) {
        Column(
            modifier = Modifier
                .fillMaxSize()
                .statusBarsPadding()
                .navigationBarsPadding()
                .padding(horizontal = 18.dp, vertical = 10.dp)
        ) {
            // 1. Minimal Top Bar: Account + Theme quick-switch + Settings
            TopHeaderBar(
                state = state,
                palette = palette,
                onAccountClick = {
                    if (state.settings.userMid > 0L) showSettingsDialog = true
                    else showLoginDialog = true
                },
                onThemeCycle = {
                    val modes = AppThemeMode.entries
                    val next = modes[(modes.indexOf(state.settings.themeMode) + 1) % modes.size]
                    controller.setThemeMode(next)
                    controller.showNotice("主题：${next.label}")
                },
                onSettingsClick = { showSettingsDialog = true }
            )

            Spacer(modifier = Modifier.height(14.dp))

            // 2. Hero Player Card with Circular Pink Progress Ring around Cover/Avatar
            HeroPlayerCard(
                state = state,
                palette = palette,
                onPlayPause = { controller.togglePlayPause() },
                onNext = { controller.playNext() },
                onPrev = { controller.playPrevious() },
                onModeCycle = { controller.cyclePlayMode() },
                onSeek = { controller.seekToFraction(it) }
            )

            Spacer(modifier = Modifier.height(12.dp))

            // 3. Universal Input Pill: Search songs (without overwriting queue) OR paste Fav / Season / Series / BV link
            SearchAndLinkBar(
                value = inputText,
                onValueChange = { inputText = it },
                isSearching = state.isSearching,
                palette = palette,
                onSubmit = {
                    val q = inputText.trim()
                    if (q.isNotBlank()) {
                        keyboard?.hide()
                        scope.launch {
                            val err = controller.handleSmartInput(q)
                            if (err != null) controller.showNotice(err)
                        }
                    }
                }
            )

            // 4. User Folders & Subscribed Seasons Horizontal Pills
            if (state.folders.isNotEmpty()) {
                Spacer(modifier = Modifier.height(10.dp))
                FolderPillsRow(
                    folders = state.folders,
                    selectedId = state.settings.currentFavId,
                    selectedType = state.settings.currentSourceType,
                    palette = palette,
                    onSelect = { folder ->
                        scope.launch {
                            val err = controller.loadPlaylistSource(folder.toSource(), autoPlay = true)
                            if (err != null) controller.showNotice(err)
                        }
                    },
                    onRefresh = {
                        scope.launch {
                            controller.refreshFolders()
                            controller.showNotice("已刷新收藏夹列表")
                        }
                    }
                )
            }

            Spacer(modifier = Modifier.height(10.dp))

            // 5. Dual Tab Header: Playback Queue vs. Search Results
            if (state.searchResults.isNotEmpty()) {
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(vertical = 2.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    val onQueueTab = !state.showingSearchTab
                    Box(
                        modifier = Modifier
                            .clip(RoundedCornerShape(50))
                            .background(if (onQueueTab) palette.accent else palette.surface)
                            .clickable { controller.setShowingSearchTab(false) }
                            .padding(horizontal = 12.dp, vertical = 6.dp)
                    ) {
                        Text(
                            text = "播放列表 (${state.tracks.size})",
                            color = if (onQueueTab) Color.White else palette.secondaryText,
                            fontSize = 12.sp,
                            fontWeight = if (onQueueTab) FontWeight.SemiBold else FontWeight.Normal
                        )
                    }

                    Row(
                        modifier = Modifier
                            .weight(1f, fill = false)
                            .clip(RoundedCornerShape(50))
                            .background(if (!onQueueTab) palette.accent else palette.surface)
                            .clickable { controller.setShowingSearchTab(true) }
                            .padding(start = 12.dp, end = 6.dp, top = 6.dp, bottom = 6.dp),
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Text(
                            text = "搜索:${state.searchQuery} (${state.searchResults.size})",
                            color = if (!onQueueTab) Color.White else palette.secondaryText,
                            fontSize = 12.sp,
                            fontWeight = if (!onQueueTab) FontWeight.SemiBold else FontWeight.Normal,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            modifier = Modifier.weight(1f, fill = false)
                        )
                        Spacer(modifier = Modifier.width(4.dp))
                        Icon(
                            Icons.Rounded.Close,
                            contentDescription = "关闭搜索",
                            tint = if (!onQueueTab) Color.White.copy(alpha = 0.85f) else palette.mutedText,
                            modifier = Modifier
                                .size(15.dp)
                                .clickable { controller.clearSearchResults() }
                        )
                    }
                }
            } else {
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(horizontal = 4.dp, vertical = 2.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.SpaceBetween
                ) {
                    Text(
                        text = state.settings.currentFavTitle.ifBlank { "我的播放列表" },
                        color = palette.secondaryText,
                        fontSize = 12.sp,
                        fontWeight = FontWeight.Medium,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.weight(1f)
                    )
                    Text(
                        text = if (state.tracks.isEmpty()) "空" else "${state.tracks.size} 首",
                        color = palette.mutedText,
                        fontSize = 11.5.sp
                    )
                }
            }

            Spacer(modifier = Modifier.height(6.dp))

            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .weight(1f)
                    .clip(RoundedCornerShape(18.dp))
                    .background(palette.surface)
            ) {
                if (state.showingSearchTab && state.searchResults.isNotEmpty()) {
                    // Search Results List: Tap to play now, tap "+" to add to queue, long-press to insert next!
                    LazyColumn(
                        modifier = Modifier.fillMaxSize(),
                        contentPadding = PaddingValues(vertical = 6.dp, horizontal = 6.dp),
                        verticalArrangement = Arrangement.spacedBy(2.dp)
                    ) {
                        item {
                            Text(
                                text = "点击直接播放 · 点右侧 + 加入播放列表 · 长按插播下一首",
                                color = palette.mutedText,
                                fontSize = 10.5.sp,
                                modifier = Modifier.padding(horizontal = 10.dp, vertical = 4.dp)
                            )
                        }
                        itemsIndexed(state.searchResults, key = { idx, t -> "sr_${t.bvid}_$idx" }) { _, track ->
                            val inQueue = state.isInQueue(track)
                            SearchResultRowItem(
                                track = track,
                                inQueue = inQueue,
                                palette = palette,
                                onPlayNow = { controller.playTrackFromSearch(track) },
                                onInsertNext = { controller.addSingleTrackToQueue(track, insertNext = true) },
                                onToggleQueue = {
                                    if (inQueue) controller.removeTrack(bvid = track.bvid)
                                    else controller.addSingleTrackToQueue(track, insertNext = false)
                                }
                            )
                        }
                    }
                } else if (state.tracks.isEmpty()) {
                    Column(
                        modifier = Modifier.fillMaxSize(),
                        horizontalAlignment = Alignment.CenterHorizontally,
                        verticalArrangement = Arrangement.Center
                    ) {
                        Icon(
                            Icons.Rounded.MusicNote,
                            contentDescription = null,
                            tint = palette.mutedText,
                            modifier = Modifier.size(30.dp)
                        )
                        Spacer(modifier = Modifier.height(8.dp))
                        Text(
                            text = "输入歌名搜歌点 + 攒歌单，或粘贴链接 / 登录收藏夹",
                            color = palette.mutedText,
                            fontSize = 12.sp
                        )
                    }
                } else {
                    LazyColumn(
                        modifier = Modifier.fillMaxSize(),
                        contentPadding = PaddingValues(vertical = 6.dp, horizontal = 6.dp),
                        verticalArrangement = Arrangement.spacedBy(2.dp)
                    ) {
                        itemsIndexed(state.tracks, key = { idx, t -> "${t.bvid}_${t.cid}_$idx" }) { idx, track ->
                            TrackRowItem(
                                track = track,
                                isSelected = idx == state.currentIndex,
                                palette = palette,
                                onClick = { controller.playTrackAtIndex(idx) },
                                onRemove = { controller.removeTrack(index = idx) }
                            )
                        }
                    }
                }
            }
        }

        // Subtle floating status notice toast
        AnimatedVisibility(
            visible = state.statusNotice.isNotBlank(),
            enter = fadeIn(),
            exit = fadeOut(),
            modifier = Modifier
                .align(Alignment.BottomCenter)
                .navigationBarsPadding()
                .padding(bottom = 20.dp)
        ) {
            Box(
                modifier = Modifier
                    .clip(RoundedCornerShape(50))
                    .background(Color(0xDE16151A))
                    .padding(horizontal = 16.dp, vertical = 8.dp)
            ) {
                Text(
                    text = state.statusNotice,
                    color = Color(0xFFF5F3F7),
                    fontSize = 12.sp,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis
                )
            }
        }
    }

    if (showLoginDialog) {
        BiliLoginDialog(
            api = controller.api,
            palette = palette,
            onDismiss = { showLoginDialog = false },
            onLoginCaptured = { cookie ->
                showLoginDialog = false
                scope.launch {
                    val ok = controller.completeWebLogin(cookie)
                    if (!ok) controller.showNotice("登录状态校验失败，请重试")
                }
            }
        )
    }

    if (showSettingsDialog) {
        SettingsDialog(
            state = state,
            palette = palette,
            onDismiss = { showSettingsDialog = false },
            onSelectTheme = { controller.setThemeMode(it) },
            onToggleRemoteApi = { controller.setRemoteApiEnabled(it) },
            onCopyApiUrl = { url ->
                val cm = context.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
                cm.setPrimaryClip(ClipData.newPlainText("BiliPill API", url))
                controller.showNotice("已复制 $url")
            },
            onLoginClick = {
                showSettingsDialog = false
                showLoginDialog = true
            },
            onLogoutClick = {
                controller.logout()
                showSettingsDialog = false
            },
            onClearPlaylist = {
                controller.clearPlaylist()
                showSettingsDialog = false
            }
        )
    }
}

@Composable
private fun TopHeaderBar(
    state: PlayerUiState,
    palette: BiliPillPalette,
    onAccountClick: () -> Unit,
    onThemeCycle: () -> Unit,
    onSettingsClick: () -> Unit
) {
    Row(
        modifier = Modifier.fillMaxWidth(),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.SpaceBetween
    ) {
        Row(
            modifier = Modifier
                .clip(RoundedCornerShape(50))
                .background(palette.surface)
                .clickable(onClick = onAccountClick)
                .padding(start = 5.dp, end = 12.dp, top = 5.dp, bottom = 5.dp),
            verticalAlignment = Alignment.CenterVertically
        ) {
            Box(
                modifier = Modifier
                    .size(28.dp)
                    .clip(CircleShape)
                    .background(palette.accent),
                contentAlignment = Alignment.Center
            ) {
                if (state.settings.userAvatarUrl.isNotBlank()) {
                    AsyncImage(
                        model = state.settings.userAvatarUrl,
                        contentDescription = "头像",
                        contentScale = ContentScale.Crop,
                        modifier = Modifier.fillMaxSize()
                    )
                } else {
                    Icon(
                        Icons.Rounded.MusicNote,
                        contentDescription = null,
                        tint = Color.White,
                        modifier = Modifier.size(16.dp)
                    )
                }
            }
            Spacer(modifier = Modifier.width(8.dp))
            Text(
                text = if (state.settings.userMid > 0L) state.settings.userName.ifBlank { "已登录" } else "点击登录 B 站",
                color = palette.primaryText,
                fontSize = 13.sp,
                fontWeight = FontWeight.Medium,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis
            )
        }

        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            Box(
                modifier = Modifier
                    .size(36.dp)
                    .clip(CircleShape)
                    .background(palette.surface)
                    .clickable(onClick = onThemeCycle),
                contentAlignment = Alignment.Center
            ) {
                Icon(
                    Icons.Rounded.Palette,
                    contentDescription = "切换主题",
                    tint = palette.accent,
                    modifier = Modifier.size(18.dp)
                )
            }
            Box(
                modifier = Modifier
                    .size(36.dp)
                    .clip(CircleShape)
                    .background(palette.surface)
                    .clickable(onClick = onSettingsClick),
                contentAlignment = Alignment.Center
            ) {
                Icon(
                    Icons.Rounded.Settings,
                    contentDescription = "设置",
                    tint = palette.primaryText,
                    modifier = Modifier.size(18.dp)
                )
            }
        }
    }
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun HeroPlayerCard(
    state: PlayerUiState,
    palette: BiliPillPalette,
    onPlayPause: () -> Unit,
    onNext: () -> Unit,
    onPrev: () -> Unit,
    onModeCycle: () -> Unit,
    onSeek: (Float) -> Unit
) {
    val track = state.currentTrack
    val coverUrl = track?.coverUrl?.takeIf { it.isNotBlank() } ?: state.settings.userAvatarUrl

    var isDragging by remember { mutableStateOf(false) }
    var dragValue by remember { mutableFloatStateOf(0f) }
    val displayProgress = if (isDragging) dragValue else state.progress

    Column(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(24.dp))
            .background(palette.surface)
            .padding(horizontal = 18.dp, vertical = 16.dp),
        horizontalAlignment = Alignment.CenterHorizontally
    ) {
        // Circular cover with pink progress ring + clean dark separation outline
        Box(
            modifier = Modifier.size(124.dp),
            contentAlignment = Alignment.Center
        ) {
            Box(
                modifier = Modifier
                    .size(108.dp)
                    .clip(CircleShape)
                    .background(palette.surfaceElevated),
                contentAlignment = Alignment.Center
            ) {
                if (coverUrl.isNotBlank()) {
                    AsyncImage(
                        model = coverUrl,
                        contentDescription = "封面",
                        contentScale = ContentScale.Crop,
                        modifier = Modifier.fillMaxSize()
                    )
                } else {
                    Icon(
                        Icons.Rounded.MusicNote,
                        contentDescription = null,
                        tint = palette.accent,
                        modifier = Modifier.size(40.dp)
                    )
                }
            }

            Canvas(modifier = Modifier.fillMaxSize()) {
                val strokePx = 4.5.dp.toPx()
                val outlinePx = 7.dp.toPx()
                val inset = outlinePx / 2f
                val arcSize = Size(size.width - inset * 2, size.height - inset * 2)
                val topLeft = Offset(inset, inset)

                // Dark separation outline ring
                drawArc(
                    color = palette.ringOutline,
                    startAngle = 0f,
                    sweepAngle = 360f,
                    useCenter = false,
                    topLeft = topLeft,
                    size = arcSize,
                    style = Stroke(width = outlinePx)
                )
                // Subtle track ring
                drawArc(
                    color = palette.ringTrack,
                    startAngle = 0f,
                    sweepAngle = 360f,
                    useCenter = false,
                    topLeft = topLeft,
                    size = arcSize,
                    style = Stroke(width = strokePx)
                )
                // Active pink progress arc (12 o'clock clockwise)
                val sweep = (displayProgress * 360f).coerceIn(0f, 360f)
                if (sweep > 0.5f) {
                    drawArc(
                        color = palette.accent,
                        startAngle = -90f,
                        sweepAngle = sweep,
                        useCenter = false,
                        topLeft = topLeft,
                        size = arcSize,
                        style = Stroke(width = strokePx, cap = StrokeCap.Round)
                    )
                }
            }
        }

        Spacer(modifier = Modifier.height(12.dp))

        // Seamless marquee track title
        Text(
            text = track?.title ?: "未选择歌曲 · 搜歌或选择收藏夹",
            color = palette.primaryText,
            fontSize = 15.5.sp,
            fontWeight = FontWeight.SemiBold,
            maxLines = 1,
            modifier = Modifier
                .fillMaxWidth()
                .basicMarquee(iterations = Int.MAX_VALUE, velocity = 36.dp),
            textAlign = androidx.compose.ui.text.style.TextAlign.Center
        )

        Spacer(modifier = Modifier.height(3.dp))

        Text(
            text = track?.author?.ifBlank { "Bilibili" } ?: "BiliPill 纯音频",
            color = palette.secondaryText,
            fontSize = 12.sp,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis
        )

        Spacer(modifier = Modifier.height(8.dp))

        // Minimal slim seek bar (clean 3dp track + crisp 10dp round thumb)
        var barWidthPx by remember { mutableFloatStateOf(1f) }
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .height(26.dp)
                .onSizeChanged { barWidthPx = it.width.toFloat().coerceAtLeast(1f) }
                .pointerInput(Unit) {
                    detectTapGestures { offset ->
                        val frac = (offset.x / barWidthPx).coerceIn(0f, 1f)
                        onSeek(frac)
                    }
                }
                .pointerInput(Unit) {
                    detectHorizontalDragGestures(
                        onDragStart = { offset ->
                            isDragging = true
                            dragValue = (offset.x / barWidthPx).coerceIn(0f, 1f)
                        },
                        onHorizontalDrag = { change, _ ->
                            change.consume()
                            dragValue = (change.position.x / barWidthPx).coerceIn(0f, 1f)
                        },
                        onDragEnd = {
                            isDragging = false
                            onSeek(dragValue)
                        },
                        onDragCancel = {
                            isDragging = false
                        }
                    )
                },
            contentAlignment = Alignment.Center
        ) {
            Canvas(modifier = Modifier.fillMaxSize()) {
                val trackH = 3.dp.toPx()
                val thumbR = 5.5.dp.toPx()
                val cy = size.height / 2f
                val startX = thumbR
                val endX = (size.width - thumbR).coerceAtLeast(startX)
                val activeX = startX + (endX - startX) * displayProgress.coerceIn(0f, 1f)

                drawLine(
                    color = palette.ringTrack,
                    start = Offset(startX, cy),
                    end = Offset(endX, cy),
                    strokeWidth = trackH,
                    cap = StrokeCap.Round
                )
                if (activeX > startX) {
                    drawLine(
                        color = palette.accent,
                        start = Offset(startX, cy),
                        end = Offset(activeX, cy),
                        strokeWidth = trackH,
                        cap = StrokeCap.Round
                    )
                }
                drawCircle(
                    color = Color.White,
                    radius = thumbR,
                    center = Offset(activeX, cy)
                )
            }
        }

        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.SpaceBetween
        ) {
            Text(
                text = formatMs(if (isDragging) (state.durationMs * dragValue).toLong() else state.positionMs),
                color = palette.mutedText,
                fontSize = 10.5.sp
            )
            Text(
                text = formatMs(state.durationMs),
                color = palette.mutedText,
                fontSize = 10.5.sp
            )
        }

        Spacer(modifier = Modifier.height(8.dp))

        // Minimal circular pill control row
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.SpaceEvenly,
            verticalAlignment = Alignment.CenterVertically
        ) {
            // Play mode button
            Box(
                modifier = Modifier
                    .size(40.dp)
                    .clip(CircleShape)
                    .background(palette.controlBtnBg)
                    .clickable(onClick = onModeCycle),
                contentAlignment = Alignment.Center
            ) {
                val icon = when (state.settings.playMode) {
                    PlayMode.SEQUENTIAL -> Icons.Rounded.Repeat
                    PlayMode.SHUFFLE -> Icons.Rounded.Shuffle
                    PlayMode.REPEAT_ONE -> Icons.Rounded.RepeatOne
                }
                Icon(
                    icon,
                    contentDescription = state.settings.playMode.label,
                    tint = if (state.settings.playMode == PlayMode.SEQUENTIAL) palette.secondaryText else palette.accent,
                    modifier = Modifier.size(19.dp)
                )
            }

            // Previous
            Box(
                modifier = Modifier
                    .size(44.dp)
                    .clip(CircleShape)
                    .background(palette.controlBtnBg)
                    .clickable(onClick = onPrev),
                contentAlignment = Alignment.Center
            ) {
                Icon(
                    Icons.Rounded.SkipPrevious,
                    contentDescription = "上一首",
                    tint = palette.primaryText,
                    modifier = Modifier.size(24.dp)
                )
            }

            // Center Play / Pause Accent Button
            Box(
                modifier = Modifier
                    .size(56.dp)
                    .clip(CircleShape)
                    .background(palette.accent)
                    .clickable(onClick = onPlayPause),
                contentAlignment = Alignment.Center
            ) {
                if (state.isLoading) {
                    CircularProgressIndicator(
                        color = Color.White,
                        strokeWidth = 2.4.dp,
                        modifier = Modifier.size(22.dp)
                    )
                } else {
                    Icon(
                        if (state.isPlaying) Icons.Rounded.Pause else Icons.Rounded.PlayArrow,
                        contentDescription = "播放/暂停",
                        tint = Color.White,
                        modifier = Modifier.size(30.dp)
                    )
                }
            }

            // Next
            Box(
                modifier = Modifier
                    .size(44.dp)
                    .clip(CircleShape)
                    .background(palette.controlBtnBg)
                    .clickable(onClick = onNext),
                contentAlignment = Alignment.Center
            ) {
                Icon(
                    Icons.Rounded.SkipNext,
                    contentDescription = "下一首",
                    tint = palette.primaryText,
                    modifier = Modifier.size(24.dp)
                )
            }

            // Mode label pill for clarity
            Box(
                modifier = Modifier
                    .height(40.dp)
                    .clip(RoundedCornerShape(50))
                    .background(palette.controlBtnBg)
                    .clickable(onClick = onModeCycle)
                    .padding(horizontal = 12.dp),
                contentAlignment = Alignment.Center
            ) {
                Text(
                    text = state.settings.playMode.label,
                    color = palette.secondaryText,
                    fontSize = 11.5.sp
                )
            }
        }
    }
}

@Composable
private fun SearchAndLinkBar(
    value: String,
    onValueChange: (String) -> Unit,
    isSearching: Boolean,
    palette: BiliPillPalette,
    onSubmit: () -> Unit
) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(50))
            .background(palette.surface)
            .padding(start = 16.dp, end = 6.dp, top = 5.dp, bottom = 5.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Box(modifier = Modifier.weight(1f)) {
            if (value.isEmpty()) {
                Text(
                    text = "搜歌名，或粘贴收藏夹 / 合集 / BV 链接",
                    color = palette.mutedText,
                    fontSize = 12.5.sp,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis
                )
            }
            BasicTextField(
                value = value,
                onValueChange = onValueChange,
                singleLine = true,
                textStyle = TextStyle(color = palette.primaryText, fontSize = 13.sp),
                cursorBrush = SolidColor(palette.accent),
                keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
                keyboardActions = KeyboardActions(onSearch = { onSubmit() }),
                modifier = Modifier.fillMaxWidth()
            )
        }
        if (value.isNotEmpty()) {
            IconButton(onClick = { onValueChange("") }, modifier = Modifier.size(30.dp)) {
                Icon(Icons.Rounded.Close, contentDescription = "清除", tint = palette.mutedText, modifier = Modifier.size(16.dp))
            }
        }
        Box(
            modifier = Modifier
                .size(34.dp)
                .clip(CircleShape)
                .background(palette.accent)
                .clickable(enabled = !isSearching, onClick = onSubmit),
            contentAlignment = Alignment.Center
        ) {
            if (isSearching) {
                CircularProgressIndicator(color = Color.White, strokeWidth = 2.dp, modifier = Modifier.size(16.dp))
            } else {
                Icon(Icons.Rounded.Search, contentDescription = "搜索/加载", tint = Color.White, modifier = Modifier.size(18.dp))
            }
        }
    }
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun SearchResultRowItem(
    track: TrackItem,
    inQueue: Boolean,
    palette: BiliPillPalette,
    onPlayNow: () -> Unit,
    onInsertNext: () -> Unit,
    onToggleQueue: () -> Unit
) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(12.dp))
            .background(if (inQueue) palette.accentSoft else Color.Transparent)
            .combinedClickable(
                onClick = onPlayNow,
                onLongClick = onInsertNext
            )
            .padding(start = 10.dp, end = 6.dp, top = 8.dp, bottom = 8.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = track.title,
                color = palette.primaryText,
                fontSize = 13.sp,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis
            )
            val meta = buildList {
                if (track.author.isNotBlank()) add(track.author)
                if (track.typeName.isNotBlank()) add(track.typeName)
                if (track.playCountText.isNotBlank()) add("${track.playCountText}播")
            }.joinToString(" · ")
            if (meta.isNotBlank()) {
                Text(
                    text = meta,
                    color = palette.mutedText,
                    fontSize = 10.5.sp,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis
                )
            }
        }

        if (track.durationText.isNotBlank()) {
            Text(
                text = track.durationText,
                color = palette.mutedText,
                fontSize = 11.sp,
                modifier = Modifier.padding(horizontal = 6.dp)
            )
        }

        Box(
            modifier = Modifier
                .size(28.dp)
                .clip(CircleShape)
                .background(if (inQueue) palette.accent else palette.controlBtnBg)
                .clickable(onClick = onToggleQueue),
            contentAlignment = Alignment.Center
        ) {
            Icon(
                if (inQueue) Icons.Rounded.Check else Icons.Rounded.Add,
                contentDescription = if (inQueue) "已在播放列表" else "加入播放列表",
                tint = if (inQueue) Color.White else palette.primaryText,
                modifier = Modifier.size(16.dp)
            )
        }
    }
}

@Composable
private fun FolderPillsRow(
    folders: List<FavFolder>,
    selectedId: Long,
    selectedType: com.yoocoos.bilipill.data.PlaylistSourceType,
    palette: BiliPillPalette,
    onSelect: (FavFolder) -> Unit,
    onRefresh: () -> Unit
) {
    LazyRow(
        horizontalArrangement = Arrangement.spacedBy(8.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        items(folders, key = { "${it.sourceType}_${it.id}" }) { folder ->
            val selected = folder.id == selectedId && folder.sourceType == selectedType
            Box(
                modifier = Modifier
                    .clip(RoundedCornerShape(50))
                    .background(if (selected) palette.accent else palette.surface)
                    .clickable { onSelect(folder) }
                    .padding(horizontal = 13.dp, vertical = 7.dp)
            ) {
                Text(
                    text = "${folder.title} ${folder.displayCount}".trim(),
                    color = if (selected) Color.White else palette.primaryText,
                    fontSize = 12.sp,
                    fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Normal,
                    maxLines = 1
                )
            }
        }
        item {
            Box(
                modifier = Modifier
                    .size(32.dp)
                    .clip(CircleShape)
                    .background(palette.surface)
                    .clickable(onClick = onRefresh),
                contentAlignment = Alignment.Center
            ) {
                Icon(Icons.Rounded.Refresh, contentDescription = "刷新", tint = palette.secondaryText, modifier = Modifier.size(16.dp))
            }
        }
    }
}

@Composable
private fun TrackRowItem(
    track: TrackItem,
    isSelected: Boolean,
    palette: BiliPillPalette,
    onClick: () -> Unit,
    onRemove: () -> Unit
) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(12.dp))
            .background(if (isSelected) palette.surfaceHighlight else Color.Transparent)
            .clickable(onClick = onClick)
            .padding(start = 10.dp, end = 4.dp, top = 8.dp, bottom = 8.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        if (isSelected) {
            Box(
                modifier = Modifier
                    .width(3.dp)
                    .height(22.dp)
                    .clip(RoundedCornerShape(2.dp))
                    .background(palette.accent)
            )
            Spacer(modifier = Modifier.width(8.dp))
        }

        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = track.title,
                color = if (isSelected) palette.accent else palette.primaryText,
                fontSize = 13.sp,
                fontWeight = if (isSelected) FontWeight.SemiBold else FontWeight.Normal,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis
            )
            if (track.author.isNotBlank()) {
                Text(
                    text = track.author,
                    color = palette.mutedText,
                    fontSize = 11.sp,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis
                )
            }
        }

        if (track.durationText.isNotBlank()) {
            Text(
                text = track.durationText,
                color = palette.mutedText,
                fontSize = 11.sp,
                modifier = Modifier.padding(horizontal = 6.dp)
            )
        }

        IconButton(onClick = onRemove, modifier = Modifier.size(28.dp)) {
            Icon(
                Icons.Rounded.Close,
                contentDescription = "移除",
                tint = palette.mutedText,
                modifier = Modifier.size(14.dp)
            )
        }
    }
}

@Composable
private fun SettingsDialog(
    state: PlayerUiState,
    palette: BiliPillPalette,
    onDismiss: () -> Unit,
    onSelectTheme: (AppThemeMode) -> Unit,
    onToggleRemoteApi: (Boolean) -> Unit,
    onCopyApiUrl: (String) -> Unit,
    onLoginClick: () -> Unit,
    onLogoutClick: () -> Unit,
    onClearPlaylist: () -> Unit
) {
    Dialog(onDismissRequest = onDismiss) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .clip(RoundedCornerShape(22.dp))
                .background(if (palette.isDark) Color(0xFF1C1B20) else Color(0xFFFFFFFF))
                .padding(18.dp),
            verticalArrangement = Arrangement.spacedBy(14.dp)
        ) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                Text(
                    text = "设置与主题",
                    color = palette.primaryText,
                    fontSize = 16.sp,
                    fontWeight = FontWeight.SemiBold
                )
                IconButton(onClick = onDismiss, modifier = Modifier.size(28.dp)) {
                    Icon(Icons.Rounded.Close, contentDescription = "关闭", tint = palette.secondaryText)
                }
            }

            // Theme selector (3 presets)
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text("外观主题", color = palette.secondaryText, fontSize = 12.sp)
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    AppThemeMode.entries.forEach { mode ->
                        val active = state.settings.themeMode == mode
                        Box(
                            modifier = Modifier
                                .weight(1f)
                                .clip(RoundedCornerShape(12.dp))
                                .background(if (active) palette.accent else palette.surfaceElevated)
                                .clickable { onSelectTheme(mode) }
                                .padding(vertical = 9.dp),
                            contentAlignment = Alignment.Center
                        ) {
                            Text(
                                text = mode.label,
                                color = if (active) Color.White else palette.primaryText,
                                fontSize = 12.sp,
                                fontWeight = if (active) FontWeight.SemiBold else FontWeight.Normal
                            )
                        }
                    }
                }
            }

            // Optional 22333 AI Remote API toggle
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(14.dp))
                    .background(palette.surfaceElevated)
                    .padding(horizontal = 12.dp, vertical = 10.dp),
                verticalArrangement = Arrangement.spacedBy(6.dp)
            ) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.SpaceBetween
                ) {
                    Column(modifier = Modifier.weight(1f)) {
                        Text("AI 局域网接口 (22333)", color = palette.primaryText, fontSize = 13.sp, fontWeight = FontWeight.Medium)
                        Text("开启后局域网 AI 助手可远程点歌与切歌", color = palette.mutedText, fontSize = 11.sp)
                    }
                    Switch(
                        checked = state.apiRunning,
                        onCheckedChange = onToggleRemoteApi,
                        colors = SwitchDefaults.colors(checkedThumbColor = Color.White, checkedTrackColor = palette.accent)
                    )
                }

                if (state.apiRunning) {
                    val apiUrl = "http://${state.localIp}:${state.settings.apiPort}"
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clip(RoundedCornerShape(10.dp))
                            .background(palette.accentSoft)
                            .clickable { onCopyApiUrl(apiUrl) }
                            .padding(horizontal = 10.dp, vertical = 7.dp),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.SpaceBetween
                    ) {
                        Text(apiUrl, color = palette.accent, fontSize = 12.sp, fontWeight = FontWeight.Medium)
                        Icon(Icons.Rounded.ContentCopy, contentDescription = "复制", tint = palette.accent, modifier = Modifier.size(15.dp))
                    }
                }
            }

            // Account & Playlist Actions
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(8.dp)
            ) {
                Box(
                    modifier = Modifier
                        .weight(1f)
                        .clip(RoundedCornerShape(12.dp))
                        .background(if (state.settings.userMid > 0L) palette.surfaceElevated else palette.accent)
                        .clickable(onClick = if (state.settings.userMid > 0L) onLogoutClick else onLoginClick)
                        .padding(vertical = 10.dp),
                    contentAlignment = Alignment.Center
                ) {
                    Text(
                        text = if (state.settings.userMid > 0L) "退出 B 站账号" else "登录 B 站账号",
                        color = if (state.settings.userMid > 0L) palette.primaryText else Color.White,
                        fontSize = 12.5.sp,
                        fontWeight = FontWeight.Medium
                    )
                }

                Box(
                    modifier = Modifier
                        .clip(RoundedCornerShape(12.dp))
                        .background(palette.surfaceElevated)
                        .clickable(onClick = onClearPlaylist)
                        .padding(horizontal = 14.dp, vertical = 10.dp),
                    contentAlignment = Alignment.Center
                ) {
                    Icon(Icons.Rounded.DeleteOutline, contentDescription = "清空列表", tint = palette.secondaryText, modifier = Modifier.size(18.dp))
                }
            }

            Text(
                text = "BiliPill Android · Gemini 4 Neon & 鸢克斯",
                color = palette.mutedText,
                fontSize = 11.sp,
                modifier = Modifier.align(Alignment.CenterHorizontally)
            )
        }
    }
}

private fun formatMs(ms: Long): String {
    if (ms <= 0L) return "00:00"
    val totalSec = ms / 1000L
    val h = totalSec / 3600L
    val m = (totalSec % 3600L) / 60L
    val s = totalSec % 60L
    return if (h > 0L) String.format("%d:%02d:%02d", h, m, s)
    else String.format("%02d:%02d", m, s)
}
