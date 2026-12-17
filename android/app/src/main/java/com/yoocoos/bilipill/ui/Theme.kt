package com.yoocoos.bilipill.ui

import androidx.compose.ui.graphics.Color
import com.yoocoos.bilipill.data.AppThemeMode

data class BiliPillPalette(
    val isDark: Boolean,
    val useRadialGradient: Boolean,
    val bgCenter: Color,
    val bgMid: Color,
    val bgEdge: Color,
    val surface: Color,
    val surfaceElevated: Color,
    val surfaceHighlight: Color,
    val primaryText: Color,
    val secondaryText: Color,
    val mutedText: Color,
    val accent: Color,
    val accentSoft: Color,
    val ringOutline: Color,
    val ringTrack: Color,
    val controlBtnBg: Color,
    val divider: Color
)

fun paletteFor(mode: AppThemeMode): BiliPillPalette = when (mode) {
    // Soft warm charcoal-crimson radial spotlight (inspired by user's mockup, zero green, eye-friendly)
    AppThemeMode.DARK_GRADIENT -> BiliPillPalette(
        isDark = true,
        useRadialGradient = true,
        bgCenter = Color(0xFF332329),
        bgMid = Color(0xFF1F191D),
        bgEdge = Color(0xFF111013),
        surface = Color(0x66121115),
        surfaceElevated = Color(0x881A171C),
        surfaceHighlight = Color(0x36FB7299),
        primaryText = Color(0xFFF3F1F4),
        secondaryText = Color(0xFFA9A2AA),
        mutedText = Color(0xFF777179),
        accent = Color(0xFFFB7299),
        accentSoft = Color(0x2EFB7299),
        ringOutline = Color(0xCC0C0B0E),
        ringTrack = Color(0x30FFFFFF),
        controlBtnBg = Color(0x99121115),
        divider = Color(0x1EFFFFFF)
    )

    // Eye-friendly solid charcoal dark (soft dark gray, never harsh #000000)
    AppThemeMode.DARK_SOLID -> BiliPillPalette(
        isDark = true,
        useRadialGradient = false,
        bgCenter = Color(0xFF17171B),
        bgMid = Color(0xFF17171B),
        bgEdge = Color(0xFF17171B),
        surface = Color(0xFF212127),
        surfaceElevated = Color(0xFF292931),
        surfaceHighlight = Color(0x30FB7299),
        primaryText = Color(0xFFF2F2F5),
        secondaryText = Color(0xFFA0A0AC),
        mutedText = Color(0xFF70707C),
        accent = Color(0xFFFB7299),
        accentSoft = Color(0x28FB7299),
        ringOutline = Color(0xDD111115),
        ringTrack = Color(0x2BFFFFFF),
        controlBtnBg = Color(0xFF2B2B34),
        divider = Color(0x1AFFFFFF)
    )

    // Crisp soft warm-white light theme with refined rose-red accent
    AppThemeMode.LIGHT -> BiliPillPalette(
        isDark = false,
        useRadialGradient = false,
        bgCenter = Color(0xFFF5F4F7),
        bgMid = Color(0xFFF5F4F7),
        bgEdge = Color(0xFFF5F4F7),
        surface = Color(0xFFFFFFFF),
        surfaceElevated = Color(0xFFECEAF0),
        surfaceHighlight = Color(0x22E85480),
        primaryText = Color(0xFF1A191F),
        secondaryText = Color(0xFF686673),
        mutedText = Color(0xFF9694A1),
        accent = Color(0xFFE85480),
        accentSoft = Color(0x1FE85480),
        ringOutline = Color(0x26000000),
        ringTrack = Color(0x1F000000),
        controlBtnBg = Color(0xFFECEAF0),
        divider = Color(0x14000000)
    )
}
