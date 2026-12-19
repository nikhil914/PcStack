package dev.deskpanel.app.data

data class PairedAgent(
    val deviceId: String,
    val displayName: String,
    val host: String,
    val port: Int,
    val certSha256: String,
    val bearerToken: String
)
