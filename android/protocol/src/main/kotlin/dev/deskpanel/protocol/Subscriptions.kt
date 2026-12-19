package dev.deskpanel.protocol

/** Metric ids that the given page's widgets need, in first-seen order. Falls back to the first page. */
fun metricIdsForPage(layout: DeskLayout, pageId: String?): List<String> {
    val page = layout.pages.firstOrNull { it.id == pageId } ?: layout.pages.firstOrNull() ?: return emptyList()
    return page.widgets.flatMap { it.metricIds }.distinct()
}
