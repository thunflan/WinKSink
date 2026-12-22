package com.wink.sink.ui

import android.annotation.SuppressLint
import android.view.MotionEvent
import android.view.Surface
import android.view.SurfaceHolder
import android.view.SurfaceView
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import com.wink.sink.stats.StreamStats
import java.util.Locale

data class QualityPreset(
    val label: String,
    val bitrate: String,
    val scalePercent: Int
)

val QUALITY_PRESETS = listOf(
    QualityPreset("Baixa", "6M", 75),
    QualityPreset("Média", "10M", 85),
    QualityPreset("Alta", "14M", 100),
    QualityPreset("Ultra", "20M", 100)
)

/**
 * Tela cheia imersiva com SurfaceView (zero-copy), captura de toque/mouse/touchpad
 * e menu flutuante discreto (botão no canto) com controles de Qualidade, FPS e Latência.
 */
@SuppressLint("ClickableViewAccessibility")
@Composable
fun MirrorScreen(
    stats: StreamStats,
    controlEnabled: Boolean,
    qualityIndex: Int,
    fps: Int,
    latencyMode: Int, // 0=Zero, 1=Equil., 2=Estável
    onToggleControl: () -> Unit,
    onQualityChange: (Int) -> Unit,
    onFpsChange: (Int) -> Unit,
    onLatencyChange: (Int) -> Unit,
    onMouseMove: (Float, Float) -> Unit,
    onMouseDown: (Int) -> Unit,
    onMouseUp: (Int) -> Unit,
    onMouseWheel: (Float) -> Unit,
    onSurfaceReady: (Surface) -> Unit,
    onSurfaceDestroyed: () -> Unit,
    onDisconnect: () -> Unit
) {
    var hudExpanded by remember { mutableStateOf(false) }

    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black)
    ) {
        AndroidView(
            modifier = Modifier.fillMaxSize(),
            factory = { context ->
                SurfaceView(context).apply {
                    isFocusable = true
                    isFocusableInTouchMode = true
                    requestFocus()

                    holder.addCallback(object : SurfaceHolder.Callback {
                        override fun surfaceCreated(holder: SurfaceHolder) {
                            onSurfaceReady(holder.surface)
                        }

                        override fun surfaceChanged(
                            holder: SurfaceHolder,
                            format: Int,
                            width: Int,
                            height: Int
                        ) = Unit

                        override fun surfaceDestroyed(holder: SurfaceHolder) {
                            onSurfaceDestroyed()
                        }
                    })

                    // Captura movimento do mouse/touchpad (capa teclado / Bluetooth) e scroll
                    setOnGenericMotionListener { v, event ->
                        if (!controlEnabled || v.width <= 0 || v.height <= 0) return@setOnGenericMotionListener false
                        when (event.actionMasked) {
                            MotionEvent.ACTION_HOVER_MOVE -> {
                                onMouseMove(event.x / v.width, event.y / v.height)
                                true
                            }
                            MotionEvent.ACTION_SCROLL -> {
                                val vScroll = event.getAxisValue(MotionEvent.AXIS_VSCROLL)
                                if (vScroll != 0f) onMouseWheel(vScroll)
                                true
                            }
                            else -> false
                        }
                    }

                    // Captura toque na tela e cliques de mouse
                    setOnTouchListener { v, event ->
                        if (!controlEnabled || v.width <= 0 || v.height <= 0) return@setOnTouchListener false
                        val nx = event.x / v.width
                        val ny = event.y / v.height
                        val button = when (event.actionButton) {
                            MotionEvent.BUTTON_SECONDARY -> 1
                            MotionEvent.BUTTON_TERTIARY -> 2
                            else -> 0
                        }
                        when (event.actionMasked) {
                            MotionEvent.ACTION_DOWN -> {
                                onMouseMove(nx, ny)
                                onMouseDown(button)
                                true
                            }
                            MotionEvent.ACTION_MOVE -> {
                                onMouseMove(nx, ny)
                                true
                            }
                            MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> {
                                onMouseMove(nx, ny)
                                onMouseUp(button)
                                true
                            }
                            else -> false
                        }
                    }
                }
            }
        )

        // Pill compacto no canto superior direito (não atrapalha cliques no Windows)
        Box(
            modifier = Modifier
                .align(Alignment.TopEnd)
                .padding(12.dp)
                .background(Color(0x9911161D), RoundedCornerShape(20.dp))
                .clickable { hudExpanded = !hudExpanded }
                .padding(horizontal = 12.dp, vertical = 6.dp)
        ) {
            Text(
                text = "${stats.fps} FPS • ${String.format(Locale.US, "%.1f", stats.decodeLatencyMs)} ms ⚙",
                color = Color.White,
                fontSize = 11.sp,
                fontWeight = FontWeight.Medium
            )
        }

        // Painel retrátil estilo spacedesk: Qualidade, FPS, Latência e Controles
        AnimatedVisibility(
            visible = hudExpanded,
            modifier = Modifier
                .align(Alignment.TopCenter)
                .padding(top = 14.dp)
        ) {
            Column(
                modifier = Modifier
                    .background(Color(0xE6141922), RoundedCornerShape(16.dp))
                    .padding(horizontal = 16.dp, vertical = 10.dp),
                verticalArrangement = Arrangement.spacedBy(4.dp)
            ) {
                Row(
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text(
                        text = "${stats.resolution} • ${String.format(Locale.US, "%.1f", stats.bitrateMbps)} Mbps",
                        color = Color(0xFF9AA4B2),
                        fontSize = 11.sp
                    )
                    TextButton(onClick = onToggleControl) {
                        Text(
                            text = if (controlEnabled) "Mouse/Teclado: ON" else "Mouse/Teclado: OFF",
                            color = if (controlEnabled) Color(0xFF3FB950) else Color(0xFFE3B341),
                            fontSize = 11.sp
                        )
                    }
                    TextButton(onClick = onDisconnect) {
                        Text(
                            text = "Desconectar",
                            color = Color(0xFFFF7B72),
                            fontSize = 11.sp,
                            fontWeight = FontWeight.SemiBold
                        )
                    }
                }

                // Qualidade
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text("Qualidade:", color = Color(0xFF9AA4B2), fontSize = 11.sp, modifier = Modifier.padding(end = 6.dp))
                    QUALITY_PRESETS.forEachIndexed { idx, preset ->
                        ChipButton(
                            label = preset.label,
                            selected = idx == qualityIndex,
                            onClick = { onQualityChange(idx) }
                        )
                    }
                }

                // FPS
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text("FPS:", color = Color(0xFF9AA4B2), fontSize = 11.sp, modifier = Modifier.padding(end = 6.dp))
                    listOf(30, 60, 90, 120).forEach { targetFps ->
                        ChipButton(
                            label = "$targetFps",
                            selected = fps == targetFps,
                            onClick = { onFpsChange(targetFps) }
                        )
                    }
                }

                // Latência
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text("Latência:", color = Color(0xFF9AA4B2), fontSize = 11.sp, modifier = Modifier.padding(end = 6.dp))
                    listOf(
                        0 to "Zero (Direto)",
                        1 to "Equilibrado",
                        2 to "Estável"
                    ).forEach { (mode, label) ->
                        ChipButton(
                            label = label,
                            selected = latencyMode == mode,
                            onClick = { onLatencyChange(mode) }
                        )
                    }
                }
            }
        }
    }
}

@Composable
private fun ChipButton(label: String, selected: Boolean, onClick: () -> Unit) {
    TextButton(
        onClick = onClick,
        colors = ButtonDefaults.textButtonColors(
            containerColor = if (selected) Color(0xFF2F81F7) else Color.Transparent,
            contentColor = if (selected) Color.White else Color(0xFF9AA4B2)
        ),
        shape = RoundedCornerShape(10.dp)
    ) {
        Text(text = label, fontSize = 11.sp, fontWeight = if (selected) FontWeight.Bold else FontWeight.Normal)
    }
}
