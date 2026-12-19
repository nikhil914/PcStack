package dev.deskpanel.protocol

import kotlinx.serialization.json.Json
import java.io.File
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertTrue

class ProtocolExampleTest {
    private val json = Json { ignoreUnknownKeys = false }

    @Test
    fun defaultLayoutParsesAndFitsGrid() {
        val layout = json.decodeFromString<DeskLayout>(readExample("layout.default.json"))
        assertEquals(PROTOCOL_VERSION, layout.schemaVersion)
        assertEquals(GRID_COLS, layout.pages.first().grid.cols)
        assertEquals(GRID_ROWS, layout.pages.first().grid.rows)
        assertTrue(layoutFitsGrid(layout).isEmpty())
    }

    @Test
    fun pairingQrParsesWithoutLongLivedSecrets() {
        val qr = json.decodeFromString<PairingQrPayload>(readExample("pairing.qr.json"))
        assertEquals(8766, qr.port)
        assertEquals(64, qr.certSha256.length)
        assertTrue(qr.oneTimePairingToken.isNotBlank())
    }

    @Test
    fun actionAndTelemetryExamplesParse() {
        val action = json.decodeFromString<ControlAction>(readExample("action.media.json"))
        assertEquals("media.playPause", action.actionId)
        val frame = json.decodeFromString<TelemetryFrame>(readExample("telemetry.frame.json"))
        assertEquals("telemetry", frame.type)
        assertTrue(frame.metrics.isNotEmpty())
    }

    private fun readExample(name: String): String {
        val root = System.getProperty("deskpanel.protocol.root")
            ?: error("deskpanel.protocol.root is not set")
        return File(root, "examples/$name").readText()
    }
}
