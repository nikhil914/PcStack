package dev.deskpanel.app.scan

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Test
import java.nio.ByteBuffer

class QrLuminanceTest {
    @Test
    fun copyPlaneHonorsPixelStrideGreaterThanOne() {
        val width = 2
        val height = 2
        val pixelStride = 2
        val rowStride = 6
        val raw = byteArrayOf(
            10, 99, 20, 99, 0, 0,
            30, 99, 40, 99, 0, 0
        )
        val copied = QrLuminance.copyPlane(
            buffer = ByteBuffer.wrap(raw),
            width = width,
            height = height,
            rowStride = rowStride,
            pixelStride = pixelStride
        )
        assertArrayEquals(byteArrayOf(10, 20, 30, 40), copied)
    }

    @Test
    fun rotate90SwapsDimensions() {
        val rotated = QrLuminance.rotate(byteArrayOf(1, 2, 3, 4), width = 2, height = 2, rotationDegrees = 90)
        assertEquals(2, rotated.width)
        assertEquals(2, rotated.height)
        assertArrayEquals(byteArrayOf(3, 1, 4, 2), rotated.bytes)
    }
}
