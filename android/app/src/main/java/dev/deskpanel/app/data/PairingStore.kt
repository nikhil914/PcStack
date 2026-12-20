package dev.deskpanel.app.data

import android.content.Context

class PairingStore(context: Context) {
    private val prefs = context.getSharedPreferences("deskpanel", Context.MODE_PRIVATE)

    fun save(agent: PairedAgent) {
        prefs.edit()
            .putString("deviceId", agent.deviceId)
            .putString("displayName", agent.displayName)
            .putString("host", agent.host)
            .putInt("port", agent.port)
            .putString("certSha256", agent.certSha256)
            .putString("bearerToken", agent.bearerToken)
            .apply()
    }

    fun load(): PairedAgent? {
        val token = prefs.getString("bearerToken", null) ?: return null
        return PairedAgent(
            deviceId = prefs.getString("deviceId", "") ?: "",
            displayName = prefs.getString("displayName", "") ?: "",
            host = prefs.getString("host", "") ?: "",
            port = prefs.getInt("port", 8766),
            certSha256 = prefs.getString("certSha256", "") ?: "",
            bearerToken = token
        )
    }

    fun clear() {
        prefs.edit().clear().apply()
    }
}
