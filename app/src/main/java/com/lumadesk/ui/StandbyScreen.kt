package com.lumadesk.ui

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Cast
import androidx.compose.material.icons.rounded.Pause
import androidx.compose.material.icons.rounded.PlayArrow
import androidx.compose.material.icons.rounded.Usb
import androidx.compose.material.icons.rounded.Wifi
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.lumadesk.network.NetworkEndpoint
import com.lumadesk.network.TransportKind
import com.lumadesk.protocol.LumaFrameProtocol
import com.lumadesk.service.LumaSessionState
import kotlinx.coroutines.delay
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

@Composable
fun StandbyScreen(
    state: LumaSessionState,
    onStartListening: () -> Unit,
    onStopListening: () -> Unit
) {
    var clockText by remember { mutableStateOf(formatTime()) }
    LaunchedEffect(Unit) {
        while (true) {
            clockText = formatTime()
            delay(15_000)
        }
    }

    val usbEndpoint = state.endpoints.firstOrNull { it.kind == TransportKind.USB_TETHER }
    val displayEndpoints = state.endpoints.take(3)

    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(ObsidianColors.BgCanvas)
            .background(
                Brush.radialGradient(
                    colors = listOf(
                        ObsidianColors.Accent.copy(alpha = 0.08f),
                        Color.Transparent
                    ),
                    radius = 900f
                )
            )
            .padding(horizontal = 36.dp, vertical = 24.dp)
    ) {
        // Barra superior minimalista
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .align(Alignment.TopCenter),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Box(
                    modifier = Modifier
                        .size(28.dp)
                        .clip(RoundedCornerShape(8.dp))
                        .background(ObsidianColors.AccentSoft)
                        .border(1.dp, ObsidianColors.Accent.copy(alpha = 0.4f), RoundedCornerShape(8.dp)),
                    contentAlignment = Alignment.Center
                ) {
                    Icon(
                        imageVector = Icons.Rounded.Cast,
                        contentDescription = null,
                        tint = ObsidianColors.Accent,
                        modifier = Modifier.size(16.dp)
                    )
                }
                Spacer(Modifier.width(10.dp))
                Text(
                    text = "LumaDesk",
                    color = ObsidianColors.TextPrimary,
                    fontSize = 18.sp,
                    fontWeight = FontWeight.SemiBold,
                    letterSpacing = (-0.3).sp
                )
                Spacer(Modifier.width(8.dp))
                Box(
                    modifier = Modifier
                        .clip(RoundedCornerShape(999.dp))
                        .background(ObsidianColors.BgElevated)
                        .border(1.dp, ObsidianColors.BorderSubtle, RoundedCornerShape(999.dp))
                        .padding(horizontal = 8.dp, vertical = 3.dp)
                ) {
                    Text(
                        text = "v1.0 • Zero-ADM",
                        color = ObsidianColors.TextMuted,
                        fontSize = 10.sp,
                        fontWeight = FontWeight.Medium
                    )
                }
                Spacer(Modifier.width(8.dp))
                StatusPill(
                    text = if (state.isListening) "Pronto" else "Pausado",
                    active = state.isListening
                )
            }

            Text(
                text = clockText,
                color = ObsidianColors.TextMuted,
                fontSize = 14.sp,
                fontFamily = FontFamily.Monospace
            )
        }

        // Card central minimalista (baixo consumo)
        Column(
            modifier = Modifier
                .align(Alignment.Center)
                .widthIn(max = 520.dp)
                .fillMaxWidth(),
            horizontalAlignment = Alignment.CenterHorizontally
        ) {
            Surface(
                modifier = Modifier.fillMaxWidth(),
                shape = RoundedCornerShape(20.dp),
                color = ObsidianColors.BgSurface,
                border = BorderStroke(1.dp, ObsidianColors.BorderSubtle)
            ) {
                Column(modifier = Modifier.fillMaxWidth()) {
                    Box(
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(2.dp)
                            .background(
                                Brush.horizontalGradient(
                                    colors = listOf(
                                        Color.Transparent,
                                        ObsidianColors.Accent.copy(alpha = 0.75f),
                                        Color.Transparent
                                    )
                                )
                            )
                    )
                    Column(
                        modifier = Modifier
                            .fillMaxWidth()
                            .padding(horizontal = 28.dp, vertical = 26.dp),
                        horizontalAlignment = Alignment.CenterHorizontally
                    ) {
                    Text(
                        text = if (state.isListening) "Aguardando LumaDesk no Windows" else "Receptor pausado",
                        color = ObsidianColors.TextPrimary,
                        fontSize = 20.sp,
                        fontWeight = FontWeight.SemiBold,
                        letterSpacing = (-0.4).sp
                    )
                    Spacer(Modifier.height(6.dp))
                    Text(
                        text = when {
                            state.statusMessage.contains("Erro", ignoreCase = true) ||
                                state.statusMessage.contains("ocupada", ignoreCase = true) -> state.statusMessage
                            usbEndpoint != null -> "Cabo USB-C detectado • prioridade automática"
                            else -> "Descoberta automática via USB-C ou Wi-Fi"
                        },
                        color = when {
                            state.statusMessage.contains("Erro", ignoreCase = true) ||
                                state.statusMessage.contains("ocupada", ignoreCase = true) -> ObsidianColors.Danger
                            usbEndpoint != null -> ObsidianColors.Accent
                            else -> ObsidianColors.TextSecondary
                        },
                        fontSize = 13.sp
                    )

                    Spacer(Modifier.height(22.dp))

                    if (displayEndpoints.isEmpty()) {
                        Box(
                            modifier = Modifier
                                .fillMaxWidth()
                                .clip(RoundedCornerShape(12.dp))
                                .background(ObsidianColors.BgElevated)
                                .border(1.dp, ObsidianColors.BorderSubtle, RoundedCornerShape(12.dp))
                                .padding(horizontal = 16.dp, vertical = 14.dp),
                            contentAlignment = Alignment.Center
                        ) {
                            Text(
                                text = "Nenhuma rede ativa detectada",
                                color = ObsidianColors.TextMuted,
                                fontSize = 13.sp
                            )
                        }
                    } else {
                        Column(
                            modifier = Modifier.fillMaxWidth(),
                            verticalArrangement = Arrangement.spacedBy(8.dp)
                        ) {
                            displayEndpoints.forEach { ep ->
                                EndpointRow(endpoint = ep, highlighted = ep.kind == TransportKind.USB_TETHER)
                            }
                        }
                    }

                    Spacer(Modifier.height(22.dp))

                    var showDiag by remember { mutableStateOf(false) }
                    val diagLines by com.lumadesk.stats.DiagLog.lines.collectAsState()
                    val ctx = androidx.compose.ui.platform.LocalContext.current

                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(10.dp, Alignment.CenterHorizontally),
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        if (!state.isListening) {
                            Button(
                                onClick = onStartListening,
                                shape = RoundedCornerShape(12.dp),
                                colors = ButtonDefaults.buttonColors(
                                    containerColor = ObsidianColors.Accent,
                                    contentColor = ObsidianColors.BgCanvas
                                ),
                                contentPadding = PaddingValues(horizontal = 24.dp, vertical = 11.dp)
                            ) {
                                Icon(Icons.Rounded.PlayArrow, contentDescription = null, modifier = Modifier.size(18.dp))
                                Spacer(Modifier.width(6.dp))
                                Text("Ativar receptor", fontSize = 14.sp, fontWeight = FontWeight.SemiBold)
                            }
                        } else {
                            Button(
                                onClick = onStopListening,
                                shape = RoundedCornerShape(12.dp),
                                colors = ButtonDefaults.buttonColors(
                                    containerColor = ObsidianColors.BgElevated,
                                    contentColor = ObsidianColors.TextSecondary
                                ),
                                border = BorderStroke(1.dp, ObsidianColors.BorderSubtle),
                                contentPadding = PaddingValues(horizontal = 20.dp, vertical = 10.dp)
                            ) {
                                Icon(Icons.Rounded.Pause, contentDescription = null, modifier = Modifier.size(16.dp))
                                Spacer(Modifier.width(6.dp))
                                Text("Pausar", fontSize = 13.sp, fontWeight = FontWeight.Medium)
                            }
                        }

                        Button(
                            onClick = { showDiag = !showDiag },
                            shape = RoundedCornerShape(12.dp),
                            colors = ButtonDefaults.buttonColors(
                                containerColor = ObsidianColors.BgElevated,
                                contentColor = ObsidianColors.Accent
                            ),
                            border = BorderStroke(1.dp, ObsidianColors.BorderSubtle),
                            contentPadding = PaddingValues(horizontal = 16.dp, vertical = 10.dp)
                        ) {
                            Text(if (showDiag) "Ocultar log" else "Diagnóstico", fontSize = 13.sp, fontWeight = FontWeight.Medium)
                        }
                    }

                    if (showDiag) {
                        Spacer(Modifier.height(12.dp))
                        Column(
                            modifier = Modifier
                                .fillMaxWidth()
                                .clip(RoundedCornerShape(10.dp))
                                .background(ObsidianColors.BgCanvas)
                                .border(1.dp, ObsidianColors.BorderSubtle, RoundedCornerShape(10.dp))
                                .padding(10.dp),
                            verticalArrangement = Arrangement.spacedBy(6.dp)
                        ) {
                            Text(
                                text = if (diagLines.isEmpty()) "Sem eventos registrados ainda." else diagLines.takeLast(8).joinToString("\n"),
                                color = ObsidianColors.TextSecondary,
                                fontSize = 10.sp,
                                fontFamily = FontFamily.Monospace
                            )
                            Button(
                                onClick = {
                                    try {
                                        val cm = ctx.getSystemService(android.content.Context.CLIPBOARD_SERVICE) as android.content.ClipboardManager
                                        cm.setPrimaryClip(android.content.ClipData.newPlainText("LumaDesk Diag", com.lumadesk.stats.DiagLog.exportReport()))
                                        android.widget.Toast.makeText(ctx, "Log copiado!", android.widget.Toast.LENGTH_SHORT).show()
                                    } catch (_: Exception) {}
                                },
                                shape = RoundedCornerShape(8.dp),
                                colors = ButtonDefaults.buttonColors(
                                    containerColor = ObsidianColors.BgElevated,
                                    contentColor = ObsidianColors.Accent
                                ),
                                contentPadding = PaddingValues(horizontal = 12.dp, vertical = 4.dp)
                            ) {
                                Text("Copiar log", fontSize = 11.sp)
                            }
                        }
                    }
                }
                }
            }
        }

        // Dica única discreta no rodapé
        Text(
            text = "Cabo USB-C sem ADB: ative Ancoragem USB nas configurações do tablet • HEVC: ${if (state.hevcSupported) "disponível" else "H.264"}",
            color = ObsidianColors.TextMuted,
            fontSize = 12.sp,
            modifier = Modifier.align(Alignment.BottomCenter)
        )
    }
}

