package dev.deskpanel.app.data

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import dev.deskpanel.protocol.DeskLayout
import dev.deskpanel.protocol.MDNS_SERVICE_TYPE
import dev.deskpanel.protocol.MetricSample
import dev.deskpanel.protocol.ReconnectBackoff
import dev.deskpanel.protocol.RingBuffer
import dev.deskpanel.protocol.TelemetryFrame
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import java.util.UUID
import java.util.concurrent.atomic.AtomicInteger

class ConnectionManager(
    private val context: Context,
    private val scope: CoroutineScope
) {
    private val json = Json { ignoreUnknownKeys = true }
    private val reconnects = AtomicInteger()
    private var client: OkHttpClient? = null
    private var socket: WebSocket? = null
    private var loop: Job? = null
    private var paired: PairedAgent? = null
    private var attempt = 0

    val layout = MutableStateFlow<DeskLayout?>(null)
    val metrics = MutableStateFlow<Map<String, MetricSample>>(emptyMap())
    val connected = MutableStateFlow(false)
    val status = MutableStateFlow("Not paired")
    val sparkline = RingBuffer<Double>(120)
    val reconnectCount: Int get() = reconnects.get()

    fun start(agent: PairedAgent) {
        paired = agent
        client?.dispatcher?.executorService?.shutdown()
        client = PinnedClients.create(agent.certSha256)
        listenForNetwork()
        discover(agent.deviceId)
        restartLoop()
    }

    fun subscribe(pageMetricIds: List<String>) {
        val payload = """{"type":"subscribe","seq":1,"pageId":"home","metricIds":${pageMetricIds.joinToString(prefix = "[", postfix = "]") { "\"$it\"" }}}"""
        socket?.send(payload)
    }

    fun sendAction(actionId: String) {
        val requestId = UUID.randomUUID().toString()
        socket?.send("""{"type":"action","requestId":"$requestId","actionId":"$actionId"}""")
    }

    fun heartbeat() {
        socket?.send("""{"type":"heartbeat","seq":1,"sentAt":"${java.time.Instant.now()}"}""")
    }

    suspend fun pair(qrJson: String, phoneName: String, onCode: (String) -> Unit): PairedAgent {
        val qr = json.decodeFromString(dev.deskpanel.protocol.PairingQrPayload.serializer(), qrJson)
        val host = qr.lanIps.first()
        val http = PinnedClients.create(qr.certSha256)
        val phoneId = UUID.randomUUID().toString()
        val body = """
            {"protocolVersion":1,"oneTimePairingToken":"${qr.oneTimePairingToken}","phone":{"deviceId":"$phoneId","displayName":"$phoneName","appVersion":"0.1.0","platform":"android"}}
        """.trimIndent()
        val startRequest = Request.Builder()
            .url("https://$host:${qr.port}/api/v1/pair/start")
            .post(body.toRequestBody("application/json".toMediaType()))
            .build()
        val started = http.newCall(startRequest).execute().use { response ->
            if (!response.isSuccessful) error("Pairing start failed: ${response.code}")
            json.parseToJsonElement(response.body!!.string()).jsonObject
        }
        val session = started.getValue("pairingSessionId").jsonPrimitive.content
        val code = started.getValue("verificationCode").jsonPrimitive.content
        onCode(code)
        status.value = "Confirm $code on the PC"
        repeat(90) {
            val confirmBody = """{"pairingSessionId":"$session","verificationCode":"$code","side":"phone"}"""
            val confirmRequest = Request.Builder()
                .url("https://$host:${qr.port}/api/v1/pair/confirm")
                .post(confirmBody.toRequestBody("application/json".toMediaType()))
                .build()
            val result = http.newCall(confirmRequest).execute().use { confirm ->
                if (!confirm.isSuccessful) error("Pairing confirm failed")
                json.parseToJsonElement(confirm.body!!.string()).jsonObject
            }
            if (result["status"]?.jsonPrimitive?.content == "paired") {
                val token = result.getValue("bearerToken").jsonPrimitive.content
                return PairedAgent(qr.deviceId, qr.displayName, host, qr.port, qr.certSha256, token)
            }
            delay(1000)
        }
        error("Pairing timed out waiting for desktop confirmation")
    }

    private fun restartLoop() {
        loop?.cancel()
        loop = scope.launch(Dispatchers.IO) {
            while (true) {
                val agent = paired ?: return@launch
                if (!wifiConnected()) {
                    status.value = "Wi-Fi disconnected"
                    connected.value = false
                    delay(2_000)
                    continue
                }
                try {
                    openSocket(agent)
                    attempt = 0
                    while (connected.value) {
                        heartbeat()
                        delay(2_000)
                    }
                } catch (error: Exception) {
                    status.value = error.message ?: "Connection failed"
                } finally {
                    closeSocket()
                }
                reconnects.incrementAndGet()
                delay(ReconnectBackoff.delayMs(attempt++))
            }
        }
    }

    private fun openSocket(agent: PairedAgent) {
        val http = client ?: PinnedClients.create(agent.certSha256).also { client = it }
        val request = Request.Builder()
            .url("https://${agent.host}:${agent.port}/api/v1/ws")
            .header("Authorization", "Bearer ${agent.bearerToken}")
            .build()
        val opened = Object()
        socket = http.newWebSocket(request, object : WebSocketListener() {
            override fun onOpen(webSocket: WebSocket, response: Response) {
                connected.value = true
                status.value = "Connected to ${agent.displayName}"
                webSocket.send("""{"type":"hello","protocolVersion":1,"phoneDeviceId":"${UUID.randomUUID()}","appVersion":"0.1.0","visiblePageId":"home"}""")
                synchronized(opened) { opened.notifyAll() }
            }

            override fun onMessage(webSocket: WebSocket, text: String) {
                handleMessage(text)
            }

            override fun onClosed(webSocket: WebSocket, code: Int, reason: String) {
                connected.value = false
            }

            override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                connected.value = false
                status.value = t.message ?: "Socket failed"
                response?.close()
            }
        })
        synchronized(opened) { opened.wait(8_000) }
        if (!connected.value) {
            error("Timed out opening pinned WebSocket")
        }
    }

    private fun handleMessage(text: String) {
        val element = json.parseToJsonElement(text).jsonObject
        when (element["type"]?.jsonPrimitive?.content) {
            "layout" -> {
                val layoutJson = element["layout"].toString()
                layout.value = json.decodeFromString(DeskLayout.serializer(), layoutJson)
            }
            "telemetry" -> {
                val frame = json.decodeFromString(TelemetryFrame.serializer(), text)
                metrics.value = frame.metrics.associateBy { it.id }
                val cpu = frame.metrics.firstOrNull { it.id == "cpu.total" }?.value?.toString()?.trim('"')?.toDoubleOrNull()
                if (cpu != null) sparkline.add(cpu)
            }
        }
    }

    private fun closeSocket() {
        socket?.close(1000, "reconnect")
        socket = null
        connected.value = false
    }

    private fun wifiConnected(): Boolean {
        val cm = context.getSystemService(ConnectivityManager::class.java)
        val network = cm.activeNetwork ?: return false
        val caps = cm.getNetworkCapabilities(network) ?: return false
        return caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) ||
            caps.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET) ||
            caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN)
    }

    private fun listenForNetwork() {
        val cm = context.getSystemService(ConnectivityManager::class.java)
        cm.registerDefaultNetworkCallback(object : ConnectivityManager.NetworkCallback() {
            override fun onAvailable(network: Network) {
                attempt = 0
            }
        })
    }

    private fun discover(deviceId: String) {
        val nsd = context.getSystemService(NsdManager::class.java)
        nsd.discoverServices("_deskpanel._tcp.", NsdManager.PROTOCOL_DNS_SD, object : NsdManager.DiscoveryListener {
            override fun onStartDiscoveryFailed(serviceType: String?, errorCode: Int) {}
            override fun onStopDiscoveryFailed(serviceType: String?, errorCode: Int) {}
            override fun onDiscoveryStarted(serviceType: String?) {}
            override fun onDiscoveryStopped(serviceType: String?) {}
            override fun onServiceLost(serviceInfo: NsdServiceInfo?) {}
            override fun onServiceFound(serviceInfo: NsdServiceInfo) {
                nsd.resolveService(serviceInfo, object : NsdManager.ResolveListener {
                    override fun onResolveFailed(serviceInfo: NsdServiceInfo?, errorCode: Int) {}
                    override fun onServiceResolved(resolved: NsdServiceInfo) {
                        val advertised = resolved.attributes["deviceId"]?.toString(Charsets.UTF_8)
                        if (advertised == deviceId) {
                            val host = resolved.host?.hostAddress ?: return
                            paired = paired?.copy(host = host, port = resolved.port)
                            attempt = 0
                        }
                    }
                })
            }
        })
    }
}
