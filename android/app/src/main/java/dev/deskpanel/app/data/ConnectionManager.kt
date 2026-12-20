package dev.deskpanel.app.data

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import dev.deskpanel.protocol.ApprovalDecision
import dev.deskpanel.protocol.ApprovalPrompt
import dev.deskpanel.protocol.ClientHello
import dev.deskpanel.protocol.ActionResult
import dev.deskpanel.protocol.ControlActionWithArgs
import dev.deskpanel.protocol.DeskLayout
import dev.deskpanel.protocol.Heartbeat
import dev.deskpanel.protocol.Hosts
import dev.deskpanel.protocol.MetricSample
import dev.deskpanel.protocol.PairConfirmRequest
import dev.deskpanel.protocol.PairStartRequest
import dev.deskpanel.protocol.PairingConfirm
import dev.deskpanel.protocol.PairingQrPayload
import dev.deskpanel.protocol.PhoneInfo
import dev.deskpanel.protocol.ProcessFrame
import dev.deskpanel.protocol.ReconnectBackoff
import dev.deskpanel.protocol.RingBuffer
import dev.deskpanel.protocol.SubscriptionMessage
import dev.deskpanel.protocol.TelemetryFrame
import dev.deskpanel.protocol.metricIdsForPage
import dev.deskpanel.protocol.number
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.TimeoutCancellationException
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import kotlinx.serialization.SerializationException
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import java.io.IOException
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicLong

