package dev.deskpanel.protocol

import kotlinx.serialization.json.Json
import kotlinx.serialization.json.jsonObject
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue

class PairingConfirmTest {
    private val json = Json { ignoreUnknownKeys = true }

    @Test
    fun readsCamelAndPascalStatus() {
        assertEquals("pendingDesktop", PairingConfirm.statusOf(parse("""{"status":"pendingDesktop"}""")))
        assertEquals("rejected", PairingConfirm.statusOf(parse("""{"Status":"rejected"}""")))
    }

    @Test
    fun rejectedAndExpiredAreTerminal() {
        assertTrue(PairingConfirm.isRejectedOrExpired("rejected"))
        assertTrue(PairingConfirm.isRejectedOrExpired("Expired"))
        assertFalse(PairingConfirm.isRejectedOrExpired("pendingDesktop"))
        assertFalse(PairingConfirm.isPending("rejected"))
        assertTrue(PairingConfirm.isPending("pendingPhone"))
        assertTrue(PairingConfirm.isPaired("paired"))
    }

    private fun parse(raw: String) = json.parseToJsonElement(raw).jsonObject
}