@Composable
private fun StatusPill(text: String, active: Boolean) {
    val dotColor = if (active) ObsidianColors.Success else ObsidianColors.Warning
    val bgColor = if (active) ObsidianColors.SuccessSoft else ObsidianColors.BgElevated
    Row(
        modifier = Modifier
            .clip(RoundedCornerShape(999.dp))
            .background(bgColor)
            .padding(horizontal = 10.dp, vertical = 4.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Box(
            modifier = Modifier
                .size(6.dp)
                .clip(CircleShape)
                .background(dotColor)
        )
        Spacer(Modifier.width(6.dp))
        Text(
            text = text,
            color = dotColor,
            fontSize = 11.sp,
            fontWeight = FontWeight.Medium
        )
    }
}

@Composable
private fun EndpointRow(endpoint: NetworkEndpoint, highlighted: Boolean) {
    val accent = if (highlighted) ObsidianColors.Accent else ObsidianColors.TextSecondary
    val border = if (highlighted) ObsidianColors.Accent.copy(alpha = 0.45f) else ObsidianColors.BorderSubtle
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(12.dp))
            .background(ObsidianColors.BgElevated)
            .border(1.dp, border, RoundedCornerShape(12.dp))
            .padding(horizontal = 14.dp, vertical = 11.dp),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Icon(
                imageVector = if (endpoint.kind == TransportKind.USB_TETHER) Icons.Rounded.Usb else Icons.Rounded.Wifi,
                contentDescription = null,
                tint = accent,
                modifier = Modifier.size(16.dp)
            )
            Spacer(Modifier.width(8.dp))
            Text(
                text = endpoint.kind.label,
                color = if (highlighted) ObsidianColors.Accent else ObsidianColors.TextPrimary,
                fontSize = 13.sp,
                fontWeight = FontWeight.Medium
            )
        }
        Column(horizontalAlignment = Alignment.End) {
            Text(
                text = endpoint.ip,
                color = ObsidianColors.TextPrimary,
                fontSize = 15.sp,
                fontWeight = FontWeight.SemiBold,
                fontFamily = FontFamily.Monospace
            )
            Text(
                text = "Porta ${LumaFrameProtocol.DEFAULT_MEDIA_PORT}",
                color = ObsidianColors.TextMuted,
                fontSize = 10.sp,
                fontFamily = FontFamily.Monospace
            )
        }
    }
}

private fun formatTime(): String =
    SimpleDateFormat("HH:mm", Locale.getDefault()).format(Date())
