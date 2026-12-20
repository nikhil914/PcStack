package dev.deskpanel.app.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.unit.dp
import dev.deskpanel.app.data.PendingApproval
import kotlinx.coroutines.delay

/** Full-screen prompt for an AI coding tool's command. Times out on its own and the PC keeps its normal prompt. */
@Composable
fun ApprovalCard(
    pending: PendingApproval,
    queued: Int,
    onDecision: (String) -> Unit,
    onTimeout: () -> Unit
) {
    val prompt = pending.prompt
    val haptics = LocalHapticFeedback.current
    var now by remember { mutableLongStateOf(System.currentTimeMillis()) }
    val deadline = pending.receivedAtMillis + prompt.timeoutSeconds * 1000L
    val secondsLeft = ((deadline - now) / 1000).coerceAtLeast(0)

    LaunchedEffect(prompt.promptId) {
        haptics.performHapticFeedback(HapticFeedbackType.LongPress)
        while (System.currentTimeMillis() < deadline) {
            now = System.currentTimeMillis()
            delay(250)
        }
        onTimeout()
    }

    val riskColor = when (prompt.risk) {
        "high" -> Color(0xFFFF6B6B)
        "low" -> Color(0xFF8FE3A2)
        else -> Color(0xFFFFC48A)
    }
    val sourceName = when (prompt.source) {
        "claude-code" -> "Claude Code"
        "cursor" -> "Cursor"
        "opencode" -> "OpenCode"
        else -> prompt.source
    }

    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black.copy(alpha = 0.94f))
            .padding(24.dp),
        contentAlignment = Alignment.Center
    ) {
        Column(
            verticalArrangement = Arrangement.spacedBy(16.dp),
            modifier = Modifier
                .fillMaxWidth()
                .semantics { liveRegion = LiveRegionMode.Assertive }
        ) {
            Text("$sourceName wants to run", color = Color.White, style = MaterialTheme.typography.headlineSmall)
            Row(horizontalArrangement = Arrangement.spacedBy(12.dp), verticalAlignment = Alignment.CenterVertically) {
                Text(
                    "${prompt.risk.replaceFirstChar(Char::uppercase)} risk",
                    color = riskColor,
                    modifier = Modifier
                        .border(1.dp, riskColor)
                        .padding(horizontal = 8.dp, vertical = 2.dp)
                )
                Text("${secondsLeft}s left", color = Color(0xFFB7C3CE))
                if (queued > 0) Text("$queued more waiting", color = Color(0xFFB7C3CE))
            }
            Text(
                prompt.commandPreview,
                color = Color.White,
                fontFamily = FontFamily.Monospace,
                modifier = Modifier
                    .fillMaxWidth()
                    .heightIn(max = 240.dp)
                    .background(Color(0xFF101418))
                    .verticalScroll(rememberScrollState())
                    .padding(12.dp)
            )
            Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                OutlinedButton(onClick = { onDecision("deny") }, modifier = Modifier.weight(1f)) { Text("Deny") }
                Button(
                    onClick = { onDecision("allow") },
                    colors = ButtonDefaults.buttonColors(containerColor = Color(0xFF2E7D4F)),
                    modifier = Modifier.weight(1f)
                ) { Text("Allow") }
            }
            if (prompt.supportsAlwaysAllow) {
                OutlinedButton(onClick = { onDecision("alwaysAllow") }, modifier = Modifier.fillMaxWidth()) {
                    Text("Always allow this exact command")
                }
            }
        }
    }
}
