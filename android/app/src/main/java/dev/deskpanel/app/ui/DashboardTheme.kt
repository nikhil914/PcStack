package dev.deskpanel.app.ui

import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.Immutable
import androidx.compose.ui.graphics.Color
import dev.deskpanel.protocol.DeskLayout

@Immutable
data class DashboardColors(
    val background: Color,
    val tile: Color,
    val border: Color,
    val label: Color,
    val value: Color,
    val accent: Color,
    val warning: Color,
    val isDark: Boolean
)

private val Dark = DashboardColors(
    background = Color(0xFF0B0E11),
    tile = Color(0xFF12171C),
    border = Color(0xFF243140),
    label = Color(0xFF8AA0B5),
    value = Color.White,
    accent = Color(0xFF5CC8FF),
    warning = Color(0xFFFFB074),
    isDark = true
)

private val Light = DashboardColors(
    background = Color(0xFFF2F4F7),
    tile = Color.White,
    border = Color(0xFFD5DCE3),
    label = Color(0xFF52606D),
    value = Color(0xFF101418),
    accent = Color(0xFF0B6FB8),
    warning = Color(0xFFB4530B),
    isDark = false
)

/** Colours for the layout's theme. OLED pure black applies to dark mode only. */
@Composable
fun dashboardColors(layout: DeskLayout?): DashboardColors {
    val dark = when (layout?.theme) {
        "light" -> false
        "auto" -> isSystemInDarkTheme()
        else -> true
    }
    if (!dark) return Light
    val pureBlack = layout?.oled?.pureBlack ?: true
    return if (pureBlack) Dark.copy(background = Color.Black, tile = Color(0xFF0A0D10)) else Dark
}
