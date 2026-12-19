package dev.deskpanel.protocol

import kotlinx.serialization.Serializable
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject

const val PROTOCOL_VERSION: Int = 1
const val GRID_COLS: Int = 12
const val GRID_ROWS: Int = 6
const val MDNS_SERVICE_TYPE: String = "_deskpanel._tcp.local"

@Serializable
data class WidgetFrame(
    val x: Int,
    val y: Int,
    val w: Int,
    val h: Int
)

@Serializable
data class LayoutWidget(
    val id: String,
    val type: String,
    val title: String? = null,
    val frame: WidgetFrame,
    val metricIds: List<String> = emptyList(),
    val actionIds: List<String> = emptyList(),
    val config: JsonObject? = null
)

@Serializable
data class LayoutGrid(
    val cols: Int,
    val rows: Int
)

@Serializable
data class LayoutPage(
    val id: String,
    val title: String,
    val grid: LayoutGrid,
    val widgets: List<LayoutWidget>
)

@Serializable
data class OledSettings(
    val pureBlack: Boolean = true,
    val pixelShift: Boolean = true,
    val pixelShiftDp: Int = 3,
    val pixelShiftIntervalSeconds: Int = 120,
    val idleDimSeconds: Int = 45,
    val nightClock: Boolean = true,
    val keepScreenOnGraceSeconds: Int = 30
)

@Serializable
data class DeskLayout(
    val schemaVersion: Int,
    val layoutId: String,
    val profileId: String,
    val revision: Int,
    val theme: String,
    val oled: OledSettings? = null,
    val pages: List<LayoutPage>
)

@Serializable
data class PairingQrPayload(
    val protocolVersion: Int,
    val deviceId: String,
    val displayName: String,
    val hostnames: List<String>,
    val lanIps: List<String>,
    val port: Int,
    val certSha256: String,
    val oneTimePairingToken: String
)

@Serializable
data class SubscriptionMessage(
    val type: String,
    val seq: Int,
    val pageId: String,
    val metricIds: List<String>
)

@Serializable
data class ControlAction(
    val type: String,
    val requestId: String,
    val actionId: String
)

@Serializable
data class MetricSample(
    val id: String,
    val kind: String,
    val value: JsonElement,
    val unit: String? = null,
    val min: Double? = null,
    val max: Double? = null,
    val available: Boolean = true
)

@Serializable
data class ControlActionWithArgs(
    val type: String = "action",
    val requestId: String,
    val actionId: String,
    val args: JsonObject? = null
)

@Serializable
data class ActionResult(
    val type: String = "actionResult",
    val requestId: String? = null,
    val actionId: String? = null,
    val ok: Boolean,
    val error: String? = null
)

@Serializable
data class ProcessEntry(
    val pid: Int,
    val name: String,
    val cpuPercent: Double,
    val ramBytes: Long
)

@Serializable
data class ProcessFrame(
    val type: String = "processes",
    val seq: Int = 0,
    val sampledAt: String = "",
    val sort: String,
    val processes: List<ProcessEntry>
)

@Serializable
data class TelemetryFrame(
    val type: String,
    val seq: Int,
    val sampledAt: String,
    val metrics: List<MetricSample>
)

@Serializable
data class PhoneInfo(
    val deviceId: String,
    val displayName: String,
    val appVersion: String,
    val platform: String = "android"
)

@Serializable
data class PairStartRequest(
    val protocolVersion: Int = PROTOCOL_VERSION,
    val oneTimePairingToken: String,
    val phone: PhoneInfo
)

@Serializable
data class PairConfirmRequest(
    val pairingSessionId: String,
    val verificationCode: String,
    val side: String = "phone"
)

@Serializable
data class ClientHello(
    val type: String = "hello",
    val protocolVersion: Int = PROTOCOL_VERSION,
    val phoneDeviceId: String,
    val appVersion: String,
    val visiblePageId: String? = null
)

@Serializable
data class Heartbeat(
    val type: String = "heartbeat",
    val seq: Long,
    val sentAt: String
)

@Serializable
data class ApprovalPrompt(
    val type: String = "approvalPrompt",
    val promptId: String,
    val source: String,
    val commandPreview: String,
    val risk: String = "medium",
    val timeoutSeconds: Int = 30,
    val supportsAlwaysAllow: Boolean = false
)

@Serializable
data class ApprovalDecision(
    val type: String = "approvalDecision",
    val promptId: String,
    val decision: String
)
