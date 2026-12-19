package dev.deskpanel.app.data

import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageInstaller
import okhttp3.Request

class OtaInstaller(private val context: Context) {
    fun downloadAndInstall(agent: PairedAgent) {
        val client = PinnedClients.create(agent.certSha256)
        val request = Request.Builder()
            .url("https://${agent.host}:${agent.port}/api/v1/app/apk")
            .header("Authorization", "Bearer ${agent.bearerToken}")
            .build()
        client.newCall(request).execute().use { response ->
            if (!response.isSuccessful) return
            val bytes = response.body?.bytes() ?: return
            val installer = context.packageManager.packageInstaller
            val params = PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL)
            val sessionId = installer.createSession(params)
            installer.openSession(sessionId).use { session ->
                session.openWrite("deskpanel", 0, bytes.size.toLong()).use { output ->
                    output.write(bytes)
                    session.fsync(output)
                }
                val intent = Intent(context, OtaInstallReceiver::class.java)
                val pending = PendingIntent.getBroadcast(
                    context,
                    sessionId,
                    intent,
                    PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_MUTABLE
                )
                session.commit(pending.intentSender)
            }
        }
    }
}
