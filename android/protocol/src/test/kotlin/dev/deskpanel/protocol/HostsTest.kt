package dev.deskpanel.protocol

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue

class HostsTest {
    @Test
    fun candidatesKeepAgentOrderThenHostnamesWithoutDuplicates() {
        val result = Hosts.candidates(
            lanIps = listOf("192.168.1.42", " 10.0.0.20 ", "192.168.1.42", "fe80::1%wlan0"),
            hostnames = listOf("DESKTOP-1", "", "DESKTOP-1")
        )
        assertEquals(listOf("192.168.1.42", "10.0.0.20", "DESKTOP-1"), result)
    }

    @Test
    fun ipv6LiteralsAreBracketedAndZonesDropped() {
        assertEquals("https://[fd00::5]:8766", Hosts.baseUrl("fd00::5", 8766))
        assertEquals("https://[fd00::5]:8766", Hosts.baseUrl("[fd00::5]", 8766))
        assertEquals("https://192.168.1.4:8766", Hosts.baseUrl("192.168.1.4", 8766))
        assertEquals("[fd00::5]", Hosts.forUrl("fd00::5%eth0"))
    }

    @Test
    fun linkLocalIpv6IsNotUsable() {
        assertFalse(Hosts.usable("fe80::1%wlan0"))
        assertFalse(Hosts.usable("[FE80::abcd]"))
        assertTrue(Hosts.usable("fd00::5"))
        assertTrue(Hosts.usable("desktop.tail1234.ts.net"))
    }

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
}
