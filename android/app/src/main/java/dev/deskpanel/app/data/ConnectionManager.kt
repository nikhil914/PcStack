package dev.deskpanel.app.data

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import dev.deskpanel.protocol.DeskLayout
import dev.deskpanel.protocol.Hosts
import dev.deskpanel.protocol.MetricSample
import dev.deskpanel.protocol.PairingConfirm
import dev.deskpanel.protocol.PairingQrPayload
import dev.deskpanel.protocol.ReconnectBackoff
import dev.deskpanel.protocol.RingBuffer
import dev.deskpanel.protocol.SubscriptionMessage
import dev.deskpanel.protocol.TelemetryFrame
import dev.deskpanel.protocol.metricIdsForPage
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.TimeoutCancellationException
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import kotlinx.serialization.SerializationException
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
    private val generation = AtomicInteger()
    private val subscribeSeq = AtomicInteger()
    @Volatile private var client: OkHttpClient? = null
    @Volatile private var socket: WebSocket? = null
    @Volatile private var paired: PairedAgent? = null
    @Volatile private var attempt = 0
    @Volatile private var pageId = "home"
    @Volatile private var metricIds: List<String> = emptyList()
    private var loop: Job? = null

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

    fun stop() {
        loop?.cancel()
        loop = null
        closeSocket()
        paired = null
        connected.value = false
        status.value = "Not paired"
        layout.value = null
        metrics.value = emptyMap()
    }

    /** Replaces the visible page's metric set and sends it now if a socket is open. */
    fun subscribe(page: String, pageMetricIds: List<String>) {
        pageId = page
        metricIds = pageMetricIds.distinct()
        sendSubscribe(socket)
    }

    fun sendAction(actionId: String) {
        val requestId = UUID.randomUUID().toString()
        socket?.send("""{"type":"action","requestId":"$requestId","actionId":"$actionId"}""")
    }

    private fun heartbeat() {
        socket?.send("""{"type":"heartbeat","seq":1,"sentAt":"${java.time.Instant.now()}"}""")
    }

    suspend fun pair(qrJson: String, phoneName: String, onCode: (String) -> Unit): PairedAgent =
        withContext(Dispatchers.IO) {
            val qr = try {
                json.decodeFromString(PairingQrPayload.serializer(), qrJson)
            } catch (_: SerializationException) {
                error("That QR code is not a DeskPanel pairing code.")
            } catch (_: IllegalArgumentException) {
                error("That QR code is not a DeskPanel pairing code.")
            }
            val http = PinnedClients.createForPairing(qr.certSha256)
            val candidates = Hosts.candidates(qr.lanIps, qr.hostnames)
            if (candidates.isEmpty()) error("The QR code did not include a PC address.")
            val host = firstReachable(http, candidates, qr.port)
                ?: error("Could not reach the PC at ${candidates.joinToString()}. Check that the phone and PC are on the same network.")
            val phoneId = UUID.randomUUID().toString()
            val body = """
                {"protocolVersion":1,"oneTimePairingToken":"${qr.oneTimePairingToken}","phone":{"deviceId":"$phoneId","displayName":"$phoneName","appVersion":"0.1.2","platform":"android"}}
            """.trimIndent()
            val startRequest = Request.Builder()
                .url("${Hosts.baseUrl(host, qr.port)}/api/v1/pair/start")
                .post(body.toRequestBody("application/json".toMediaType()))
                .build()
            val started = http.newCall(startRequest).execute().use { response ->
                if (!response.isSuccessful) error("Pairing start failed: ${response.code}")
                json.parseToJsonElement(response.body!!.string()).jsonObject
            }
            val session = started.getValue("pairingSessionId").jsonPrimitive.content
            val code = started.getValue("verificationCode").jsonPrimitive.content
            withContext(Dispatchers.Main) { onCode(code) }
            status.value = "Confirm $code on the PC"
            repeat(90) {
                val confirmBody = """{"pairingSessionId":"$session","verificationCode":"$code","side":"phone"}"""
                val confirmRequest = Request.Builder()
                    .url("${Hosts.baseUrl(host, qr.port)}/api/v1/pair/confirm")
                    .post(confirmBody.toRequestBody("application/json".toMediaType()))
                    .build()
                val result = http.newCall(confirmRequest).execute().use { confirm ->
                    if (!confirm.isSuccessful) error("Pairing confirm failed: ${confirm.code}")
                    json.parseToJsonElement(confirm.body!!.string()).jsonObject
                }
                val state = PairingConfirm.statusOf(result)
                when {
                    PairingConfirm.isPaired(state) -> {
                        val token = (result["bearerToken"] ?: result["BearerToken"])?.jsonPrimitive?.content
                            ?: error("Pairing succeeded but the PC did not return a token.")
                        return@withContext PairedAgent(qr.deviceId, qr.displayName, host, qr.port, qr.certSha256, token)
                    }
                    PairingConfirm.isRejectedOrExpired(state) ->
                        error("Pairing was $state. Scan the QR code on the PC again.")
                    PairingConfirm.isPending(state) -> delay(1000)
                    else -> error("Pairing returned an unexpected status: $state")
                }
            }
            error("Pairing timed out waiting for desktop confirmation")
        }

    private fun firstReachable(http: OkHttpClient, candidates: List<String>, port: Int): String? {
        for (host in candidates) {
            val request = Request.Builder()
                .url("${Hosts.baseUrl(host, port)}/api/v1/health")
                .get()
                .build()
            val reached = runCatching {
                http.newCall(request).execute().use { it.isSuccessful }
            }.getOrDefault(false)
            if (reached) return host
        }
        return null
    }

    private fun restartLoop() {
        loop?.cancel()
        loop = scope.launch(Dispatchers.IO) {
            while (isActive) {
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
                } catch (cancel: CancellationException) {
                    if (cancel !is TimeoutCancellationException) throw cancel
                    status.value = "Timed out connecting to ${agent.displayName}"
                } catch (failure: Exception) {
                    status.value = failure.message ?: failure.javaClass.simpleName
                } finally {
                    closeSocket()
                }
                reconnects.incrementAndGet()
                delay(ReconnectBackoff.delayMs(attempt++))
            }
        }
    }

    private suspend fun openSocket(agent: PairedAgent) {
        val http = client ?: PinnedClients.create(agent.certSha256).also { client = it }
        val id = generation.incrementAndGet()
        val opened = CompletableDeferred<Unit>()
        val request = Request.Builder()
            .url("https://${agent.host}:${agent.port}/api/v1/ws")
            .header("Authorization", "Bearer ${agent.bearerToken}")
            .build()
        socket = http.newWebSocket(request, object : WebSocketListener() {
            private fun current() = generation.get() == id

            override fun onOpen(webSocket: WebSocket, response: Response) {
                if (!current()) {
                    webSocket.cancel()
                    return
                }
                connected.value = true
                status.value = "Connected to ${agent.displayName}"
                webSocket.send("""{"type":"hello","protocolVersion":1,"phoneDeviceId":"${UUID.randomUUID()}","appVersion":"0.1.2","visiblePageId":"$pageId"}""")
                opened.complete(Unit)
            }

            override fun onMessage(webSocket: WebSocket, text: String) {
                if (current()) handleMessage(webSocket, text)
            }

            override fun onClosing(webSocket: WebSocket, code: Int, reason: String) {
                webSocket.close(1000, null)
                if (current()) connected.value = false
            }

            override fun onClosed(webSocket: WebSocket, code: Int, reason: String) {
                if (current()) connected.value = false
            }

            override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                response?.close()
                if (current()) {
                    connected.value = false
                    status.value = t.message ?: t.javaClass.simpleName
                }
                opened.completeExceptionally(t)
            }
        })
        withTimeout(8_000) { opened.await() }
    }

    private fun handleMessage(webSocket: WebSocket, text: String) {
        try {
            val element = json.parseToJsonElement(text).jsonObject
            when (element["type"]?.jsonPrimitive?.content) {
                "layout" -> {
                    val next = json.decodeFromString(DeskLayout.serializer(), element["layout"].toString())
                    layout.value = next
                    metricIds = metricIdsForPage(next, pageId)
                    sendSubscribe(webSocket)
                }
                "telemetry" -> {
                    val frame = json.decodeFromString(TelemetryFrame.serializer(), text)
                    metrics.value = metrics.value + frame.metrics.associateBy { it.id }
                    val cpu = frame.metrics.firstOrNull { it.id == "cpu.total" }?.value?.toString()?.trim('"')?.toDoubleOrNull()
                    if (cpu != null) sparkline.add(cpu)
                }
            }
        } catch (bad: SerializationException) {
            status.value = "Skipped a message the app could not read"
        } catch (bad: IllegalArgumentException) {
            status.value = "Skipped a message the app could not read"
        }
    }

    private fun sendSubscribe(target: WebSocket?) {
        val ids = metricIds
        if (target == null || ids.isEmpty()) return
        val message = SubscriptionMessage(type = "subscribe", seq = subscribeSeq.incrementAndGet(), pageId = pageId, metricIds = ids)
        target.send(json.encodeToString(SubscriptionMessage.serializer(), message))
    }

    private fun closeSocket() {
        generation.incrementAndGet()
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
