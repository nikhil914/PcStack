package dev.deskpanel.protocol

import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.jsonPrimitive

object PairingConfirm {
    fun statusOf(body: JsonObject): String? =
        body.stringField("status") ?: body.stringField("Status")

    fun isPaired(status: String?): Boolean = status.equals("paired", ignoreCase = true)

    fun isRejectedOrExpired(status: String?): Boolean =
        status.equals("rejected", ignoreCase = true) || status.equals("expired", ignoreCase = true)

    fun isPending(status: String?): Boolean =
        status.isNullOrBlank() ||
            status.equals("pendingDesktop", ignoreCase = true) ||
            status.equals("pendingPhone", ignoreCase = true)

    private fun JsonObject.stringField(name: String): String? =
        this[name]?.jsonPrimitive?.contentOrNull?.trim()?.takeIf { it.isNotEmpty() }
}
