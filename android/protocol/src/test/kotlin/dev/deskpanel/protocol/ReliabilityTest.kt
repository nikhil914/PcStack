package dev.deskpanel.protocol

import java.math.BigInteger
import java.security.KeyPairGenerator
import java.security.cert.X509Certificate
import java.util.Date
import javax.security.auth.x500.X500Principal
import kotlin.random.Random
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertTrue

class ReliabilityTest {
    @Test
    fun backoffCapsAtSixtySecondsWithBoundedJitter() {
        val delay = ReconnectBackoff.delayMs(20, Random(1))
        assertTrue(delay in 48_000..72_000)
        val first = ReconnectBackoff.delayMs(0, Random(2))
        assertTrue(first in 1_600..2_400)
    }

    @Test
    fun ringBufferNeverExceedsCapacity() {
        val buffer = RingBuffer<Int>(120)
        repeat(500) { buffer.add(it) }
        assertEquals(120, buffer.size())
        assertEquals(380, buffer.snapshot().first())
        assertEquals(499, buffer.snapshot().last())
    }

    @Test
    fun mismatchedPinIsRejectedBeforeAnyTokenWouldBeSent() {
        val pinned = fakeCert("pinned-agent")
        val impostor = fakeCert("other-agent")
        val expected = CertificatePinning.sha256(pinned)
        assertTrue(CertificatePinning.matches(pinned, expected))
        assertFailsWith<SecurityException> {
            CertificatePinning.assertPinned(impostor, expected)
        }
    }

    private fun fakeCert(label: String): X509Certificate {
        val generator = KeyPairGenerator.getInstance("RSA")
        generator.initialize(2048)
        val keyPair = generator.generateKeyPair()
        val encoded = label.toByteArray() + keyPair.public.encoded
        val now = System.currentTimeMillis()
        return object : X509Certificate() {
            override fun checkValidity() {}
            override fun checkValidity(date: Date?) {}
            override fun getVersion() = 3
            override fun getSerialNumber() = BigInteger.ONE
            override fun getIssuerDN() = X500Principal("CN=$label")
            override fun getSubjectDN() = X500Principal("CN=$label")
            override fun getNotBefore() = Date(now)
            override fun getNotAfter() = Date(now + 86_400_000)
            override fun getTBSCertificate() = encoded
            override fun getSignature() = encoded
            override fun getSigAlgName() = "SHA256withRSA"
            override fun getSigAlgOID() = "1.2.840.113549.1.1.11"
            override fun getSigAlgParams(): ByteArray? = null
            override fun getIssuerUniqueID(): BooleanArray? = null
            override fun getSubjectUniqueID(): BooleanArray? = null
            override fun getKeyUsage(): BooleanArray? = null
            override fun getBasicConstraints() = -1
            override fun getEncoded() = encoded
            override fun verify(key: java.security.PublicKey?) {}
            override fun verify(key: java.security.PublicKey?, sigProvider: String?) {}
            override fun toString() = label
            override fun getPublicKey() = keyPair.public
            override fun hasUnsupportedCriticalExtension() = false
            override fun getCriticalExtensionOIDs() = emptySet<String>()
            override fun getNonCriticalExtensionOIDs() = emptySet<String>()
            override fun getExtensionValue(oid: String?) = null
        }
    }
}
