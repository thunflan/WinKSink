package com.wink.sink.shizuku

import android.annotation.SuppressLint
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.net.wifi.WifiManager
import android.net.wifi.p2p.WifiP2pManager
import android.os.Build
import android.os.Looper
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
    private val context: Context,
    private val shizukuService: WfdShizukuService
) {
    companion object {
        const val TAG = "P2pSessionManager"
        const val DEFAULT_DEVICE_NAME = "Lenovo Tab Pro Display"
    }

    private val appContext = context.applicationContext
    private val wifiManager = appContext.getSystemService(Context.WIFI_SERVICE) as WifiManager
    private var p2pManager: WifiP2pManager? = null
    private var p2pChannel: WifiP2pManager.Channel? = null
    private var lowLatencyWifiLock: WifiManager.WifiLock? = null
    private var receiverRegistered = false

    private val logLines = mutableListOf<String>()

    private val _state = MutableStateFlow<ReceiverState>(ReceiverState.Idle)
    val state: StateFlow<ReceiverState> = _state.asStateFlow()

    private var activeDeviceName = DEFAULT_DEVICE_NAME

    private val p2pReceiver = object : BroadcastReceiver() {
        override fun onReceive(ctx: Context, intent: Intent) {
            when (intent.action) {
                WifiP2pManager.WIFI_P2P_CONNECTION_CHANGED_ACTION -> {
                    val channel = p2pChannel ?: return
                    p2pManager?.requestConnectionInfo(channel) { info ->
                        if (info.groupFormed) {
                            val goAddr = info.groupOwnerAddress?.hostAddress ?: "desconhecido"
                            appendLog("P2P conectado! groupFormed=true, GO=$goAddr, isGO=${info.isGroupOwner}")
                        }
                    }
                }
                WifiP2pManager.WIFI_P2P_STATE_CHANGED_ACTION -> {
                    val p2pState = intent.getIntExtra(WifiP2pManager.EXTRA_WIFI_STATE, -1)
                    if (p2pState == WifiP2pManager.WIFI_P2P_STATE_DISABLED) {
                        appendLog("AVISO: Wi-Fi Direct está desativado no sistema")
                    }
                }
            }
        }
    }

    @SuppressLint("MissingPermission")
    fun startAdvertising(deviceName: String = DEFAULT_DEVICE_NAME) {
        activeDeviceName = deviceName
        logLines.clear()
        acquireLowLatencyWifiLock()

        val manager = appContext.getSystemService(Context.WIFI_P2P_SERVICE) as? WifiP2pManager
        if (manager == null) {
            _state.value = ReceiverState.Error("WifiP2pManager indisponível neste dispositivo")
            return
        }
        p2pManager = manager

        // 1. Envolve o Binder interno IWifiP2pManager com Shizuku (uid=2000)
        val wrapStatus = shizukuService.wrapWifiP2pManager(manager)
        appendLog(wrapStatus)

        // 2. Inicializa canal P2P
        val channel = manager.initialize(appContext, Looper.getMainLooper()) {
            appendLog("Canal P2P desconectado pelo sistema")
        }
        p2pChannel = channel
        registerP2pReceiver()

        // 3. Configura WFD como PRIMARY_SINK (porta 7236)
        val wfdInfo = try {
            shizukuService.buildPrimarySinkWfdInfo().also {
                appendLog("WFD Info criado: $it")
            }
        } catch (e: Exception) {
            appendLog("ERRO ao criar WifiP2pWfdInfo: ${e.javaClass.simpleName}: ${e.message}")
            return
        }

        shizukuService.invokeSetWfdInfo(manager, channel, wfdInfo) { _, detail ->
            appendLog(detail)

            // 4. Define o nome amigável que aparecerá no Win+K
            shizukuService.invokeSetDeviceName(manager, channel, deviceName) { _, nameDetail ->
                appendLog(nameDetail)

                // 5. Inicia discoverPeers para o rádio Wi-Fi Direct transmitir o WFD IE no ar
                try {
                    manager.discoverPeers(channel, object : WifiP2pManager.ActionListener {
                        override fun onSuccess() {
                            appendLog("discoverPeers: SUCESSO (tablet visível para Win+K)")
                        }

                        override fun onFailure(reason: Int) {
                            appendLog("discoverPeers falhou (${shizukuService.reasonName(reason)})")
                        }
                    })
                } catch (e: SecurityException) {
                    appendLog("discoverPeers sem permissão runtime: ${e.message}")
                }
            }
        }
    }

    fun markConnected(sourceHost: String) {
        _state.value = ReceiverState.Connected(sourceHost)
    }

    fun stopAdvertising() {
        val manager = p2pManager
        val channel = p2pChannel
        if (manager != null && channel != null) {
            try {
                manager.stopPeerDiscovery(channel, null)
                manager.removeGroup(channel, null)
            } catch (_: Exception) {}
        }
        unregisterP2pReceiver()
        releaseLowLatencyWifiLock()
        p2pChannel = null
        _state.value = ReceiverState.Idle
    }

    private fun appendLog(line: String) {
        Log.i(TAG, line)
        synchronized(logLines) {
            logLines.add(line)
            if (_state.value !is ReceiverState.Connected) {
                _state.value = ReceiverState.WaitingForWindows(
                    deviceName = activeDeviceName,
                    diagnostic = logLines.joinToString("\n")
                )
            }
        }
    }

    private fun registerP2pReceiver() {
        if (receiverRegistered) return
        val filter = IntentFilter().apply {
            addAction(WifiP2pManager.WIFI_P2P_CONNECTION_CHANGED_ACTION)
            addAction(WifiP2pManager.WIFI_P2P_STATE_CHANGED_ACTION)
        }
        appContext.registerReceiver(p2pReceiver, filter)
        receiverRegistered = true
    }

    private fun unregisterP2pReceiver() {
        if (!receiverRegistered) return
        try {
            appContext.unregisterReceiver(p2pReceiver)
        } catch (_: Exception) {}
        receiverRegistered = false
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
