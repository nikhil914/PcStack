package dev.deskpanel.app

import android.app.Application
import android.os.Build
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import dev.deskpanel.app.data.ConnectionManager
import dev.deskpanel.app.data.PairedAgent
import dev.deskpanel.app.data.PairingStore
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch

/** Owns the connection so it survives rotation and is closed once when the activity finishes. */
class PanelViewModel(application: Application) : AndroidViewModel(application) {
    private val store = PairingStore(application)
    val manager = ConnectionManager(application, viewModelScope, store.phoneDeviceId(), BuildConfig.VERSION_NAME)

    private val _paired = MutableStateFlow(store.load())
    val paired: StateFlow<PairedAgent?> = _paired.asStateFlow()
    private val _pairing = MutableStateFlow(false)
    val pairing: StateFlow<Boolean> = _pairing.asStateFlow()
    private val _pairingCode = MutableStateFlow<String?>(null)
    val pairingCode: StateFlow<String?> = _pairingCode.asStateFlow()
    private val _pairingError = MutableStateFlow<String?>(null)
    val pairingError: StateFlow<String?> = _pairingError.asStateFlow()

    private var pairingJob: Job? = null

    init {
        _paired.value?.let(manager::start)
    }

    fun pair(payload: String) {
        if (_pairing.value || payload.isBlank()) return
        _pairing.value = true
        _pairingError.value = null
        _pairingCode.value = null
        pairingJob = viewModelScope.launch {
            try {
                val agent = manager.pair(payload.trim(), Build.MODEL ?: "Android phone") { _pairingCode.value = it }
                store.save(agent)
                _paired.value = agent
                manager.start(agent)
            } catch (cancel: CancellationException) {
                throw cancel
            } catch (failure: Exception) {
                _pairingError.value = failure.message ?: failure.javaClass.simpleName
            } finally {
                _pairing.value = false
            }
        }
    }

    /** Stops a pairing attempt that is waiting on the PC. */
    fun cancelPairing() {
        pairingJob?.cancel()
        pairingJob = null
        _pairing.value = false
        clearPairingMessages()
    }

    fun clearPairingMessages() {
        _pairingError.value = null
        _pairingCode.value = null
    }

    fun forget() {
        manager.stop()
        store.clear()
        _paired.value = null
        clearPairingMessages()
    }

    fun setManualHost(host: String, port: Int) {
        val current = _paired.value ?: return
        val next = current.copy(host = host.trim(), port = port)
        store.save(next)
        _paired.value = next
        manager.updateHost(next.host, next.port)
    }

    override fun onCleared() {
        manager.stop()
    }
}
