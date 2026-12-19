package dev.deskpanel.app.data

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

class PairingStore(context: Context) {
    private val prefs = context.getSharedPreferences("deskpanel", Context.MODE_PRIVATE)

    fun save(agent: PairedAgent) {
        prefs.edit()
            .putString("deviceId", agent.deviceId)
            .putString("displayName", agent.displayName)
            .putString("host", agent.host)
            .putInt("port", agent.port)
            .putString("certSha256", agent.certSha256)
            .putString(TOKEN_KEY, TokenCipher.encrypt(agent.bearerToken))
            .remove(LEGACY_TOKEN_KEY)
            .apply()
    }

    fun load(): PairedAgent? {
        val token = prefs.getString(TOKEN_KEY, null)?.let(TokenCipher::decrypt)
            ?: migrateLegacyToken()
            ?: return null
        return PairedAgent(
            deviceId = prefs.getString("deviceId", "") ?: "",
            displayName = prefs.getString("displayName", "") ?: "",
            host = prefs.getString("host", "") ?: "",
            port = prefs.getInt("port", 8766),
            certSha256 = prefs.getString("certSha256", "") ?: "",
            bearerToken = token
        )
    }

    /** Forgets the paired PC but keeps this phone's own id. */
    fun clear() {
        val editor = prefs.edit()
        prefs.all.keys.filter { it != PHONE_ID_KEY }.forEach(editor::remove)
        editor.apply()
    }

    /** A random id for this phone, created once and kept across pairings. */
    fun phoneDeviceId(): String {
        prefs.getString(PHONE_ID_KEY, null)?.let { return it }
        val id = java.util.UUID.randomUUID().toString()
        prefs.edit().putString(PHONE_ID_KEY, id).apply()
        return id
    }

    private fun migrateLegacyToken(): String? {
        val plain = prefs.getString(LEGACY_TOKEN_KEY, null) ?: return null
        prefs.edit()
            .putString(TOKEN_KEY, TokenCipher.encrypt(plain))
            .remove(LEGACY_TOKEN_KEY)
            .apply()
        return plain
    }

    private companion object {
        const val TOKEN_KEY = "bearerTokenSealed"
        const val LEGACY_TOKEN_KEY = "bearerToken"
        const val PHONE_ID_KEY = "phoneDeviceId"
    }
}

/** AES-GCM with a non-exportable key in the Android Keystore. */
private object TokenCipher {
    private const val ALIAS = "deskpanel.bearer"
    private const val TRANSFORMATION = "AES/GCM/NoPadding"
    private const val IV_BYTES = 12

    fun encrypt(plain: String): String {
        val cipher = Cipher.getInstance(TRANSFORMATION)
        cipher.init(Cipher.ENCRYPT_MODE, key())
        val sealed = cipher.iv + cipher.doFinal(plain.toByteArray(Charsets.UTF_8))
        return Base64.encodeToString(sealed, Base64.NO_WRAP)
    }

    fun decrypt(sealed: String): String? = runCatching {
        val bytes = Base64.decode(sealed, Base64.NO_WRAP)
        val cipher = Cipher.getInstance(TRANSFORMATION)
        cipher.init(Cipher.DECRYPT_MODE, key(), GCMParameterSpec(128, bytes.copyOfRange(0, IV_BYTES)))
        String(cipher.doFinal(bytes.copyOfRange(IV_BYTES, bytes.size)), Charsets.UTF_8)
    }.getOrNull()

    private fun key(): SecretKey {
        val keyStore = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        (keyStore.getKey(ALIAS, null) as? SecretKey)?.let { return it }
        val generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore")
        generator.init(
            KeyGenParameterSpec.Builder(ALIAS, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256)
                .build()
        )
        return generator.generateKey()
    }
}
