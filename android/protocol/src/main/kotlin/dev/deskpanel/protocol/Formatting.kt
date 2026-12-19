package dev.deskpanel.protocol

import java.util.Locale
import kotlin.math.abs
import kotlin.math.roundToLong
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.doubleOrNull

const val NO_VALUE = "--"

/** The sample's number, or null when it is missing, unavailable or not a number. */
fun MetricSample.number(): Double? =
    if (!available) null else (value as? JsonPrimitive)?.takeIf { !it.isString }?.doubleOrNull

fun MetricSample.flag(): Boolean? =
    if (!available) null else (value as? JsonPrimitive)?.takeIf { !it.isString }?.booleanOrNull

fun MetricSample.text(): String? {
    if (!available || value is JsonNull) return null
    val primitive = value as? JsonPrimitive ?: return null
    return primitive.content.takeIf { it.isNotBlank() }
}

/** A short display string for any metric, by its kind. */
fun formatMetric(sample: MetricSample?, decimals: Int? = null): String {
    if (sample == null || !sample.available) return NO_VALUE
    return when (sample.kind) {
        "percent" -> sample.number()?.let { "${fixed(it, decimals ?: 0)}%" }
        "bytes" -> sample.number()?.let(::formatBytes)
        "bytesPerSecond" -> sample.number()?.let { "${formatBytes(it)}/s" }
        "celsius" -> sample.number()?.let { "${fixed(it, decimals ?: 0)} °C" }
        "watts" -> sample.number()?.let { "${fixed(it, decimals ?: 0)} W" }
        "seconds" -> sample.number()?.let { formatDuration(it.toLong()) }
        "boolean" -> sample.flag()?.let { if (it) "On" else "Off" }
        "number" -> sample.number()?.let { fixed(it, decimals ?: if (it % 1.0 == 0.0) 0 else 1) + (sample.unit?.let { u -> " $u" } ?: "") }
        else -> sample.text()?.let { text -> sample.unit?.let { "$text $it" } ?: text }
    } ?: NO_VALUE
}

fun formatBytes(bytes: Double): String {
    val units = listOf("B", "KB", "MB", "GB", "TB")
    var value = bytes
    var unit = 0
    while (abs(value) >= 1024 && unit < units.lastIndex) {
        value /= 1024
        unit++
    }
    return "${fixed(value, if (unit == 0 || value >= 100) 0 else 1)} ${units[unit]}"
}

/** "45s", "12m", "3h 4m", "2d 5h". */
fun formatDuration(totalSeconds: Long): String {
    val s = totalSeconds.coerceAtLeast(0)
    val days = s / 86_400
    val hours = (s % 86_400) / 3_600
    val minutes = (s % 3_600) / 60
    return when {
        days > 0 -> "${days}d ${hours}h"
        hours > 0 -> "${hours}h ${minutes}m"
        minutes > 0 -> "${minutes}m"
        else -> "${s}s"
    }
}

/** Where the value sits between min and max, 0 to 1, or null when the range is unknown. */
fun MetricSample.fraction(): Float? {
    val v = number() ?: return null
    val lo = min ?: if (kind == "percent") 0.0 else return null
    val hi = max ?: if (kind == "percent") 100.0 else return null
    if (hi <= lo) return null
    return ((v - lo) / (hi - lo)).coerceIn(0.0, 1.0).toFloat()
}

private fun fixed(value: Double, decimals: Int): String =
    if (decimals <= 0) value.roundToLong().toString() else String.format(Locale.ROOT, "%.${decimals}f", value)
