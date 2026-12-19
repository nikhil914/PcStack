package dev.deskpanel.protocol

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue

class HostsTest {
    @Test
    fun candidatesKeepEveryLanIpThenHostnames() {
        val hosts = Hosts.candidates(
            lanIps = listOf("172.24.32.1", "192.168.1.20", "192.168.1.20", " "),
            hostnames = listOf("studio.local", "studio.local")
        )
        assertEquals(listOf("172.24.32.1", "192.168.1.20", "studio.local"), hosts)
    }

    @Test
    fun skipsUnusableAddresses() {
        assertFalse(Hosts.usable("fe80::1"))
        assertFalse(Hosts.usable("0.0.0.0"))
        assertTrue(Hosts.usable("192.168.1.20"))
        assertEquals(
            listOf("192.168.1.20"),
            Hosts.candidates(listOf("fe80::abcd", "0.0.0.0", "192.168.1.20"), emptyList())
        )
    }

    @Test
    fun ipv6LiteralsAreBracketedInUrls() {
        assertEquals("[fd00::20]", Hosts.forUrl("fd00::20"))
        assertEquals("https://192.168.1.20:8766", Hosts.baseUrl("192.168.1.20", 8766))
    }
}
