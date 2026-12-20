package dev.deskpanel.app.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import dev.deskpanel.protocol.DeskLayout
import dev.deskpanel.protocol.GRID_COLS
import dev.deskpanel.protocol.GRID_ROWS
import dev.deskpanel.protocol.MetricSample
import dev.deskpanel.protocol.valueMetricIds

@Composable
fun DashboardScreen(
    layout: DeskLayout?,
    metrics: Map<String, MetricSample>,
    sparkline: List<Double>,
    shiftDp: Int,
    dimmed: Boolean,
    nightClock: Boolean,
    onAction: (String) -> Unit,
    onWake: () -> Unit
) {
    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black)
            .offset(shiftDp.dp, shiftDp.dp)
            .clickable(onClick = onWake)
    ) {
        val page = layout?.pages?.firstOrNull()
        if (page == null) {
            Text("Waiting for layout", color = Color.White, modifier = Modifier.padding(24.dp))
        } else {
            BoxWithConstraints(Modifier.fillMaxSize().padding(8.dp)) {
                val cellW = maxWidth / GRID_COLS
                val cellH = maxHeight / GRID_ROWS
                page.widgets.forEach { widget ->
                    val metric = widget.valueMetricIds().firstOrNull()?.let(metrics::get)
                    Box(
                        modifier = Modifier
                            .offset(cellW * widget.frame.x, cellH * widget.frame.y)
                            .size(cellW * widget.frame.w, cellH * widget.frame.h)
                            .padding(4.dp)
                            .border(1.dp, Color(0xFF243140))
                            .background(Color(0xFF101418))
                            .clickable(enabled = widget.type != "agent.approval" && widget.actionIds.isNotEmpty()) {
                                widget.actionIds.firstOrNull()?.let(onAction)
                            }
                            .padding(8.dp)
                    ) {
                        Column {
                            Text(widget.title ?: widget.type, color = Color(0xFF8AA0B5), fontSize = 12.sp)
                            Text(
                                metric?.value?.toString()?.trim('"') ?: if (widget.type == "metric.sparkline") sparkline.lastOrNull()?.toString() ?: "--" else "--",
                                color = Color.White,
                                fontSize = 22.sp
                            )
                        }
                    }
                }
            }
        }

        if (dimmed || nightClock) {
            Box(
                Modifier
                    .fillMaxSize()
                    .background(Color.Black.copy(alpha = if (nightClock) 0.92f else 0.55f))
                    .clickable(onClick = onWake)
            ) {
                if (nightClock) {
                    Text(
                        java.time.LocalTime.now().withNano(0).toString(),
                        color = Color(0xFF666666),
                        fontSize = 42.sp,
                        modifier = Modifier.padding(32.dp)
                    )
                }
            }
        }
    }
}
