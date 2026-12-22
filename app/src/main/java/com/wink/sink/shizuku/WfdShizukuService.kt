package com.wink.sink.shizuku

import android.content.pm.PackageManager
import android.util.Log
import rikka.shizuku.Shizuku

/**
 * Helper de integração com Shizuku (sem root, uid=2000).
 * Na Fase 0, verifica permissão e prepara a chamada privilegiada de setWfdInfo (PRIMARY_SINK).
 */
class WfdShizukuService {
    companion object {
        const val TAG = "WfdShizukuService"
        const val REQUEST_CODE_SHIZUKU = 1001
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
     * Stub de Fase 0: tenta refletir WifiP2pWfdInfo (PRIMARY_SINK = 1) e registrar diagnóstico.
     * A invocação remota via Shizuku UserService/Binder será plugada aqui após validar no TB390FU.
     */
    fun probeWfdInfoClasses(): String {
        return try {
            val wfdClass = Class.forName("android.net.wifi.p2p.WifiP2pWfdInfo")
            val ctor = wfdClass.getDeclaredConstructor()
            val instance = ctor.newInstance()
            val setEnabled = wfdClass.getMethod("setEnabled", Boolean::class.javaPrimitiveType)
            val setDeviceType = wfdClass.getMethod("setDeviceType", Int::class.javaPrimitiveType)
            val setControlPort = wfdClass.getMethod("setControlPort", Int::class.javaPrimitiveType)
            val setSessionAvailable =
                wfdClass.getMethod("setSessionAvailable", Boolean::class.javaPrimitiveType)

            setEnabled.invoke(instance, true)
            setDeviceType.invoke(instance, 1) // PRIMARY_SINK
            setControlPort.invoke(instance, 7236)
            setSessionAvailable.invoke(instance, true)

            val summary = "WifiP2pWfdInfo disponível: $instance"
            Log.i(TAG, summary)
            summary
        } catch (e: Exception) {
            val msg = "Falha ao refletir WifiP2pWfdInfo: ${e.javaClass.simpleName}: ${e.message}"
            Log.e(TAG, msg, e)
            msg
        }
    }
}
