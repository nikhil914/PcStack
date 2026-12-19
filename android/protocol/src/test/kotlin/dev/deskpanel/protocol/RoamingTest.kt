package dev.deskpanel.protocol

import kotlin.test.Test
import kotlin.test.assertEquals

data class RoamingTarget(
    val deviceId: String,
    val host: String,
    val certSha256: String,
    val token: String
)

fun roam(current: RoamingTarget, discoveredHost: String, discoveredDeviceId: String, pinnedSha256: String): RoamingTarget {
    require(discoveredDeviceId == current.deviceId) { "deviceId mismatch" }
    require(pinnedSha256 == current.certSha256) { "pin mismatch" }
    return current.copy(host = discoveredHost)
}

class RoamingTest {
    @Test
    fun mdnsIpUpdateReconnectsWithoutRepairing() {
        val paired = RoamingTarget(
            deviceId = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa",
            host = "192.168.1.20",
            certSha256 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
            token = "a".repeat(64)
        )
        val next = roam(paired, "192.168.1.44", paired.deviceId, paired.certSha256)
        assertEquals("192.168.1.44", next.host)
        assertEquals(paired.token, next.token)
        assertEquals(paired.certSha256, next.certSha256)
    }
}
