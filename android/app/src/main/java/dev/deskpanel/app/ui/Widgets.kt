package dev.deskpanel.app.ui

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import dev.deskpanel.protocol.LayoutWidget
import dev.deskpanel.protocol.MetricSample
import dev.deskpanel.protocol.NO_VALUE
import dev.deskpanel.protocol.ProcessFrame
import dev.deskpanel.protocol.flag
import dev.deskpanel.protocol.formatBytes
import dev.deskpanel.protocol.formatMetric
import dev.deskpanel.protocol.fraction
import dev.deskpanel.protocol.text
import dev.deskpanel.protocol.valueMetricIds
import java.time.LocalTime
import java.time.format.DateTimeFormatter
import kotlinx.coroutines.delay
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.intOrNull

/** Everything a tile needs to draw itself and send its controls. */
class WidgetData(
    val metrics: Map<String, MetricSample>,
    val history: Map<String, List<Double>>,
    val processes: ProcessFrame?,
    val colors: DashboardColors,
    val onAction: (String, JsonObject?) -> Unit
)

@Composable
fun WidgetTile(widget: LayoutWidget, data: WidgetData, modifier: Modifier = Modifier) {
    val colors = data.colors
    val title = widget.title ?: defaultTitle(widget.type)
    val primary = widget.valueMetricIds().firstOrNull()?.let(data.metrics::get)
    val tapAction = widget.actionIds.firstOrNull()?.takeIf { widget.type in TapToAct }
    Box(
        modifier = modifier
            .padding(4.dp)
            .background(colors.tile, RoundedCornerShape(12.dp))
            .border(1.dp, colors.border, RoundedCornerShape(12.dp))
            .then(
                if (tapAction != null) {
                    Modifier.clickable(role = Role.Button, onClickLabel = title) { data.onAction(tapAction, null) }
                } else {
                    Modifier
                }
            )
            .padding(10.dp)
    ) {
        when (widget.type) {
            "metric.gauge" -> GaugeTile(title, primary, widget, colors)
            "metric.sparkline" -> SparklineTile(title, primary, widget, data)
            "processes.top" -> ProcessesTile(title, widget, data)
            "media.nowPlaying" -> MediaTile(title, data)
            "mic.mute" -> MicTile(title, data.metrics["mic.muted"], colors)
            "display.brightness" -> BrightnessTile(title, primary, data)
            "action.button" -> ButtonTile(title, primary, widget, colors)
            "agent.approval" -> NoteTile(title, "Approval requests from AI tools pop up here.", colors)
            "mixer.apps" -> NoteTile(title, "Per-app volume is not available yet.", colors)
            "clock" -> ClockTile(widget, colors)
            else -> ValueTile(title, formatMetric(primary, widget.decimals()), colors)
        }
    }
}

private val TapToAct = setOf("action.button", "mic.mute", "metric.tile", "webhook.tile", "metric.gauge")

private fun defaultTitle(type: String) = when (type) {
    "media.nowPlaying" -> "Now playing"
    "processes.top" -> "Top apps"
    "mic.mute" -> "Microphone"
    "display.brightness" -> "Brightness"
    "agent.approval" -> "AI approvals"
    "clock" -> "Clock"
    else -> type.substringAfter('.').replaceFirstChar { it.uppercase() }
}

private fun LayoutWidget.configString(key: String): String? = (config?.get(key) as? JsonPrimitive)?.contentOrNull
private fun LayoutWidget.configInt(key: String): Int? = (config?.get(key) as? JsonPrimitive)?.intOrNull
private fun LayoutWidget.decimals(): Int? = configInt("decimals")

