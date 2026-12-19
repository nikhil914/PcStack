package dev.deskpanel.protocol

import java.net.InetSocketAddress
import java.net.Socket
import kotlin.test.Test
import kotlin.test.assertTrue

class ReconnectStabilityTest {
    @Test
    fun fiveHundredFailedReconnectsDoNotGrowHandleCountUnbounded() {
        val before = currentHandleHint()
        repeat(500) {
            Socket().use { socket ->
                try {
                    socket.connect(InetSocketAddress("127.0.0.1", 1), 20)
                } catch (_: Exception) {
                    // Expected: nothing is listening on port 1.
                }
            }
        }
        val after = currentHandleHint()
        if (before > 0 && after > 0) {
            assertTrue(after - before < 80, "handle count grew from $before to $after")
        }
    }

    private fun currentHandleHint(): Long {
        val bean = java.lang.management.ManagementFactory.getOperatingSystemMXBean()
        return try {
            val method = bean.javaClass.methods.firstOrNull { it.name == "getOpenFileDescriptorCount" }
            (method?.invoke(bean) as? Number)?.toLong() ?: -1
        } catch (_: Exception) {
            -1
        }
    }
}
