package dev.deskpanel.protocol

fun layoutFitsGrid(layout: DeskLayout): List<String> {
    val problems = mutableListOf<String>()
    for (page in layout.pages) {
        val occupied = mutableSetOf<String>()
        for (widget in page.widgets) {
            val frame = widget.frame
            if (frame.x + frame.w > page.grid.cols || frame.y + frame.h > page.grid.rows) {
                problems += "${page.id}/${widget.id} overflows ${page.grid.cols}x${page.grid.rows}"
                continue
            }
            for (yy in frame.y until frame.y + frame.h) {
                for (xx in frame.x until frame.x + frame.w) {
                    val key = "$xx,$yy"
                    if (!occupied.add(key)) {
                        problems += "${page.id}/${widget.id} overlaps cell $key"
                    }
                }
            }
        }
    }
    return problems
}