@Composable
private fun Label(text: String, colors: DashboardColors) {
    Text(text, color = colors.label, fontSize = 13.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
}

@Composable
private fun BigValue(text: String, colors: DashboardColors, modifier: Modifier = Modifier) {
    Text(
        text,
        color = if (text == NO_VALUE) colors.label else colors.value,
        fontSize = 26.sp,
        fontWeight = FontWeight.SemiBold,
        maxLines = 1,
        overflow = TextOverflow.Ellipsis,
        modifier = modifier
    )
}

@Composable
private fun TileColumn(description: String, content: @Composable ColumnScope.() -> Unit) {
    Column(
        Modifier.fillMaxSize().semantics(mergeDescendants = true) { contentDescription = description },
        verticalArrangement = Arrangement.spacedBy(4.dp),
        content = content
    )
}

@Composable
private fun ValueTile(title: String, value: String, colors: DashboardColors) {
    TileColumn("$title: ${spoken(value)}") {
        Label(title, colors)
        BigValue(value, colors)
    }
}

@Composable
private fun GaugeTile(title: String, sample: MetricSample?, widget: LayoutWidget, colors: DashboardColors) {
    val value = formatMetric(sample, widget.decimals())
    TileColumn("$title: ${spoken(value)}") {
        Label(title, colors)
        BigValue(value, colors)
        Spacer(Modifier.weight(1f))
        val fraction = sample?.fraction()
        if (fraction != null) {
            LinearProgressIndicator(
                progress = { fraction },
                color = if (fraction > 0.9f) colors.warning else colors.accent,
                trackColor = colors.border,
                modifier = Modifier.fillMaxWidth().height(6.dp)
            )
        }
    }
}

@Composable
private fun SparklineTile(title: String, sample: MetricSample?, widget: LayoutWidget, data: WidgetData) {
    val colors = data.colors
    val value = formatMetric(sample, widget.decimals())
    val limit = widget.configInt("sparklinePoints") ?: 120
    val points = sample?.id?.let(data.history::get)?.takeLast(limit).orEmpty()
    TileColumn("$title: ${spoken(value)}") {
        Label(title, colors)
        BigValue(value, colors)
        Canvas(Modifier.fillMaxWidth().weight(1f).heightIn(min = 12.dp)) {
            if (points.size < 2) return@Canvas
            val lo = points.min()
            val hi = points.max()
            val range = (hi - lo).takeIf { it > 0 } ?: 1.0
            val path = Path()
            points.forEachIndexed { i, v ->
                val x = size.width * i / (points.size - 1)
                val y = size.height * (1f - ((v - lo) / range).toFloat())
                if (i == 0) path.moveTo(x, y) else path.lineTo(x, y)
            }
            drawPath(path, colors.accent, style = Stroke(width = 2.dp.toPx()))
        }
    }
}

@Composable
private fun ProcessesTile(title: String, widget: LayoutWidget, data: WidgetData) {
    val colors = data.colors
    val frame = data.processes
    val byRam = (widget.configString("processSort") ?: frame?.sort) == "ram"
    val limit = widget.configInt("processLimit") ?: 5
    val rows = frame?.processes?.let { list ->
        if (byRam) list.sortedByDescending { it.ramBytes } else list
    }?.take(limit).orEmpty()
    val spokenRows = rows.joinToString(", ") { it.name }
    TileColumn("$title: ${spokenRows.ifEmpty { "no data yet" }}") {
        Label(title, colors)
        if (rows.isEmpty()) {
            Text(NO_VALUE, color = colors.label)
        }
        rows.forEach { process ->
            Row(Modifier.fillMaxWidth()) {
                Text(process.name, color = colors.value, fontSize = 14.sp, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f))
                Text(
                    if (byRam) formatBytes(process.ramBytes.toDouble()) else "${"%.0f".format(process.cpuPercent)}%",
                    color = colors.label,
                    fontSize = 14.sp
                )
            }
        }
    }
}

@Composable
private fun MediaTile(title: String, data: WidgetData) {
    val colors = data.colors
    val song = data.metrics["media.title"]?.text()
    val artist = data.metrics["media.artist"]?.text()
    val playing = data.metrics["media.playing"]?.flag() == true
    Column(Modifier.fillMaxSize(), verticalArrangement = Arrangement.spacedBy(2.dp)) {
        Column(Modifier.semantics(mergeDescendants = true) {
            contentDescription = if (song == null) "$title: nothing playing" else "$title: $song${artist?.let { " by $it" } ?: ""}"
        }) {
            Label(title, colors)
            Text(song ?: "Nothing playing", color = colors.value, fontSize = 18.sp, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
            artist?.let { Text(it, color = colors.label, fontSize = 14.sp, maxLines = 1, overflow = TextOverflow.Ellipsis) }
        }
        Spacer(Modifier.weight(1f))
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceEvenly) {
            ControlButton("\u23EE\uFE0E", "Previous track", colors) { data.onAction("media.previous", null) }
            ControlButton(if (playing) "\u23F8\uFE0E" else "\u25B6\uFE0E", if (playing) "Pause" else "Play", colors) { data.onAction("media.playPause", null) }
            ControlButton("\u23ED\uFE0E", "Next track", colors) { data.onAction("media.next", null) }
        }
    }
}

