package dev.deskpanel.app.scan

internal data class RotatedLuminance(
    val bytes: ByteArray,
    val width: Int,
    val height: Int
)

internal object QrLuminance {
    fun copyPlane(
        buffer: java.nio.ByteBuffer,
        width: Int,
        height: Int,
        rowStride: Int,
        pixelStride: Int
    ): ByteArray {
        val source = buffer.duplicate()
        source.rewind()
        val luminance = ByteArray(width * height)
        var output = 0
        for (row in 0 until height) {
            val rowStart = row * rowStride
            for (col in 0 until width) {
                val index = rowStart + col * pixelStride
                luminance[output++] = if (index < source.limit()) source.get(index) else 0
            }
        }
        return luminance
    }

    fun rotate(bytes: ByteArray, width: Int, height: Int, rotationDegrees: Int): RotatedLuminance {
        val turns = ((rotationDegrees % 360) + 360) % 360
        if (turns == 0) {
            return RotatedLuminance(bytes, width, height)
        }
        val rotatedWidth = if (turns == 180) width else height
        val rotatedHeight = if (turns == 180) height else width
        val rotated = ByteArray(bytes.size)
        for (y in 0 until height) {
            for (x in 0 until width) {
                val value = bytes[y * width + x]
                val (nx, ny) = when (turns) {
                    90 -> (height - 1 - y) to x
                    180 -> (width - 1 - x) to (height - 1 - y)
                    270 -> y to (width - 1 - x)
                    else -> x to y
                }
                rotated[ny * rotatedWidth + nx] = value
            }
        }
        return RotatedLuminance(rotated, rotatedWidth, rotatedHeight)
    }
}
