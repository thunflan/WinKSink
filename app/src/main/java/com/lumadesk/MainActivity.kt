package com.lumadesk

import android.os.Bundle
import android.view.KeyEvent
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.OnBackPressedCallback
import androidx.activity.compose.setContent
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import com.lumadesk.input.AndroidKeyToVk
import com.lumadesk.service.LumaSessionController
import com.lumadesk.service.LumaSessionService
import com.lumadesk.ui.ProjectionScreen
import com.lumadesk.ui.StandbyScreen

class MainActivity : ComponentActivity() {

    private var hudExpanded by mutableStateOf(false)

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableImmersiveMode()
        com.lumadesk.i18n.L10n.init(this)
        LumaSessionController.init(this)
        LumaSessionService.start(this)

        onBackPressedDispatcher.addCallback(this, object : OnBackPressedCallback(true) {
            override fun handleOnBackPressed() {
                val st = LumaSessionController.state.value
                if (st.isConnected) {
                    hudExpanded = !hudExpanded
                } else {
                    moveTaskToBack(true)
                }
            }
        })

        setContent {
            val state by LumaSessionController.state.collectAsState()
            val stats by LumaSessionController.stats.collectAsState()

            // Mantém a tela do tablet sempre acesa enquanto estiver conectado ao Windows
            LaunchedEffect(state.isConnected) {
                if (state.isConnected) {
                    window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
                } else {
                    window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
                }
            }

            if (state.isConnected) {
                ProjectionScreen(
                    state = state,
                    stats = stats,
                    hudExpanded = hudExpanded,
                    onHudExpandedChange = { hudExpanded = it },
                    onQualityChange = { LumaSessionController.setQualityIndex(it) },
                    onFpsChange = { LumaSessionController.setTargetFps(it) },
                    onLatencyChange = { LumaSessionController.setLatencyMode(it) },
                    onCodecChange = { LumaSessionController.setCodec(it) },
                    onToggleAudio = { LumaSessionController.toggleAudio() },
                    onFitScreenChange = { LumaSessionController.setFitScreen(it) },
                    onTouchModeChange = { LumaSessionController.setTouchMode(it) },
                    onToggleShortcutBar = { LumaSessionController.toggleShortcutBar() },
                    onToggleAutoTouchKeyboard = { LumaSessionController.toggleAutoTouchKeyboard() },
                    onToggleWindowsKeyboard = { LumaSessionController.toggleWindowsKeyboard() },
                    onMouseMove = { nx, ny -> LumaSessionController.control()?.sendMouseMove(nx, ny) },
                    onMouseRelative = { dx, dy -> LumaSessionController.control()?.sendMouseRelative(dx, dy) },
                    onMouseDown = { btn -> LumaSessionController.control()?.sendMouseDown(btn) },
                    onMouseUp = { btn -> LumaSessionController.control()?.sendMouseUp(btn) },
                    onMouseWheel = { v, h -> LumaSessionController.control()?.sendMouseWheel(v, h) },
                    onTouch = { a, id, x, y -> LumaSessionController.control()?.sendTouch(a, id, x, y) },
                    onPen = { a, x, y, p, tx, ty, f -> LumaSessionController.control()?.sendPen(a, x, y, p, tx, ty, f) },
                    onKeyDown = { vk -> LumaSessionController.control()?.sendKeyDown(vk) },
                    onKeyUp = { vk -> LumaSessionController.control()?.sendKeyUp(vk) },
                    onSurfaceReady = { surface -> LumaSessionController.attachSurface(surface) },
                    onSurfaceDestroyed = { LumaSessionController.detachSurface() },
                    onDisconnect = {
                        hudExpanded = false
                        LumaSessionService.stop(this)
                    }
                )
            } else {
                StandbyScreen(
                    state = state,
                    onStartListening = { LumaSessionService.start(this) },
                    onStopListening = { LumaSessionService.stop(this) },
                    onConnectPc = { pcId -> LumaSessionController.requestConnectToPc(pcId) },
                    onRegeneratePin = { LumaSessionController.regeneratePin() },
                    onClearTrusted = { LumaSessionController.clearTrustedClients() }
                )
            }
        }
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) enableImmersiveMode()
    }

    override fun dispatchKeyEvent(event: KeyEvent): Boolean {
        val state = LumaSessionController.state.value
        if (state.isConnected) {
            // Atalho local Ctrl+Alt+M para abrir/fechar o menu rápido
            if (event.action == KeyEvent.ACTION_DOWN &&
                event.isCtrlPressed && event.isAltPressed &&
                event.keyCode == KeyEvent.KEYCODE_M
            ) {
                hudExpanded = !hudExpanded
                return true
            }

            // Caracteres acentuados / ABNT2 (ex.: ç, ã, é) via KEYEVENTF_UNICODE no Windows
            val unicode = AndroidKeyToVk.extractDirectUnicode(event)
            if (unicode != null) {
                LumaSessionController.control()?.sendUnicode(unicode)
                return true
            }

            // Mapeamento direto de teclas físicas
            val vk = AndroidKeyToVk.toVkCode(event.keyCode)
            if (vk > 0) {
                when (event.action) {
                    KeyEvent.ACTION_DOWN -> {
                        LumaSessionController.control()?.sendKeyDown(vk)
                        return true
                    }
                    KeyEvent.ACTION_UP -> {
                        LumaSessionController.control()?.sendKeyUp(vk)
                        return true
                    }
                }
            }
        }
        return super.dispatchKeyEvent(event)
    }

    private fun enableImmersiveMode() {
        WindowCompat.setDecorFitsSystemWindows(window, false)
        WindowInsetsControllerCompat(window, window.decorView).apply {
            hide(WindowInsetsCompat.Type.systemBars())
            systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
        }
    }

    override fun onPause() {
        // Garante que nenhuma tecla/botão fique preso ao alternar rapidamente de app
        LumaSessionController.control()?.sendReleaseAll()
        super.onPause()
    }
}
