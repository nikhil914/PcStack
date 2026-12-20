package dev.deskpanel.app.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import dev.deskpanel.app.data.PairedAgent

@Composable
fun SettingsScreen(
    agent: PairedAgent,
    currentHost: String?,
    connected: Boolean,
    status: String,
    onSaveHost: (String, Int) -> Unit,
    onForget: () -> Unit,
    onClose: () -> Unit
) {
    var host by rememberSaveable { mutableStateOf(agent.host) }
    var port by rememberSaveable { mutableStateOf(agent.port.toString()) }
    var confirmForget by rememberSaveable { mutableStateOf(false) }
    val portNumber = port.toIntOrNull()?.takeIf { it in 1..65535 }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black)
            .windowInsetsPadding(WindowInsets.safeDrawing)
            .verticalScroll(rememberScrollState())
            .padding(24.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        Text("Settings", color = Color.White, style = MaterialTheme.typography.headlineMedium)
        Text("PC: ${agent.displayName}", color = Color.White)
        Text("Address: ${currentHost ?: "${agent.host}:${agent.port}"}", color = Color(0xFFB7C3CE))
        Text(if (connected) "Connected" else status, color = if (connected) Color(0xFF8FE3A2) else Color(0xFFFFC48A))

        Text("Connect to a different address", color = Color.White, style = MaterialTheme.typography.titleMedium)
        Text(
            "Use this when the phone cannot find the PC by itself, for example on a network that blocks discovery or over Tailscale.",
            color = Color(0xFFB7C3CE)
        )
        OutlinedTextField(
            value = host,
            onValueChange = { host = it },
            label = { Text("PC address or name") },
            singleLine = true,
            modifier = Modifier.fillMaxWidth()
        )
        OutlinedTextField(
            value = port,
            onValueChange = { port = it.filter(Char::isDigit).take(5) },
            label = { Text("Port") },
            singleLine = true,
            isError = portNumber == null,
            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
            modifier = Modifier.fillMaxWidth()
        )
        Button(
            onClick = { portNumber?.let { onSaveHost(host, it) } },
            enabled = host.isNotBlank() && portNumber != null
        ) { Text("Connect to this address") }

        Text("Pair again", color = Color.White, style = MaterialTheme.typography.titleMedium)
        Text(
            "Forget this PC when it was reinstalled, its certificate changed, or you want to pair a different PC.",
            color = Color(0xFFB7C3CE)
        )
        OutlinedButton(onClick = { confirmForget = true }) { Text("Forget this PC") }

        Row(horizontalArrangement = Arrangement.End, modifier = Modifier.fillMaxWidth()) {
            TextButton(onClick = onClose) { Text("Back to dashboard") }
        }
    }

    if (confirmForget) {
        AlertDialog(
            onDismissRequest = { confirmForget = false },
            title = { Text("Forget ${agent.displayName}?") },
            text = { Text("The phone disconnects and you will need to scan the QR code on the PC again.") },
            confirmButton = {
                TextButton(onClick = {
                    confirmForget = false
                    onForget()
                }) { Text("Forget") }
            },
            dismissButton = {
                TextButton(onClick = { confirmForget = false }) { Text("Keep") }
            }
        )
    }
}
