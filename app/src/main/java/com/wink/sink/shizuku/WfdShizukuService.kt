package com.wink.sink.shizuku

import android.content.Context
import android.content.pm.PackageManager
import android.net.wifi.p2p.WifiP2pManager
import android.os.IBinder
import android.util.Log
import rikka.shizuku.Shizuku
import rikka.shizuku.ShizukuBinderWrapper
import java.lang.reflect.Method

/**
 * Integração real com Shizuku (sem root, uid=2000) para habilitar Wi-Fi Display Sink (Miracast).
 */
class WfdShizukuService {
    companion object {
        const val TAG = "WfdShizukuService"
        const val REQUEST_CODE_SHIZUKU = 1001
        const val WFD_PRIMARY_SINK = 1
        const val WFD_CONTROL_PORT = 7236
        const val WFD_MAX_THROUGHPUT_MBPS = 50
    }

    fun isShizukuAvailable(): Boolean {
        return try {
            Shizuku.pingBinder()
        } catch (_: Exception) {
            false
        }
    }

    fun hasPermission(): Boolean {
        if (!isShizukuAvailable()) return false
        return if (Shizuku.isPreV11()) {
            false
        } else {
            Shizuku.checkSelfPermission() == PackageManager.PERMISSION_GRANTED
        }
    }

    fun requestPermission() {
        if (isShizukuAvailable() && !hasPermission()) {
            Shizuku.requestPermission(REQUEST_CODE_SHIZUKU)
        }
    }

    /**
     * Tenta envolver o Binder interno de IWifiP2pManager com ShizukuBinderWrapper
     * para que chamadas privilegiadas (como setWfdInfo) rodem com identidade shell (uid=2000).
     */
    fun wrapWifiP2pManager(manager: WifiP2pManager): String {
        if (!hasPermission()) {
            return "Shizuku sem permissão — usando WifiP2pManager normal"
        }
        return try {
            val serviceField = manager.javaClass.getDeclaredField("mService").apply {
                isAccessible = true
            }
            val origService = serviceField.get(manager)
                ?: return "mService nulo em WifiP2pManager"

            val origBinder = origService.javaClass.getMethod("asBinder").invoke(origService) as IBinder
            val wrappedBinder = ShizukuBinderWrapper(origBinder)
            val stubClass = Class.forName("android.net.wifi.p2p.IWifiP2pManager\$Stub")
            val wrappedService = stubClass.getMethod("asInterface", IBinder::class.java)
                .invoke(null, wrappedBinder)

            serviceField.set(manager, wrappedService)
            val msg = "IWifiP2pManager envolvido via Shizuku (uid=2000)"
            Log.i(TAG, msg)
            msg
        } catch (e: Exception) {
            val msg = "Aviso ao envolver mService: ${e.javaClass.simpleName}: ${e.message}"
            Log.w(TAG, msg, e)
            msg
        }
    }

    /**
     * Cria uma instância de android.net.wifi.p2p.WifiP2pWfdInfo configurada como PRIMARY_SINK.
     */
    fun buildPrimarySinkWfdInfo(): Any {
        val wfdClass = Class.forName("android.net.wifi.p2p.WifiP2pWfdInfo")
        val instance = wfdClass.getDeclaredConstructor().newInstance()

        wfdClass.getMethod("setEnabled", Boolean::class.javaPrimitiveType).invoke(instance, true)
        wfdClass.getMethod("setDeviceType", Int::class.javaPrimitiveType)
            .invoke(instance, WFD_PRIMARY_SINK)
        wfdClass.getMethod("setControlPort", Int::class.javaPrimitiveType)
            .invoke(instance, WFD_CONTROL_PORT)
        wfdClass.getMethod("setMaxThroughput", Int::class.javaPrimitiveType)
            .invoke(instance, WFD_MAX_THROUGHPUT_MBPS)
        wfdClass.getMethod("setSessionAvailable", Boolean::class.javaPrimitiveType)
            .invoke(instance, true)
        return instance
    }

    /**
     * Invoca o método oculto WifiP2pManager.setWfdInfo(Channel, WifiP2pWfdInfo, ActionListener).
     */
    fun invokeSetWfdInfo(
        manager: WifiP2pManager,
        channel: WifiP2pManager.Channel,
        wfdInfo: Any,
        onResult: (ok: Boolean, detail: String) -> Unit
    ) {
        try {
            val wfdClass = Class.forName("android.net.wifi.p2p.WifiP2pWfdInfo")
            val method: Method = manager.javaClass.getMethod(
                "setWfdInfo",
                WifiP2pManager.Channel::class.java,
                wfdClass,
                WifiP2pManager.ActionListener::class.java
            )
            val listener = object : WifiP2pManager.ActionListener {
                override fun onSuccess() {
                    val msg = "setWfdInfo(PRIMARY_SINK): SUCESSO"
                    Log.i(TAG, msg)
                    onResult(true, msg)
                }

                override fun onFailure(reason: Int) {
                    val msg = "setWfdInfo falhou (reason=${reasonName(reason)})"
                    Log.e(TAG, msg)
                    onResult(false, msg)
                }
            }
            method.invoke(manager, channel, wfdInfo, listener)
        } catch (e: Exception) {
            val cause = e.cause ?: e
            val msg = "setWfdInfo exceção: ${cause.javaClass.simpleName}: ${cause.message}"
            Log.e(TAG, msg, cause)
            onResult(false, msg)
        }
    }

    /**
     * Invoca o método oculto WifiP2pManager.setDeviceName(Channel, String, ActionListener).
     */
    fun invokeSetDeviceName(
        manager: WifiP2pManager,
        channel: WifiP2pManager.Channel,
        deviceName: String,
        onResult: (ok: Boolean, detail: String) -> Unit
    ) {
        try {
            val method = manager.javaClass.getMethod(
                "setDeviceName",
                WifiP2pManager.Channel::class.java,
                String::class.java,
                WifiP2pManager.ActionListener::class.java
            )
            val listener = object : WifiP2pManager.ActionListener {
                override fun onSuccess() {
                    val msg = "setDeviceName('$deviceName'): SUCESSO"
                    Log.i(TAG, msg)
                    onResult(true, msg)
                }

                override fun onFailure(reason: Int) {
                    val msg = "setDeviceName falhou (reason=${reasonName(reason)})"
                    Log.w(TAG, msg)
                    onResult(false, msg)
                }
            }
            method.invoke(manager, channel, deviceName, listener)
        } catch (e: Exception) {
            val cause = e.cause ?: e
            val msg = "setDeviceName exceção: ${cause.javaClass.simpleName}: ${cause.message}"
            Log.w(TAG, msg, cause)
            onResult(false, msg)
        }
    }

    fun reasonName(reason: Int): String = when (reason) {
        WifiP2pManager.P2P_UNSUPPORTED -> "P2P_UNSUPPORTED(1)"
        WifiP2pManager.ERROR -> "ERROR(0)"
        WifiP2pManager.BUSY -> "BUSY(2)"
        else -> "CODE($reason)"
    }
}