@Composable
private fun MicTile(title: String, sample: MetricSample?, colors: DashboardColors) {
    val muted = sample?.flag()
    val state = when (muted) {
        true -> "Muted"
        false -> "Live"
        null -> NO_VALUE
    }
    TileColumn("$title: $state. Double tap to toggle.") {
        Label(title, colors)
        Text(
            state,
            color = when (muted) {
                true -> colors.warning
                false -> colors.accent
                null -> colors.label
            },
            fontSize = 26.sp,
            fontWeight = FontWeight.SemiBold
        )
    }
}

@Composable
private fun BrightnessTile(title: String, sample: MetricSample?, data: WidgetData) {
    val colors = data.colors
    val value = formatMetric(sample)
    Column(Modifier.fillMaxSize(), verticalArrangement = Arrangement.spacedBy(2.dp)) {
        Column(Modifier.semantics(mergeDescendants = true) { contentDescription = "$title: ${spoken(value)}" }) {
            Label(title, colors)
            BigValue(value, colors)
        }
        Spacer(Modifier.weight(1f))
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceEvenly) {
            ControlButton("\u2212", "Dimmer", colors) { data.onAction("display.brightnessDown", null) }
            ControlButton("+", "Brighter", colors) { data.onAction("display.brightnessUp", null) }
        }
    }
}

@Composable
private fun ButtonTile(title: String, sample: MetricSample?, widget: LayoutWidget, colors: DashboardColors) {
    val value = sample?.let { formatMetric(it, widget.decimals()) }
    TileColumn(listOfNotNull(title, value?.let(::spoken)).joinToString(": ")) {
        Spacer(Modifier.weight(1f))
        Text(title, color = colors.value, fontSize = 18.sp, fontWeight = FontWeight.SemiBold, maxLines = 2, overflow = TextOverflow.Ellipsis)
        value?.let { Text(it, color = colors.label, fontSize = 14.sp) }
        Spacer(Modifier.weight(1f))
    }
}

@Composable
private fun NoteTile(title: String, note: String, colors: DashboardColors) {
    TileColumn("$title. $note") {
        Label(title, colors)
        Text(note, color = colors.label, fontSize = 13.sp)
    }
}

@Composable
private fun ClockTile(widget: LayoutWidget, colors: DashboardColors) {
    val pattern = if (widget.configString("clockFormat") == "12h") "h:mm a" else "HH:mm"
    val formatter = remember(pattern) { DateTimeFormatter.ofPattern(pattern) }
    var now by remember { mutableStateOf(LocalTime.now()) }
    LaunchedEffect(Unit) {
        while (true) {
            now = LocalTime.now()
            delay(1_000L * (60 - now.second).coerceAtLeast(1))
        }
    }
    val text = now.format(formatter)
    Box(Modifier.fillMaxSize().semantics { contentDescription = "Time $text" }, contentAlignment = Alignment.Center) {
        Text(text, color = colors.value, fontSize = 34.sp, fontWeight = FontWeight.Light)
    }
}

@Composable
private fun ControlButton(glyph: String, description: String, colors: DashboardColors, onClick: () -> Unit) {
    TextButton(
        onClick = onClick,
        modifier = Modifier.widthIn(min = 48.dp).heightIn(min = 48.dp).semantics { contentDescription = description }
    ) {
        Text(glyph, color = colors.value, fontSize = 22.sp)
    }
}

/** Screen readers say "--" as "dash dash"; say what it means instead. */
private fun spoken(value: String) = if (value == NO_VALUE) "no data" else value
