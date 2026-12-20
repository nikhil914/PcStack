package dev.deskpanel.app

import android.content.ClipboardManager
import android.os.Bundle
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import dev.deskpanel.app.data.ConnectionManager
import dev.deskpanel.app.data.PairedAgent
import dev.deskpanel.app.data.PairingStore
import dev.deskpanel.app.ui.DashboardScreen
import dev.deskpanel.app.ui.PairingScanner
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

class MainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContent {
            val scope = rememberCoroutineScope()
            val manager = remember { ConnectionManager(applicationContext, scope) }
            val store = remember { PairingStore(applicationContext) }
            val haptics = LocalHapticFeedback.current
            var qr by remember { mutableStateOf("") }
            var code by remember { mutableStateOf<String?>(null) }
            var paired by remember { mutableStateOf(store.load()) }
            var pairing by remember { mutableStateOf(false) }
            var pairingStarted by remember { mutableStateOf(false) }
            var showPaste by remember { mutableStateOf(false) }
            var scanArmed by remember { mutableStateOf(false) }
            var lastFailedPayload by remember { mutableStateOf<String?>(null) }
            var pairingJob by remember { mutableStateOf<Job?>(null) }

            LaunchedEffect(paired) {
                paired?.let(manager::start)
            }
            var error by remember { mutableStateOf<String?>(null) }
            val layout by manager.layout.collectAsState()
            val metrics by manager.metrics.collectAsState()
            val connected by manager.connected.collectAsState()
            val status by manager.status.collectAsState()
            var shift by remember { mutableIntStateOf(0) }
            var dimmed by remember { mutableStateOf(false) }
            var nightClock by remember { mutableStateOf(false) }
            var lastTouch by remember { mutableStateOf(System.currentTimeMillis()) }

            fun beginPairing(payload: String) {
                val trimmed = payload.trim()
                if (pairing || trimmed.isBlank()) return
                if (trimmed == lastFailedPayload) return
                pairing = true
                scanArmed = false
                error = null
                qr = trimmed
                haptics.performHapticFeedback(HapticFeedbackType.LongPress)
                pairingJob = scope.launch {
                    try {
                        val agent = manager.pair(trimmed, "Desk Phone") { code = it }
                        store.save(agent)
                        paired = agent
                    } catch (cancelled: CancellationException) {
                        pairing = false
                        throw cancelled
                    } catch (ex: Exception) {
                        error = ex.message ?: ex.javaClass.simpleName
                        lastFailedPayload = trimmed
                        pairing = false
                    }
                }
            }

            fun pasteFromClipboard() {
                val clipboard = getSystemService(CLIPBOARD_SERVICE) as ClipboardManager
                val text = clipboard.primaryClip?.takeIf { it.itemCount > 0 }?.getItemAt(0)?.coerceToText(this)?.toString().orEmpty()
                if (text.isBlank()) {
                    error = "Clipboard is empty. Copy the QR payload from the PC settings page."
                    showPaste = true
                    return
                }
                qr = text.trim()
                showPaste = true
                lastFailedPayload = null
                beginPairing(qr)
            }

            fun resetPairingUi() {
                pairingJob?.cancel()
                pairingJob = null
                pairingStarted = false
                scanArmed = false
                showPaste = false
                pairing = false
                error = null
                code = null
                lastFailedPayload = null
            }

            fun forgetPc() {
                manager.stop()
                store.clear()
                paired = null
                resetPairingUi()
            }

            LaunchedEffect(connected) {
                if (connected) {
                    window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
                } else {
                    delay(30_000)
                    if (!manager.connected.value) {
                        window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
                    }
                }
            }

            LaunchedEffect(Unit) {
                while (true) {
                    delay(120_000)
                    shift = if (shift == 0) 3 else 0
                }
            }

            LaunchedEffect(lastTouch, connected) {
                dimmed = false
                nightClock = false
                delay(45_000)
                dimmed = true
                delay(30_000)
                nightClock = true
            }

