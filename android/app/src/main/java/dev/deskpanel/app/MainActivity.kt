package dev.deskpanel.app

import android.os.Bundle
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.compose.BackHandler
import androidx.activity.compose.setContent
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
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
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import androidx.lifecycle.viewmodel.compose.viewModel
import dev.deskpanel.app.ui.ApprovalCard
import dev.deskpanel.app.ui.DashboardScreen
import dev.deskpanel.app.ui.PairingScanner
import dev.deskpanel.app.ui.SettingsScreen
import kotlinx.coroutines.delay

class MainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContent {
            val model: PanelViewModel = viewModel()
            val manager = model.manager
            val paired by model.paired.collectAsState()
            val pairing by model.pairing.collectAsState()
            val code by model.pairingCode.collectAsState()
            val error by model.pairingError.collectAsState()
            val layout by manager.layout.collectAsState()
            val metrics by manager.metrics.collectAsState()
            val connected by manager.connected.collectAsState()
            val status by manager.status.collectAsState()
            val currentHost by manager.currentHost.collectAsState()
            val approvals by manager.approvals.collectAsState()

            var qr by rememberSaveable { mutableStateOf("") }
            var showPaste by rememberSaveable { mutableStateOf(false) }
            var pairingStarted by rememberSaveable { mutableStateOf(false) }
            var scanArmed by rememberSaveable { mutableStateOf(false) }
            var showSettings by rememberSaveable { mutableStateOf(false) }
            var shift by remember { mutableIntStateOf(0) }
            var dimmed by remember { mutableStateOf(false) }
            var nightClock by remember { mutableStateOf(false) }
            var lastTouch by remember { mutableLongStateOf(System.currentTimeMillis()) }

            fun beginPairing(payload: String) {
                if (pairing || payload.isBlank()) return
                scanArmed = false
                qr = payload
                model.pair(payload)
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

            BackHandler(enabled = showSettings) { showSettings = false }

            MaterialTheme(colorScheme = darkColorScheme(background = Color.Black, surface = Color.Black)) {
                val agent = paired
                when {
                    agent == null -> Column(
                        modifier = Modifier
                            .fillMaxSize()
                            .background(Color.Black)
                            .verticalScroll(rememberScrollState())
                            .padding(24.dp),
                        verticalArrangement = Arrangement.spacedBy(12.dp)
                    ) {
                        Text("Pair DeskPanel", color = Color.White, style = MaterialTheme.typography.headlineMedium)
                        if (!pairingStarted) {
                            Text("Tap Pair, then scan the QR code on the PC settings page.", color = Color(0xFFB7C3CE))
                            Button(onClick = {
                                pairingStarted = true
                                scanArmed = true
                                model.clearPairingMessages()
                            }) { Text("Pair") }
                        } else {
                            Text("Scan the QR code on the PC settings page.", color = Color(0xFFB7C3CE))
                            PairingScanner(enabled = scanArmed && !pairing, onQrCode = ::beginPairing)
                            code?.let { Text("Verification code $it", color = Color.White) }
                            error?.let { Text(it, color = Color(0xFFFF8A80)) }
                            if (pairing) {
                                Text("Pairing… confirm the code on the PC.", color = Color(0xFFB7C3CE))
                            } else if (!scanArmed) {
                                Button(onClick = {
                                    scanArmed = true
                                    model.clearPairingMessages()
                                }) { Text("Scan again") }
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
                                model.clearPairingMessages()
                            }) { Text("Cancel") }
                        }
                    }

                    showSettings -> SettingsScreen(
                        agent = agent,
                        currentHost = currentHost,
                        connected = connected,
                        status = status,
                        onSaveHost = { host, port ->
                            model.setManualHost(host, port)
                            showSettings = false
                        },
                        onForget = {
                            showSettings = false
                            pairingStarted = false
                            scanArmed = false
                            model.forget()
                        },
                        onClose = { showSettings = false }
                    )

                    else -> Box(Modifier.fillMaxSize()) {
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
                        if (!connected) {
                            Text(
                                status,
                                color = Color(0xFFFFC48A),
                                modifier = Modifier
                                    .align(Alignment.BottomStart)
                                    .padding(12.dp)
                            )
                        }
                        TextButton(
                            onClick = { showSettings = true },
                            modifier = Modifier
                                .align(Alignment.BottomEnd)
                                .padding(4.dp)
                        ) { Text("Settings", color = Color(0xFF8AA0B5)) }
                        approvals.firstOrNull()?.let { pending ->
                            LaunchedEffect(pending.prompt.promptId) {
                                lastTouch = System.currentTimeMillis()
                            }
                            ApprovalCard(
                                pending = pending,
                                queued = approvals.size - 1,
                                onDecision = { decision -> manager.answerApproval(pending.prompt.promptId, decision) },
                                onTimeout = { manager.dismissApproval(pending.prompt.promptId) }
                            )
                        }
                    }
                }
            }
        }
    }
}
