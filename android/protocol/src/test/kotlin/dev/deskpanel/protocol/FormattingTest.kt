package dev.deskpanel.protocol

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNull
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonPrimitive

class FormattingTest {
    private fun sample(kind: String, value: Any?, available: Boolean = true, min: Double? = null, max: Double? = null) =
        MetricSample(
            id = "x.y",
            kind = kind,
            value = when (value) {
                null -> JsonNull
                is Number -> JsonPrimitive(value)
                is Boolean -> JsonPrimitive(value)
                else -> JsonPrimitive(value.toString())
            },
            min = min,
            max = max,
            available = available
        )

    @Test
    fun formatsEachKind() {
        assertEquals("42%", formatMetric(sample("percent", 41.6)))
        assertEquals("41.6%", formatMetric(sample("percent", 41.6), decimals = 1))
        assertEquals("1.5 GB", formatMetric(sample("bytes", 1.5 * 1024 * 1024 * 1024)))
        assertEquals("512 B/s", formatMetric(sample("bytesPerSecond", 512)))
        assertEquals("61 °C", formatMetric(sample("celsius", 61.2)))
        assertEquals("2d 3h", formatMetric(sample("seconds", 2 * 86_400 + 3 * 3_600 + 59)))
        assertEquals("On", formatMetric(sample("boolean", true)))
        assertEquals("green", formatMetric(sample("text", "green")))
        assertEquals("7", formatMetric(sample("number", 7)))
    }

    @Test
    fun missingValuesShowADash() {
        assertEquals(NO_VALUE, formatMetric(null))
        assertEquals(NO_VALUE, formatMetric(sample("percent", null)))
        assertEquals(NO_VALUE, formatMetric(sample("percent", 10, available = false)))
        assertEquals(NO_VALUE, formatMetric(sample("percent", "abc")))
    }

    @Test
    fun fractionUsesTheRange() {
        assertEquals(0.25f, sample("percent", 25).fraction())
        assertEquals(0.5f, sample("number", 5, min = 0.0, max = 10.0).fraction())
        assertNull(sample("number", 5).fraction())
    }

    @Test
    fun durationsStayShort() {
        assertEquals("45s", formatDuration(45L))
        assertEquals("12m", formatDuration(12L * 60 + 3))
        assertEquals("3h 4m", formatDuration(3L * 3_600 + 4 * 60))
    }
}