            MaterialTheme(colorScheme = darkColorScheme(background = Color.Black, surface = Color.Black)) {
                if (paired == null) {
                    Column(
                        modifier = Modifier.fillMaxSize().background(Color.Black).padding(24.dp),
                        verticalArrangement = Arrangement.spacedBy(12.dp)
                    ) {
                        Text("Pair DeskPanel", color = Color.White, style = MaterialTheme.typography.headlineMedium)
                        if (!pairingStarted) {
                            Text("Tap Pair, then scan the QR code on the PC settings page.", color = Color(0xFFB7C3CE))
                            Button(onClick = {
                                pairingStarted = true
                                scanArmed = true
                                error = null
                                code = null
                                lastFailedPayload = null
                            }) { Text("Pair") }
                            TextButton(onClick = { showPaste = !showPaste }) {
                                Text(if (showPaste) "Hide manual paste" else "Can't scan? Paste payload")
                            }
                            TextButton(onClick = { pasteFromClipboard() }, enabled = !pairing) {
                                Text("Paste from clipboard")
                            }
                            if (showPaste) {
                                OutlinedTextField(value = qr, onValueChange = { qr = it }, label = { Text("QR payload") })
                                Button(onClick = {
                                    lastFailedPayload = null
                                    beginPairing(qr)
                                }, enabled = !pairing) { Text("Pair with pasted payload") }
                            }
                            error?.let { Text(it, color = Color(0xFFFF8A80)) }
                            code?.let {
                                Text("Verification code", color = Color(0xFFB7C3CE))
                                Text(it, color = Color.White, fontSize = 36.sp)
                            }
                            if (pairing) {
                                Text("Pairing… confirm the code on the PC.", color = Color(0xFFB7C3CE))
                            }
                        } else {
                            Text("Scan the QR code on the PC settings page.", color = Color(0xFFB7C3CE))
                            PairingScanner(enabled = scanArmed && !pairing, onQrCode = ::beginPairing)
                            code?.let {
                                Text("Confirm this code on the PC", color = Color(0xFFB7C3CE))
                                Text(it, color = Color.White, fontSize = 36.sp)
                            }
                            error?.let { Text(it, color = Color(0xFFFF8A80)) }
                            if (pairing) {
                                Text("Pairing… confirm the code on the PC.", color = Color(0xFFB7C3CE))
                            } else if (!scanArmed) {
                                Button(onClick = {
                                    scanArmed = true
                                    error = null
                                    code = null
                                    lastFailedPayload = null
                                }) { Text("Scan again") }
                            }
                            TextButton(onClick = { showPaste = !showPaste }) {
                                Text(if (showPaste) "Hide manual paste" else "Can't scan? Paste payload")
                            }
                            TextButton(onClick = { pasteFromClipboard() }, enabled = !pairing) {
                                Text("Paste from clipboard")
                            }
                            if (showPaste) {
                                OutlinedTextField(value = qr, onValueChange = { qr = it }, label = { Text("QR payload") })
                                Button(onClick = {
                                    lastFailedPayload = null
                                    beginPairing(qr)
                                }, enabled = !pairing) { Text("Pair with pasted payload") }
                            }
                            TextButton(onClick = { resetPairingUi() }) { Text("Cancel") }
                        }
                    }
                } else {
                    Column(modifier = Modifier.fillMaxSize().background(Color.Black)) {
                        Box(modifier = Modifier.weight(1f).fillMaxWidth()) {
                        DashboardScreen(
                            layout = layout,
                            metrics = metrics,
                            sparkline = manager.sparkline.snapshot(),
                            shiftDp = shift,
                            dimmed = dimmed,
                            nightClock = nightClock,
                            onAction = manager::sendAction,
                            onWake = {
                                lastTouch = System.currentTimeMillis()
                                dimmed = false
                                nightClock = false
                            }
                        )
                        }
                        Row(
                            modifier = Modifier.fillMaxWidth().padding(8.dp),
                            horizontalArrangement = Arrangement.SpaceBetween
                        ) {
                            Text(
                                if (connected) status else status.ifBlank { "Reconnecting…" },
                                color = Color(0xFF8AA0B5)
                            )
                            TextButton(onClick = { forgetPc() }) { Text("Forget this PC") }
                        }
                    }
                }
            }
        }
    }
}
