package com.yoocoos.bilipill.ui

import android.annotation.SuppressLint
import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.graphics.Bitmap
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.provider.MediaStore
import android.webkit.CookieManager
import android.webkit.WebResourceRequest
import android.webkit.WebView
import android.webkit.WebViewClient
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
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
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.Download
import androidx.compose.material.icons.rounded.OpenInNew
import androidx.compose.material.icons.rounded.Refresh
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.google.zxing.BarcodeFormat
import com.google.zxing.EncodeHintType
import com.google.zxing.qrcode.QRCodeWriter
import com.yoocoos.bilipill.data.BiliApi
import kotlinx.coroutines.delay
import java.net.URLEncoder

private const val DESKTOP_CHROME_UA =
    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36"
private const val DESKTOP_LOGIN_URL = "https://passport.bilibili.com/login"

@SuppressLint("SetJavaScriptEnabled")
@Composable
fun BiliLoginDialog(
    api: BiliApi,
    palette: BiliPillPalette,
    onDismiss: () -> Unit,
    onLoginCaptured: (String) -> Unit
) {
    val context = LocalContext.current
    var tabIndex by remember { mutableIntStateOf(0) } // 0 = Native App Auth / QR, 1 = Desktop Web fallback
    var captured by remember { mutableStateOf(false) }

    // QR state
    var refreshNonce by remember { mutableIntStateOf(0) }
    var qrSession by remember { mutableStateOf<BiliApi.QrSession?>(null) }
    var qrBitmap by remember { mutableStateOf<Bitmap?>(null) }
    var qrStatus by remember { mutableStateOf("正在生成官方登录授权码…") }
    var saveNotice by remember { mutableStateOf("") }

    // Fetch & poll QR code when on Tab 0
    LaunchedEffect(tabIndex, refreshNonce) {
        if (tabIndex != 0) return@LaunchedEffect
        qrSession = null
        qrBitmap = null
        qrStatus = "正在生成官方登录授权码…"
        saveNotice = ""

        val session = runCatching { api.generateQrCode() }.getOrElse {
            qrStatus = "获取授权码失败：${it.message}"
            return@LaunchedEffect
        }
        qrSession = session
        qrBitmap = renderQrBitmap(session.url, 560)
        qrStatus = "点下方按钮一键跳转 B 站 App 确认，或扫码登录"

        while (!captured && tabIndex == 0) {
            delay(1800L)
            val poll = runCatching { api.pollQrCode(session.qrcodeKey) }.getOrNull() ?: continue
            qrStatus = poll.message
            if (poll.status == "success" && poll.cookieHeader.isNotBlank()) {
                captured = true
                onLoginCaptured(poll.cookieHeader)
                break
            }
            if (poll.status == "expired" || poll.status == "error") break
        }
    }

    fun tryExtractWebCookies(): String? {
        val cm = CookieManager.getInstance()
        val merged = linkedMapOf<String, String>()
        listOf("https://www.bilibili.com", "https://api.bilibili.com", "https://passport.bilibili.com").forEach { domain ->
            cm.getCookie(domain)?.split(";")?.forEach { raw ->
                val pair = raw.trim()
                val eq = pair.indexOf('=')
                if (eq > 0) merged[pair.substring(0, eq).trim()] = pair.substring(eq + 1).trim()
            }
        }
        if (merged["SESSDATA"].isNullOrBlank()) return null
        return merged.entries.joinToString("; ") { "${it.key}=${it.value}" }
    }

    LaunchedEffect(tabIndex) {
        if (tabIndex != 1) return@LaunchedEffect
        while (!captured && tabIndex == 1) {
            delay(1200L)
            tryExtractWebCookies()?.let { ck ->
                captured = true
                onLoginCaptured(ck)
            }
        }
    }

    Dialog(
        onDismissRequest = onDismiss,
        properties = DialogProperties(usePlatformDefaultWidth = false)
    ) {
        Column(
            modifier = Modifier
                .fillMaxSize()
                .background(if (palette.isDark) Color(0xFF16151A) else Color(0xFFF6F6F9))
                .statusBarsPadding()
                .navigationBarsPadding()
        ) {
            // Top bar
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 14.dp, vertical = 10.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.SpaceBetween
            ) {
                Text(
                    text = "登录哔哩哔哩",
                    color = palette.primaryText,
                    fontSize = 17.sp,
                    fontWeight = FontWeight.SemiBold
                )
                IconButton(onClick = onDismiss) {
                    Icon(Icons.Rounded.Close, contentDescription = "关闭", tint = palette.primaryText)
                }
            }

            // Clean two-tab switcher
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 18.dp)
                    .clip(RoundedCornerShape(14.dp))
                    .background(palette.surfaceElevated)
                    .padding(4.dp),
                horizontalArrangement = Arrangement.spacedBy(4.dp)
            ) {
                listOf("B 站 App 授权 / 扫码", "网页版登录").forEachIndexed { idx, label ->
                    val active = tabIndex == idx
                    Box(
                        modifier = Modifier
                            .weight(1f)
                            .clip(RoundedCornerShape(10.dp))
                            .background(if (active) palette.accent else Color.Transparent)
                            .clickable { tabIndex = idx }
                            .padding(vertical = 9.dp),
                        contentAlignment = Alignment.Center
                    ) {
                        Text(
                            text = label,
                            color = if (active) Color.White else palette.secondaryText,
                            fontSize = 13.sp,
                            fontWeight = if (active) FontWeight.SemiBold else FontWeight.Normal
                        )
                    }
                }
            }

            Spacer(modifier = Modifier.height(14.dp))

            if (tabIndex == 0) {
                // 100% Native Compose Auth UI (zero overlap, matches BiliPill theme)
                Column(
                    modifier = Modifier
                        .fillMaxWidth()
                        .weight(1f)
                        .padding(horizontal = 24.dp),
                    horizontalAlignment = Alignment.CenterHorizontally,
                    verticalArrangement = Arrangement.Center
                ) {
                    Box(
                        modifier = Modifier
                            .size(216.dp)
                            .clip(RoundedCornerShape(22.dp))
                            .background(Color.White)
                            .padding(14.dp),
                        contentAlignment = Alignment.Center
                    ) {
                        val bmp = qrBitmap
                        if (bmp != null) {
                            Image(
                                bitmap = bmp.asImageBitmap(),
                                contentDescription = "B 站登录二维码",
                                modifier = Modifier.fillMaxSize()
                            )
                        } else {
                            CircularProgressIndicator(color = palette.accent, strokeWidth = 2.6.dp)
                        }
                    }

                    Spacer(modifier = Modifier.height(16.dp))

                    Text(
                        text = qrStatus,
                        color = palette.primaryText,
                        fontSize = 13.5.sp,
                        fontWeight = FontWeight.Medium,
                        textAlign = TextAlign.Center
                    )

                    if (saveNotice.isNotBlank()) {
                        Spacer(modifier = Modifier.height(6.dp))
                        Text(
                            text = saveNotice,
                            color = palette.accent,
                            fontSize = 12.sp,
                            textAlign = TextAlign.Center
                        )
                    }

                    Spacer(modifier = Modifier.height(22.dp))

                    // Primary one-tap launch official Bilibili App confirm page!
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clip(RoundedCornerShape(50))
                            .background(palette.accent)
                            .clickable(enabled = qrSession != null) {
                                val targetUrl = qrSession?.url ?: return@clickable
                                val launched = launchBilibiliAppForAuth(context, targetUrl)
                                saveNotice = if (launched) {
                                    "已拉起 B 站，点击「确认登录」后切回本软件即可"
                                } else {
                                    "未检测到 B 站 App，可点下方「保存二维码」或切换网页登录"
                                }
                            }
                            .padding(vertical = 13.dp),
                        horizontalArrangement = Arrangement.Center,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Icon(Icons.Rounded.OpenInNew, contentDescription = null, tint = Color.White, modifier = Modifier.size(18.dp))
                        Spacer(modifier = Modifier.width(8.dp))
                        Text(
                            text = "一键跳转 B 站 App 确认登录",
                            color = Color.White,
                            fontSize = 14.5.sp,
                            fontWeight = FontWeight.SemiBold
                        )
                    }

                    Spacer(modifier = Modifier.height(12.dp))

                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(10.dp)
                    ) {
                        Row(
                            modifier = Modifier
                                .weight(1f)
                                .clip(RoundedCornerShape(50))
                                .background(palette.surfaceElevated)
                                .clickable(enabled = qrBitmap != null) {
                                    val ok = qrBitmap?.let { saveBitmapToGallery(context, it) } == true
                                    saveNotice = if (ok) "二维码已保存到相册，打开 B 站扫一扫选图即可" else "保存失败，请直接扫码或切网页登录"
                                }
                                .padding(vertical = 11.dp),
                            horizontalArrangement = Arrangement.Center,
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Icon(Icons.Rounded.Download, contentDescription = null, tint = palette.primaryText, modifier = Modifier.size(16.dp))
                            Spacer(modifier = Modifier.width(6.dp))
                            Text("保存二维码", color = palette.primaryText, fontSize = 13.sp)
                        }

                        Row(
                            modifier = Modifier
                                .weight(1f)
                                .clip(RoundedCornerShape(50))
                                .background(palette.surfaceElevated)
                                .clickable { refreshNonce++ }
                                .padding(vertical = 11.dp),
                            horizontalArrangement = Arrangement.Center,
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Icon(Icons.Rounded.Refresh, contentDescription = null, tint = palette.primaryText, modifier = Modifier.size(16.dp))
                            Spacer(modifier = Modifier.width(6.dp))
                            Text("刷新二维码", color = palette.primaryText, fontSize = 13.sp)
                        }
                    }

                    Spacer(modifier = Modifier.height(18.dp))

                    Text(
                        text = "说明：点击上方粉色按钮会直接调起手机已登录的 B 站 App，确认后自动返回同步收藏夹，无需输入手机号或验证码。",
                        color = palette.mutedText,
                        fontSize = 11.5.sp,
                        textAlign = TextAlign.Center,
                        lineHeight = 17.sp
                    )
                }
            } else {
                // Tab 1: Full Desktop Web Login fallback (completely avoids broken H5 overlapping page)
                AndroidView(
                    modifier = Modifier
                        .fillMaxWidth()
                        .weight(1f),
                    factory = { ctx ->
                        CookieManager.getInstance().setAcceptCookie(true)
                        WebView(ctx).apply {
                            setBackgroundColor(android.graphics.Color.WHITE)
                            CookieManager.getInstance().setAcceptThirdPartyCookies(this, true)
                            settings.javaScriptEnabled = true
                            settings.domStorageEnabled = true
                            settings.textZoom = 100
                            settings.useWideViewPort = true
                            settings.loadWithOverviewMode = true
                            settings.builtInZoomControls = true
                            settings.displayZoomControls = false
                            settings.userAgentString = DESKTOP_CHROME_UA
                            webViewClient = object : WebViewClient() {
                                override fun shouldOverrideUrlLoading(
                                    view: WebView?,
                                    request: WebResourceRequest?
                                ): Boolean {
                                    val u = request?.url?.toString() ?: return false
                                    return !u.startsWith("http://") && !u.startsWith("https://")
                                }
                            }
                            loadUrl(DESKTOP_LOGIN_URL)
                        }
                    }
                )
            }
        }
    }
}

