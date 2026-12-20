package dev.deskpanel.protocol

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNull
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject

class SubscriptionsTest {
    private fun widget(id: String, vararg metrics: String) =
        LayoutWidget(id = id, type = "metric.tile", frame = WidgetFrame(0, 0, 1, 1), metricIds = metrics.toList())

    private val layout = DeskLayout(
        schemaVersion = 1,
        layoutId = "l",
        profileId = "p",
        revision = 1,
        theme = "dark",
        pages = listOf(
            LayoutPage("home", "Home", LayoutGrid(12, 6), listOf(widget("a", "cpu.total"), widget("b", "cpu.total", "ram.percent"))),
            LayoutPage("media", "Media", LayoutGrid(12, 6), listOf(widget("c", "media.session")))
        )
    )

    @Test
    fun picksTheRequestedPageWithoutDuplicates() {
        assertEquals(listOf("cpu.total", "ram.percent"), metricIdsForPage(layout, "home"))
        assertEquals(listOf("media.session"), metricIdsForPage(layout, "media"))
    }

    @Test
    fun unknownPageFallsBackToTheFirstPage() {
        assertEquals(listOf("cpu.total", "ram.percent"), metricIdsForPage(layout, "missing"))
        assertEquals(emptyList(), metricIdsForPage(layout.copy(pages = emptyList()), "home"))
    }

    @Test
    fun webhookTilesSubscribeToTheirWebhookValue() {
        val tile = LayoutWidget(
            id = "w",
            type = "webhook.tile",
            frame = WidgetFrame(0, 0, 1, 1),
            config = buildJsonObject { put("webhookId", JsonPrimitive("ci")) }
        )
        val page = LayoutPage("home", "Home", LayoutGrid(12, 6), listOf(widget("a", "cpu.total"), tile))
        assertEquals(listOf("cpu.total", "webhook.ci"), metricIdsForPage(layout.copy(pages = listOf(page)), "home"))

        val bad = tile.copy(config = buildJsonObject { put("webhookId", JsonPrimitive("Not Valid")) })
        assertNull(bad.webhookMetricId())
    }
}
