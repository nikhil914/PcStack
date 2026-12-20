package dev.deskpanel.app.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.displayCutout
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.pager.HorizontalPager
import androidx.compose.foundation.pager.rememberPagerState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import dev.deskpanel.protocol.DeskLayout
import dev.deskpanel.protocol.LayoutPage
import dev.deskpanel.protocol.MetricSample
import dev.deskpanel.protocol.ProcessFrame
import java.time.LocalTime
import java.time.format.DateTimeFormatter
import kotlinx.coroutines.delay
import kotlinx.serialization.json.JsonObject

@Composable
fun DashboardScreen(
    layout: DeskLayout?,
    metrics: Map<String, MetricSample>,
    history: Map<String, List<Double>>,
    processes: ProcessFrame?,
    shiftDp: Int,
    dimmed: Boolean,
    nightClock: Boolean,
    onPageChanged: (String) -> Unit,
    onAction: (String, JsonObject?) -> Unit,
    onWake: () -> Unit
) {
    val colors = dashboardColors(layout)
    val wake by rememberUpdatedState(onWake)
    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(colors.background)
            // Any touch counts as activity, without taking the touch away from the tile under it.
            .pointerInput(Unit) {
                awaitPointerEventScope {
                    while (true) {
                        awaitPointerEvent(PointerEventPass.Initial)
                        wake()
                    }
                }
            }
            .windowInsetsPadding(WindowInsets.displayCutout)
            .offset(shiftDp.dp, shiftDp.dp)
    ) {
        val pages = layout?.pages.orEmpty()
        if (pages.isEmpty()) {
            Text(
                if (layout == null) "Waiting for the layout from your PC" else "This layout has no pages yet. Add some in the editor on your PC.",
                color = colors.label,
                modifier = Modifier.padding(24.dp)
            )
        } else {
            val data = WidgetData(metrics, history, processes, colors, onAction)
            val pagerState = rememberPagerState(pageCount = { pages.size })
            LaunchedEffect(pagerState.currentPage, pages) {
                pages.getOrNull(pagerState.currentPage)?.let { onPageChanged(it.id) }
            }
            Column(Modifier.fillMaxSize()) {
                HorizontalPager(
                    state = pagerState,
                    key = { pages[it].id },
                    modifier = Modifier.weight(1f).fillMaxWidth()
                ) { index ->
                    PageGrid(pages[index], data)
                }
                if (pages.size > 1) {
                    PageDots(pages, pagerState.currentPage, colors)
                }
            }
        }

        if (dimmed || nightClock) {
            Box(
                Modifier
                    .fillMaxSize()
                    .background(Color.Black.copy(alpha = if (nightClock) 0.94f else 0.6f))
                    .clickable(
                        interactionSource = remember { MutableInteractionSource() },
                        indication = null,
                        onClickLabel = "Wake the dashboard",
                        onClick = onWake
                    )
            ) {
                if (nightClock) {
                    NightClock(Modifier.align(Alignment.Center))
                }
            }
        }
    }
}

@Composable
private fun PageGrid(page: LayoutPage, data: WidgetData) {
    BoxWithConstraints(Modifier.fillMaxSize().padding(8.dp)) {
        val cols = page.grid.cols.coerceAtLeast(1)
        val rows = page.grid.rows.coerceAtLeast(1)
        val cellW = maxWidth / cols
        val cellH = maxHeight / rows
        page.widgets.forEach { widget ->
            WidgetTile(
                widget = widget,
                data = data,
                modifier = Modifier
                    .offset(cellW * widget.frame.x, cellH * widget.frame.y)
                    .size(cellW * widget.frame.w, cellH * widget.frame.h)
            )
        }
    }
}

@Composable
private fun PageDots(pages: List<LayoutPage>, current: Int, colors: DashboardColors) {
    Row(
        Modifier
            .fillMaxWidth()
            .padding(bottom = 6.dp)
            .semantics { contentDescription = "Page ${current + 1} of ${pages.size}: ${pages.getOrNull(current)?.title.orEmpty()}" },
        horizontalArrangement = Arrangement.Center
    ) {
        pages.indices.forEach { i ->
            Box(
                Modifier
                    .padding(horizontal = 4.dp)
                    .size(if (i == current) 8.dp else 6.dp)
                    .background(if (i == current) colors.accent else colors.border, CircleShape)
            )
        }
    }
}

@Composable
private fun NightClock(modifier: Modifier) {
    val context = LocalContext.current
    val formatter = remember {
        DateTimeFormatter.ofPattern(if (android.text.format.DateFormat.is24HourFormat(context)) "HH:mm" else "h:mm")
    }
    var now by remember { mutableStateOf(LocalTime.now()) }
    LaunchedEffect(Unit) {
        while (true) {
            now = LocalTime.now()
            delay(1_000L * (60 - now.second).coerceAtLeast(1))
        }
    }
    Text(now.format(formatter), color = Color(0xFF5A5A5A), fontSize = 56.sp, modifier = modifier)
}
