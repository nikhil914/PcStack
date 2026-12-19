package dev.deskpanel.app

import android.os.Bundle
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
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
import androidx.compose.ui.unit.dp
import dev.deskpanel.app.data.ConnectionManager
import dev.deskpanel.app.data.PairedAgent
import dev.deskpanel.app.data.PairingStore
import dev.deskpanel.app.ui.DashboardScreen
import dev.deskpanel.app.ui.PairingScanner
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

class MainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContent {
            val scope = rememberCoroutineScope()
            val manager = remember { ConnectionManager(applicationContext, scope) }
            val store = remember { PairingStore(applicationContext) }
            var qr by remember { mutableStateOf("") }
            var code by remember { mutableStateOf<String?>(null) }
            var paired by remember { mutableStateOf(store.load()) }
            var pairing by remember { mutableStateOf(false) }
            var pairingStarted by remember { mutableStateOf(false) }
            var showPaste by remember { mutableStateOf(false) }
            var scanArmed by remember { mutableStateOf(false) }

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
                if (pairing || payload.isBlank()) return
                pairing = true
                scanArmed = false
                error = null
                qr = payload
                scope.launch {
                    try {
                        val agent = manager.pair(payload, "Desk Phone") { code = it }
                        store.save(agent)
                        paired = agent
                    } catch (ex: Exception) {
                        error = ex.message ?: ex.javaClass.simpleName
                        pairing = false
                    }
                }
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
                            }) { Text("Pair") }
                        } else {
                            Text("Scan the QR code on the PC settings page.", color = Color(0xFFB7C3CE))
                            PairingScanner(enabled = scanArmed && !pairing, onQrCode = ::beginPairing)
                            code?.let { Text("Verification code $it", color = Color.White) }
                            error?.let { Text(it, color = Color(0xFFFF8A80)) }
                            if (pairing) {
                                Text("Pairing… confirm the code on the PC.", color = Color(0xFFB7C3CE))
                            } else if (!scanArmed) {
                                Button(onClick = { scanArmed = true; error = null; code = null }) { Text("Scan again") }
                            }
                            TextButton(onClick = { showPaste = !showPaste }) {
                                Text(if (showPaste) "Hide manual paste" else "Can't scan? Paste payload")
                            }
                            if (showPaste) {
                                OutlinedTextField(value = qr, onValueChange = { qr = it }, label = { Text("QR payload") })
                                Button(onClick = { beginPairing(qr) }, enabled = !pairing) { Text("Pair with pasted payload") }
                            }
                            TextButton(onClick = {
                                pairingStarted = false
                                scanArmed = false
                                showPaste = false
                                pairing = false
                                error = null
                                code = null
                            }) { Text("Cancel") }
                        }
                    }
                } else {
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
                    Text(status, color = Color(0xFF8AA0B5), modifier = Modifier.padding(8.dp))
                }
            }
        }
    }
}
