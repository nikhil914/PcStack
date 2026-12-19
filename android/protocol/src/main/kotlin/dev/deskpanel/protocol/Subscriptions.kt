package dev.deskpanel.protocol

import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.contentOrNull

private val WebhookId = Regex("^[a-z0-9]{1,32}$")

/** Metric id that carries a webhook tile's value, from its config.webhookId. */
fun LayoutWidget.webhookMetricId(): String? {
    val id = (config?.get("webhookId") as? JsonPrimitive)?.contentOrNull ?: return null
    return if (WebhookId.matches(id)) "webhook.$id" else null
}

/** Every metric the widget shows: its own metric ids, then its webhook value if it has one. */
fun LayoutWidget.valueMetricIds(): List<String> = metricIds + listOfNotNull(webhookMetricId())

/** Metric ids that the given page's widgets need, in first-seen order. Falls back to the first page. */
fun metricIdsForPage(layout: DeskLayout, pageId: String?): List<String> {
    val page = layout.pages.firstOrNull { it.id == pageId } ?: layout.pages.firstOrNull() ?: return emptyList()
    return page.widgets.flatMap { it.valueMetricIds() }.distinct()
}
