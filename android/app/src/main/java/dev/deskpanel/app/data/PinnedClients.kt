package dev.deskpanel.app.data

import dev.deskpanel.protocol.CertificatePinning
import okhttp3.OkHttpClient
import java.security.SecureRandom
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import java.util.concurrent.TimeUnit
import javax.net.ssl.SSLContext
import javax.net.ssl.X509TrustManager

object PinnedClients {
    fun create(expectedSha256: String): OkHttpClient {
        val trustManager = PinningTrustManager(expectedSha256)
        val ssl = SSLContext.getInstance("TLS")
        ssl.init(null, arrayOf(trustManager), SecureRandom())
        return OkHttpClient.Builder()
            .sslSocketFactory(ssl.socketFactory, trustManager)
            .hostnameVerifier { _, session ->
                val cert = session.peerCertificates.firstOrNull() as? X509Certificate
                cert != null && CertificatePinning.matches(cert, expectedSha256)
            }
            .connectTimeout(8, TimeUnit.SECONDS)
            .readTimeout(0, TimeUnit.SECONDS)
            .writeTimeout(8, TimeUnit.SECONDS)
            .retryOnConnectionFailure(false)
            .build()
    }
}

class PinningTrustManager(private val expectedSha256: String) : X509TrustManager {
    override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) {
        throw CertificateException("Client certificates are unused")
    }

    override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) {
        val leaf = chain?.firstOrNull() ?: throw CertificateException("Missing server certificate")
        try {
            CertificatePinning.assertPinned(leaf, expectedSha256)
        } catch (mismatch: SecurityException) {
            throw CertificateException(mismatch.message, mismatch)
        }
    }

    override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
}
