package com.wink.sink.shizuku

import android.content.Context
import android.net.wifi.WifiManager
import android.os.Build
import android.util.Log
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

sealed class ReceiverState {
    data object Idle : ReceiverState()
    data class WaitingForWindows(val deviceName: String, val diagnostic: String) : ReceiverState()
    data class Connected(val sourceHost: String) : ReceiverState()
    data class Error(val message: String) : ReceiverState()
}

class P2pSessionManager(
    context: Context,
    private val shizukuService: WfdShizukuService
) {
    companion object {
        const val TAG = "P2pSessionManager"
        const val DEFAULT_DEVICE_NAME = "Lenovo Tab Pro Display"
    }

    private val wifiManager =
        context.applicationContext.getSystemService(Context.WIFI_SERVICE) as WifiManager
    private var lowLatencyWifiLock: WifiManager.WifiLock? = null

    private val _state = MutableStateFlow<ReceiverState>(ReceiverState.Idle)
    val state: StateFlow<ReceiverState> = _state.asStateFlow()

    fun startAdvertising(deviceName: String = DEFAULT_DEVICE_NAME) {
        acquireLowLatencyWifiLock()
        val diag = shizukuService.probeWfdInfoClasses()
        Log.i(TAG, "Anúncio Win+K iniciado como '$deviceName' | $diag")
        _state.value = ReceiverState.WaitingForWindows(deviceName, diag)
    }

    fun markConnected(sourceHost: String) {
        _state.value = ReceiverState.Connected(sourceHost)
    }

    fun markError(message: String) {
        _state.value = ReceiverState.Error(message)
    }

    fun stopAdvertising() {
        releaseLowLatencyWifiLock()
        _state.value = ReceiverState.Idle
    }

    private fun acquireLowLatencyWifiLock() {
        if (lowLatencyWifiLock?.isHeld == true) return
        val mode = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            WifiManager.WIFI_MODE_FULL_LOW_LATENCY
        } else {
            @Suppress("DEPRECATION")
            WifiManager.WIFI_MODE_FULL_HIGH_PERF
        }
        lowLatencyWifiLock = wifiManager.createWifiLock(mode, "WinKSink:LowLatency").apply {
            setReferenceCounted(false)
            acquire()
        }
    }

    private fun releaseLowLatencyWifiLock() {
        try {
            if (lowLatencyWifiLock?.isHeld == true) {
                lowLatencyWifiLock?.release()
            }
        } catch (_: Exception) {}
        lowLatencyWifiLock = null
    }
}
