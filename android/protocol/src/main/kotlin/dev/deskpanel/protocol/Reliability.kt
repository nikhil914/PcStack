package dev.deskpanel.protocol

import java.security.MessageDigest
import java.security.cert.X509Certificate
import kotlin.math.min
import kotlin.random.Random

object ReconnectBackoff {
    private val stepsMs = longArrayOf(2_000, 5_000, 15_000, 30_000, 60_000)

    fun delayMs(attempt: Int, random: Random = Random.Default): Long {
        val base = stepsMs[min(attempt, stepsMs.lastIndex)]
        val jitter = (base * 0.2).toLong()
        return base + random.nextLong(-jitter, jitter + 1)
    }
}

class RingBuffer<T>(private val capacity: Int = 120) {
    private val items = ArrayDeque<T>(capacity)

    @Synchronized
    fun add(value: T) {
        if (items.size == capacity) {
            items.removeFirst()
        }
        items.addLast(value)
    }

    @Synchronized
    fun snapshot(): List<T> = items.toList()

    @Synchronized
    fun size(): Int = items.size
}

object CertificatePinning {
    fun sha256(certificate: X509Certificate): String {
        val digest = MessageDigest.getInstance("SHA-256").digest(certificate.encoded)
        return digest.joinToString("") { byte -> "%02x".format(byte.toInt() and 0xff) }
    }

    fun matches(certificate: X509Certificate, expectedSha256: String): Boolean {
        return sha256(certificate).equals(expectedSha256, ignoreCase = true)
    }

    fun assertPinned(certificate: X509Certificate, expectedSha256: String) {
        if (!matches(certificate, expectedSha256)) {
            throw SecurityException("Certificate pin mismatch")
        }
    }
}