private fun launchBilibiliAppForAuth(context: Context, qrUrl: String): Boolean {
    val encoded = URLEncoder.encode(qrUrl, "UTF-8")
    val schemes = listOf(
        "bilibili://browser/?url=$encoded",
        qrUrl
    )
    for (uriStr in schemes) {
        val ok = runCatching {
            val intent = Intent(Intent.ACTION_VIEW, Uri.parse(uriStr)).apply {
                addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                if (uriStr.startsWith("bilibili://")) {
                    setPackage("tv.danmaku.bili")
                }
            }
            context.startActivity(intent)
            true
        }.getOrDefault(false)
        if (ok) return true
    }
    return false
}

private fun renderQrBitmap(content: String, sizePx: Int): Bitmap {
    val hints = mapOf(
        EncodeHintType.CHARACTER_SET to "UTF-8",
        EncodeHintType.MARGIN to 1
    )
    val matrix = QRCodeWriter().encode(content, BarcodeFormat.QR_CODE, sizePx, sizePx, hints)
    val pixels = IntArray(sizePx * sizePx)
    for (y in 0 until sizePx) {
        val offset = y * sizePx
        for (x in 0 until sizePx) {
            pixels[offset + x] = if (matrix[x, y]) android.graphics.Color.BLACK else android.graphics.Color.WHITE
        }
    }
    return Bitmap.createBitmap(sizePx, sizePx, Bitmap.Config.ARGB_8888).apply {
        setPixels(pixels, 0, sizePx, 0, 0, sizePx, sizePx)
    }
}

private fun saveBitmapToGallery(context: Context, bitmap: Bitmap): Boolean {
    return runCatching {
        val values = ContentValues().apply {
            put(MediaStore.Images.Media.DISPLAY_NAME, "BiliPill_Login_QR_${System.currentTimeMillis()}.png")
            put(MediaStore.Images.Media.MIME_TYPE, "image/png")
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                put(MediaStore.Images.Media.RELATIVE_PATH, Environment.DIRECTORY_PICTURES + "/BiliPill")
                put(MediaStore.Images.Media.IS_PENDING, 1)
            }
        }
        val resolver = context.contentResolver
        val uri = resolver.insert(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, values) ?: return false
        resolver.openOutputStream(uri)?.use { out ->
            bitmap.compress(Bitmap.CompressFormat.PNG, 100, out)
        }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            values.clear()
            values.put(MediaStore.Images.Media.IS_PENDING, 0)
            resolver.update(uri, values, null, null)
        }
        true
    }.getOrDefault(false)
}