class ConnectionManager(
    private val context: Context,
    private val scope: CoroutineScope,
    private val phoneDeviceId: String,
    private val appVersion: String = "0.1.0"
) {
    private val json = Json {
        ignoreUnknownKeys = true
        encodeDefaults = true
        explicitNulls = false
    }
    private val jsonMedia = "application/json".toMediaType()
    private val reconnects = AtomicInteger()
    private val generation = AtomicInteger()
    private val subscribeSeq = AtomicInteger()
    private val heartbeatSeq = AtomicLong()
    private val resolving = AtomicBoolean(false)
    @Volatile private var client: OkHttpClient? = null
    @Volatile private var socket: WebSocket? = null
    @Volatile private var paired: PairedAgent? = null
    @Volatile private var attempt = 0
    @Volatile private var pageId = "home"
    @Volatile private var metricIds: List<String> = emptyList()
    private var loop: Job? = null
    private var networkCallback: ConnectivityManager.NetworkCallback? = null
    private var discovery: NsdManager.DiscoveryListener? = null

    val layout = MutableStateFlow<DeskLayout?>(null)
    val metrics = MutableStateFlow<Map<String, MetricSample>>(emptyMap())
    val connected = MutableStateFlow(false)
    val status = MutableStateFlow("Not paired")
    val currentHost = MutableStateFlow<String?>(null)
    /** Pending AI tool approvals, oldest first, each with the time the phone received it. */
    val approvals = MutableStateFlow<List<PendingApproval>>(emptyList())
    /** Recent numeric values per metric id, newest last, for sparklines. */
    val history = MutableStateFlow<Map<String, List<Double>>>(emptyMap())
    val processes = MutableStateFlow<ProcessFrame?>(null)
    /** Result of the last control the user tapped, so the dashboard can say when it did not work. */
    val actionFeedback = MutableStateFlow<ActionFeedback?>(null)
    private val historyBuffers = ConcurrentHashMap<String, RingBuffer<Double>>()
    private val pendingActions = ConcurrentHashMap<String, String>()
    private val feedbackSeq = AtomicLong()
    val reconnectCount: Int get() = reconnects.get()

    fun start(agent: PairedAgent) {
        if (paired == agent && loop?.isActive == true) return
        stop()
        paired = agent
        currentHost.value = "${agent.host}:${agent.port}"
        client = PinnedClients.create(agent.certSha256)
        listenForNetwork()
        discover(agent.deviceId)
        restartLoop()
    }

    fun stop() {
        loop?.cancel()
        loop = null
        closeSocket()
        val cm = context.getSystemService(ConnectivityManager::class.java)
        networkCallback?.let { runCatching { cm.unregisterNetworkCallback(it) } }
        networkCallback = null
        val nsd = context.getSystemService(NsdManager::class.java)
        discovery?.let { runCatching { nsd.stopServiceDiscovery(it) } }
        discovery = null
        client?.dispatcher?.executorService?.shutdown()
        client = null
        paired = null
        connected.value = false
        currentHost.value = null
        layout.value = null
        metrics.value = emptyMap()
        history.value = emptyMap()
        historyBuffers.clear()
        processes.value = null
        pendingActions.clear()
        approvals.value = emptyList()
        status.value = "Not paired"
    }

    /** Points the connection at a host the user typed and reconnects. */
    fun updateHost(host: String, port: Int) {
        val agent = paired ?: return
        paired = agent.copy(host = host, port = port)
        currentHost.value = "$host:$port"
        attempt = 0
        restartLoop()
    }

    /** Replaces the visible page's metric set and sends it now if a socket is open. */
    fun subscribe(page: String, pageMetricIds: List<String>) {
        pageId = page
        metricIds = pageMetricIds.distinct()
        sendSubscribe(socket)
    }

    /** Switches the visible page and asks the PC for that page's metrics only. */
    fun showPage(page: String) {
        if (page == pageId) return
        pageId = page
        metricIds = layout.value?.let { metricIdsForPage(it, page) } ?: emptyList()
        sendSubscribe(socket)
    }

    fun sendAction(actionId: String, args: JsonObject? = null) {
        val requestId = UUID.randomUUID().toString()
        val message = ControlActionWithArgs(requestId = requestId, actionId = actionId, args = args)
        val sent = socket?.send(json.encodeToString(ControlActionWithArgs.serializer(), message)) ?: false
        if (sent) {
            pendingActions[requestId] = actionId
        } else {
            postFeedback(actionId, ok = false, message = "Not connected to the PC")
        }
    }

    private fun postFeedback(actionId: String, ok: Boolean, message: String?) {
        actionFeedback.value = ActionFeedback(feedbackSeq.incrementAndGet(), actionId, ok, message)
    }

    /** Sends the user's answer; returns false when the socket is gone and the PC will fall back to its own prompt. */
    fun answerApproval(promptId: String, decision: String): Boolean {
        val sent = socket?.send(
            json.encodeToString(ApprovalDecision.serializer(), ApprovalDecision(promptId = promptId, decision = decision))
        ) ?: false
        dismissApproval(promptId)
        return sent
    }

    fun dismissApproval(promptId: String) {
        approvals.value = approvals.value.filterNot { it.prompt.promptId == promptId }
    }

    private fun heartbeat() {
        val message = Heartbeat(seq = heartbeatSeq.incrementAndGet(), sentAt = java.time.Instant.now().toString())
        socket?.send(json.encodeToString(Heartbeat.serializer(), message))
    }

    suspend fun pair(qrJson: String, phoneName: String, onCode: (String) -> Unit): PairedAgent =
        withContext(Dispatchers.IO) {
            val qr = try {
                json.decodeFromString(PairingQrPayload.serializer(), qrJson)
            } catch (bad: SerializationException) {
                error("That QR code is not a DeskPanel pairing code.")
            } catch (bad: IllegalArgumentException) {
                error("That QR code is not a DeskPanel pairing code.")
            }
            val http = PinnedClients.createForPairing(qr.certSha256)
            val candidates = Hosts.candidates(qr.lanIps, qr.hostnames)
            val host = firstReachable(http, candidates, qr.port)
                ?: error("Could not reach the PC at ${candidates.joinToString()}. Check that the phone and PC are on the same network.")
            val base = Hosts.baseUrl(host, qr.port)
            val startBody = PairStartRequest(
                oneTimePairingToken = qr.oneTimePairingToken,
                phone = PhoneInfo(deviceId = phoneDeviceId, displayName = phoneName, appVersion = appVersion)
            )
            val startRequest = Request.Builder()
                .url("$base/api/v1/pair/start")
                .post(json.encodeToString(PairStartRequest.serializer(), startBody).toRequestBody(jsonMedia))
                .build()
            val started = http.newCall(startRequest).execute().use { response ->
                when (response.code) {
                    401 -> error("This QR code has expired or was already used. Scan the current one on the PC.")
                    409 -> error("The PC is already pairing another phone. Cancel it on the PC, then scan again.")
                    429 -> error("Too many pairing attempts. Wait a minute, then scan again.")
                }
                if (!response.isSuccessful) error("Pairing start failed: ${response.code}")
                json.parseToJsonElement(response.body!!.string()).jsonObject
            }
            val session = started.getValue("pairingSessionId").jsonPrimitive.content
            val code = started.getValue("verificationCode").jsonPrimitive.content
            withContext(Dispatchers.Main) { onCode(code) }
            status.value = "Confirm $code on the PC"
            val confirmBody = json.encodeToString(
                PairConfirmRequest.serializer(),
                PairConfirmRequest(pairingSessionId = session, verificationCode = code)
            )
            repeat(90) {
                val confirmRequest = Request.Builder()
                    .url("$base/api/v1/pair/confirm")
                    .post(confirmBody.toRequestBody(jsonMedia))
                    .build()
                val result = http.newCall(confirmRequest).execute().use { confirm ->
                    if (confirm.code == 429) error("Too many pairing attempts. Wait a minute, then scan again.")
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

    /** Probes every candidate at once and returns the first one, in the agent's order, that answers. */
    private suspend fun firstReachable(http: OkHttpClient, candidates: List<String>, port: Int): String? {
        if (candidates.isEmpty()) return null
        val probe = http.newBuilder()
            .connectTimeout(3, TimeUnit.SECONDS)
            .readTimeout(3, TimeUnit.SECONDS)
            .callTimeout(4, TimeUnit.SECONDS)
            .build()
        val reachable = coroutineScope {
            candidates.map { host ->
                async(Dispatchers.IO) {
                    val request = Request.Builder().url("${Hosts.baseUrl(host, port)}/api/v1/health").build()
                    try {
                        probe.newCall(request).execute().use { it.isSuccessful }
                    } catch (_: IOException) {
                        false
                    } catch (_: IllegalArgumentException) {
                        false
                    }
                }
            }.awaitAll()
        }
        return candidates.zip(reachable).firstOrNull { it.second }?.first
    }

    private fun restartLoop() {
        loop?.cancel()
        loop = scope.launch(Dispatchers.IO) {
            while (isActive) {
                val agent = paired ?: return@launch
                if (!networkUsable()) {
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
            .url("${Hosts.baseUrl(agent.host, agent.port)}/api/v1/ws")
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
                val hello = ClientHello(phoneDeviceId = phoneDeviceId, appVersion = appVersion, visiblePageId = pageId)
                webSocket.send(json.encodeToString(ClientHello.serializer(), hello))
                opened.complete(Unit)
            }

            override fun onMessage(webSocket: WebSocket, text: String) {
                if (current()) handleMessage(webSocket, text)
            }

            override fun onClosing(webSocket: WebSocket, code: Int, reason: String) {
                webSocket.close(1000, null)
                if (current()) {
                    connected.value = false
                    if (code == 1008 || reason.contains("revoked", ignoreCase = true)) {
                        status.value = "This phone was removed on the PC. Forget the PC in settings and pair again."
                    }
                }
            }

            override fun onClosed(webSocket: WebSocket, code: Int, reason: String) {
                if (current()) connected.value = false
            }

            override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                val unauthorized = response?.code == 401
                response?.close()
                if (current()) {
                    connected.value = false
                    status.value = if (unauthorized) {
                        "The PC no longer accepts this phone. Forget the PC in settings and pair again."
                    } else {
                        t.message ?: t.javaClass.simpleName
                    }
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
                    if (next.pages.none { it.id == pageId }) {
                        next.pages.firstOrNull()?.let { pageId = it.id }
                    }
                    metricIds = metricIdsForPage(next, pageId)
                    sendSubscribe(webSocket)
                }
                "approvalPrompt" -> {
                    val prompt = json.decodeFromString(ApprovalPrompt.serializer(), text)
                    if (approvals.value.none { it.prompt.promptId == prompt.promptId }) {
                        approvals.value = approvals.value + PendingApproval(prompt, System.currentTimeMillis())
                    }
                }
                "approvalResolved" -> {
                    element["promptId"]?.jsonPrimitive?.content?.let(::dismissApproval)
                }
                "telemetry" -> {
                    val frame = json.decodeFromString(TelemetryFrame.serializer(), text)
                    metrics.value = metrics.value + frame.metrics.associateBy { it.id }
                    var changed = false
                    frame.metrics.forEach { sample ->
                        val value = sample.number() ?: return@forEach
                        historyBuffers.getOrPut(sample.id) { RingBuffer(120) }.add(value)
                        changed = true
                    }
                    if (changed) {
                        history.value = historyBuffers.mapValues { it.value.snapshot() }
                    }
                }
                "processes" -> {
                    processes.value = json.decodeFromString(ProcessFrame.serializer(), text)
                }
                "actionResult" -> {
                    val result = json.decodeFromString(ActionResult.serializer(), text)
                    val actionId = result.requestId?.let(pendingActions::remove) ?: result.actionId ?: return
                    postFeedback(actionId, result.ok, if (result.ok) null else result.error ?: "The PC could not do that")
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

    private fun networkUsable(): Boolean {
        val cm = context.getSystemService(ConnectivityManager::class.java)
        val network = cm.activeNetwork ?: return false
        val caps = cm.getNetworkCapabilities(network) ?: return false
        return caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) ||
            caps.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET) ||
            caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN)
    }

    private fun listenForNetwork() {
        val cm = context.getSystemService(ConnectivityManager::class.java)
        val callback = object : ConnectivityManager.NetworkCallback() {
            override fun onAvailable(network: Network) {
                attempt = 0
            }
        }
        cm.registerDefaultNetworkCallback(callback)
        networkCallback = callback
    }

    private fun discover(deviceId: String) {
        val nsd = context.getSystemService(NsdManager::class.java)
        val listener = object : NsdManager.DiscoveryListener {
            override fun onStartDiscoveryFailed(serviceType: String?, errorCode: Int) {}
            override fun onStopDiscoveryFailed(serviceType: String?, errorCode: Int) {}
            override fun onDiscoveryStarted(serviceType: String?) {}
            override fun onDiscoveryStopped(serviceType: String?) {}
            override fun onServiceLost(serviceInfo: NsdServiceInfo?) {}
            override fun onServiceFound(serviceInfo: NsdServiceInfo) {
                if (!resolving.compareAndSet(false, true)) return
                nsd.resolveService(serviceInfo, object : NsdManager.ResolveListener {
                    override fun onResolveFailed(serviceInfo: NsdServiceInfo?, errorCode: Int) {
                        resolving.set(false)
                    }

                    override fun onServiceResolved(resolved: NsdServiceInfo) {
                        resolving.set(false)
                        val advertised = resolved.attributes["deviceId"]?.toString(Charsets.UTF_8)
                        if (advertised != deviceId) return
                        val host = resolved.host?.hostAddress ?: return
                        if (!Hosts.usable(host)) return
                        val agent = paired ?: return
                        if (agent.host != host || agent.port != resolved.port) {
                            paired = agent.copy(host = host, port = resolved.port)
                            currentHost.value = "$host:${resolved.port}"
                        }
                        attempt = 0
                    }
                })
            }
        }
        nsd.discoverServices("_deskpanel._tcp.", NsdManager.PROTOCOL_DNS_SD, listener)
        discovery = listener
    }
}

data class PendingApproval(val prompt: ApprovalPrompt, val receivedAtMillis: Long)

data class ActionFeedback(val id: Long, val actionId: String, val ok: Boolean, val message: String?)
