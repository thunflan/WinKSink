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
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import com.lumadesk.network.NetworkEndpoint
import com.lumadesk.network.TransportKind
import com.lumadesk.protocol.LumaFrameProtocol
import com.lumadesk.service.DiscoveredPc
import com.lumadesk.service.LumaSessionState
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

@Composable
fun StandbyScreen(
    state: LumaSessionState,
    onStartListening: () -> Unit,
    onStopListening: () -> Unit,
    onConnectPc: (String) -> Unit = {},
    onRegeneratePin: () -> Unit = {},
    onClearTrusted: () -> Unit = {}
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
    val formattedPin = if (state.pairingPin.length == 6) {
        "${state.pairingPin.substring(0, 3)} ${state.pairingPin.substring(3, 6)}"
    } else {
        state.pairingPin.ifEmpty { "------" }
    }

    val screenCtx = androidx.compose.ui.platform.LocalContext.current
    val lang by com.lumadesk.i18n.L10n.resolvedLang.collectAsState()
    val selectedLangCode by com.lumadesk.i18n.L10n.selectedCode.collectAsState()
    val langShort = com.lumadesk.i18n.L10n.options.firstOrNull { it.code == selectedLangCode }?.shortLabel ?: "AUTO"
    val updateScope = androidx.compose.runtime.rememberCoroutineScope()
    var availableUpdate by remember { mutableStateOf<com.lumadesk.update.AndroidUpdateInfo?>(null) }
    var updatingProgress by remember { mutableStateOf<Int?>(null) }
    var updateError by remember { mutableStateOf<String?>(null) }

    LaunchedEffect(Unit) {
        availableUpdate = com.lumadesk.update.AppUpdater.checkForUpdate(screenCtx)
    }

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
                        text = "v${com.lumadesk.update.AppUpdater.getCurrentVersion(screenCtx)} • Zero-Admin",
                        color = ObsidianColors.TextMuted,
                        fontSize = 10.sp,
                        fontWeight = FontWeight.Medium
                    )
                }
                Spacer(Modifier.width(8.dp))
                StatusPill(
                    text = if (state.isListening) com.lumadesk.i18n.L10n.t("ready", lang) else com.lumadesk.i18n.L10n.t("paused", lang),
                    active = state.isListening
                )
            }

            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                Surface(
                    onClick = { com.lumadesk.i18n.L10n.cycleLanguage(screenCtx) },
                    shape = RoundedCornerShape(999.dp),
                    color = ObsidianColors.BgElevated,
                    border = BorderStroke(1.dp, ObsidianColors.BorderSubtle)
                ) {
                    Text(
                        text = "🌐 $langShort",
                        color = ObsidianColors.TextSecondary,
                        fontSize = 11.sp,
                        fontWeight = FontWeight.Medium,
                        modifier = Modifier.padding(horizontal = 10.dp, vertical = 4.dp)
                    )
                }
                Text(
                    text = clockText,
                    color = ObsidianColors.TextMuted,
                    fontSize = 14.sp,
                    fontFamily = FontFamily.Monospace
                )
            }
        }

        // Card central minimalista (baixo consumo)
        Column(
            modifier = Modifier
                .align(Alignment.Center)
                .widthIn(max = 560.dp)
                .fillMaxWidth()
                .verticalScroll(rememberScrollState())
                .padding(vertical = 38.dp),
            horizontalAlignment = Alignment.CenterHorizontally
        ) {
            // Banner de atualização disponível via GitHub Releases
            val upd = availableUpdate
            if (upd != null) {
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(bottom = 12.dp)
                        .clip(RoundedCornerShape(14.dp))
                        .background(ObsidianColors.AccentSoft)
                        .border(1.dp, ObsidianColors.Accent.copy(alpha = 0.55f), RoundedCornerShape(14.dp))
                        .padding(horizontal = 16.dp, vertical = 10.dp),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Column(modifier = Modifier.weight(1f)) {
                        Text(
                            text = "${com.lumadesk.i18n.L10n.t("update_avail", lang)} (v${upd.latestVersion})",
                            color = ObsidianColors.Accent,
                            fontSize = 13.sp,
                            fontWeight = FontWeight.SemiBold
                        )
                        Text(
                            text = updateError ?: "v${upd.currentVersion} → v${upd.latestVersion}",
                            color = if (updateError != null) ObsidianColors.Danger else ObsidianColors.TextSecondary,
                            fontSize = 11.sp
                        )
                    }
                    Spacer(Modifier.width(10.dp))
                    Button(
                        onClick = {
                            if (updatingProgress == null) {
                                updateError = null
                                updatingProgress = 0
                                updateScope.launch {
                                    val ok = com.lumadesk.update.AppUpdater.downloadAndInstall(screenCtx, upd) { pct ->
                                        updatingProgress = pct
                                    }
                                    updatingProgress = null
                                    if (!ok) {
                                        updateError = "Download failed. Try again."
                                    }
                                }
                            }
                        },
                        enabled = updatingProgress == null,
                        shape = RoundedCornerShape(10.dp),
                        colors = ButtonDefaults.buttonColors(
                            containerColor = ObsidianColors.Accent,
                            contentColor = ObsidianColors.BgCanvas
                        ),
                        contentPadding = PaddingValues(horizontal = 14.dp, vertical = 6.dp)
                    ) {
                        Text(
                            text = updatingProgress?.let { "${com.lumadesk.i18n.L10n.t("downloading", lang)} $it%" }
                                ?: com.lumadesk.i18n.L10n.t("update_btn", lang),
                            fontSize = 12.sp,
                            fontWeight = FontWeight.SemiBold
                        )
                    }
                }
            }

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
                            .padding(horizontal = 28.dp, vertical = 22.dp),
                        horizontalAlignment = Alignment.CenterHorizontally
                    ) {
                    Text(
                        text = if (state.isListening) com.lumadesk.i18n.L10n.t("waiting_pc", lang) else com.lumadesk.i18n.L10n.t("receiver_paused", lang),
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
                            state.pendingConnectPcId.isNotEmpty() -> state.statusMessage
                            usbEndpoint != null -> com.lumadesk.i18n.L10n.t("usb_priority", lang)
                            else -> com.lumadesk.i18n.L10n.t("auto_disc_sub", lang)
                        },
                        color = when {
                            state.statusMessage.contains("Erro", ignoreCase = true) ||
                                state.statusMessage.contains("ocupada", ignoreCase = true) -> ObsidianColors.Danger
                            usbEndpoint != null || state.pendingConnectPcId.isNotEmpty() -> ObsidianColors.Accent
                            else -> ObsidianColors.TextSecondary
                        },
                        fontSize = 13.sp
                    )

                    Spacer(Modifier.height(16.dp))

                    // Bloco de segurança: PIN de 6 dígitos (usado apenas na 1ª conexão)
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clip(RoundedCornerShape(14.dp))
                            .background(ObsidianColors.BgElevated)
                            .border(1.dp, ObsidianColors.Accent.copy(alpha = 0.35f), RoundedCornerShape(14.dp))
                            .padding(horizontal = 16.dp, vertical = 12.dp),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Column {
                            Text(
                                text = com.lumadesk.i18n.L10n.t("pin_header", lang),
                                color = ObsidianColors.TextMuted,
                                fontSize = 10.sp,
                                fontWeight = FontWeight.SemiBold,
                                letterSpacing = 0.6.sp
                            )
                            Spacer(Modifier.height(2.dp))
                            Text(
                                text = formattedPin,
                                color = ObsidianColors.Accent,
                                fontSize = 24.sp,
                                fontWeight = FontWeight.Bold,
                                fontFamily = FontFamily.Monospace,
                                letterSpacing = 2.sp
                            )
                        }
                        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            Button(
                                onClick = onRegeneratePin,
                                shape = RoundedCornerShape(10.dp),
                                colors = ButtonDefaults.buttonColors(
                                    containerColor = ObsidianColors.BgSurface,
                                    contentColor = ObsidianColors.TextSecondary
                                ),
                                border = BorderStroke(1.dp, ObsidianColors.BorderSubtle),
                                contentPadding = PaddingValues(horizontal = 12.dp, vertical = 6.dp)
                            ) {
                                Text(com.lumadesk.i18n.L10n.t("new_pin", lang), fontSize = 11.5.sp)
                            }
                            if (state.trustedCount > 0) {
                                Button(
                                    onClick = onClearTrusted,
                                    shape = RoundedCornerShape(10.dp),
                                    colors = ButtonDefaults.buttonColors(
                                        containerColor = ObsidianColors.DangerSoft,
                                        contentColor = ObsidianColors.Danger
                                    ),
                                    contentPadding = PaddingValues(horizontal = 12.dp, vertical = 6.dp)
                                ) {
                                    Text("${com.lumadesk.i18n.L10n.t("forget", lang)} (${state.trustedCount})", fontSize = 11.5.sp)
                                }
                            }
                        }
                    }

                    // PCs encontrados na rede rodando LumaDesk (conectar direto pelo tablet!)
                    if (state.discoveredPcs.isNotEmpty()) {
                        Spacer(Modifier.height(14.dp))
                        Column(
                            modifier = Modifier.fillMaxWidth(),
                            verticalArrangement = Arrangement.spacedBy(8.dp)
                        ) {
                            Text(
                                text = com.lumadesk.i18n.L10n.t("pcs_on_net", lang),
                                color = ObsidianColors.TextMuted,
                                fontSize = 10.5.sp,
                                fontWeight = FontWeight.SemiBold,
                                letterSpacing = 0.6.sp
                            )
                            state.discoveredPcs.forEach { pc ->
                                DiscoveredPcRow(
                                    pc = pc,
                                    connecting = state.pendingConnectPcId == pc.pcId,
                                    lang = lang,
                                    onConnect = { onConnectPc(pc.pcId) }
                                )
                            }
                        }
                    }

                    Spacer(Modifier.height(16.dp))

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
                                text = com.lumadesk.i18n.L10n.t("no_network", lang),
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

                    Spacer(Modifier.height(18.dp))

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
                                Text(com.lumadesk.i18n.L10n.t("start_receiver", lang), fontSize = 14.sp, fontWeight = FontWeight.SemiBold)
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
                                Text(com.lumadesk.i18n.L10n.t("pause", lang), fontSize = 13.sp, fontWeight = FontWeight.Medium)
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
                            Text(
                                if (showDiag) com.lumadesk.i18n.L10n.t("hide_log", lang) else com.lumadesk.i18n.L10n.t("diag", lang),
                                fontSize = 13.sp,
                                fontWeight = FontWeight.Medium
                            )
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
                                text = if (diagLines.isEmpty()) "—" else diagLines.takeLast(8).joinToString("\n"),
                                color = ObsidianColors.TextSecondary,
                                fontSize = 10.sp,
                                fontFamily = FontFamily.Monospace
                            )
                            Button(
                                onClick = {
                                    try {
                                        val cm = ctx.getSystemService(android.content.Context.CLIPBOARD_SERVICE) as android.content.ClipboardManager
                                        cm.setPrimaryClip(android.content.ClipData.newPlainText("LumaDesk Diag", com.lumadesk.stats.DiagLog.exportReport()))
                                        android.widget.Toast.makeText(ctx, "OK", android.widget.Toast.LENGTH_SHORT).show()
                                    } catch (_: Exception) {}
                                },
                                shape = RoundedCornerShape(8.dp),
                                colors = ButtonDefaults.buttonColors(
                                    containerColor = ObsidianColors.BgElevated,
                                    contentColor = ObsidianColors.Accent
                                ),
                                contentPadding = PaddingValues(horizontal = 12.dp, vertical = 4.dp)
                            ) {
                                Text(com.lumadesk.i18n.L10n.t("copy_log", lang), fontSize = 11.sp)
                            }
                        }
                    }
                }
                }
            }
        }

        // Dica única discreta no rodapé
        Text(
            text = "USB-C / Wi-Fi • Port ${LumaFrameProtocol.DEFAULT_MEDIA_PORT} • HEVC: ${if (state.hevcSupported) "ON" else "H.264"}",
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
                text = ":${LumaFrameProtocol.DEFAULT_MEDIA_PORT}",
                color = ObsidianColors.TextMuted,
                fontSize = 10.sp,
                fontFamily = FontFamily.Monospace
            )
        }
    }
}

@Composable
private fun DiscoveredPcRow(
    pc: DiscoveredPc,
    connecting: Boolean,
    lang: String,
    onConnect: () -> Unit
) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(12.dp))
            .background(if (pc.isTrusted) ObsidianColors.AccentSoft else ObsidianColors.BgElevated)
            .border(
                1.dp,
                if (pc.isTrusted) ObsidianColors.Accent.copy(alpha = 0.45f) else ObsidianColors.BorderSubtle,
                RoundedCornerShape(12.dp)
            )
            .padding(horizontal = 14.dp, vertical = 10.dp),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically
    ) {
        Column(modifier = Modifier.weight(1f)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(
                    text = pc.pcName,
                    color = ObsidianColors.TextPrimary,
                    fontSize = 14.sp,
                    fontWeight = FontWeight.SemiBold
                )
                Spacer(Modifier.width(8.dp))
                Box(
                    modifier = Modifier
                        .clip(RoundedCornerShape(999.dp))
                        .background(if (pc.isTrusted) ObsidianColors.SuccessSoft else ObsidianColors.BgSurface)
                        .padding(horizontal = 7.dp, vertical = 2.dp)
                ) {
                    Text(
                        text = if (pc.isTrusted) com.lumadesk.i18n.L10n.t("paired", lang) else com.lumadesk.i18n.L10n.t("new_dev", lang),
                        color = if (pc.isTrusted) ObsidianColors.Success else ObsidianColors.TextMuted,
                        fontSize = 10.sp,
                        fontWeight = FontWeight.Medium
                    )
                }
            }
            Text(
                text = pc.ip,
                color = ObsidianColors.TextMuted,
                fontSize = 11.5.sp,
                fontFamily = FontFamily.Monospace
            )
        }
        Spacer(Modifier.width(10.dp))
        Button(
            onClick = onConnect,
            enabled = !connecting,
            shape = RoundedCornerShape(10.dp),
            colors = ButtonDefaults.buttonColors(
                containerColor = ObsidianColors.Accent,
                contentColor = ObsidianColors.BgCanvas
            ),
            contentPadding = PaddingValues(horizontal = 14.dp, vertical = 6.dp)
        ) {
            Text(
                text = if (connecting) com.lumadesk.i18n.L10n.t("connecting", lang) else com.lumadesk.i18n.L10n.t("connect", lang),
                fontSize = 12.sp,
                fontWeight = FontWeight.SemiBold
            )
        }
    }
}

private fun formatTime(): String =
    SimpleDateFormat("HH:mm", Locale.getDefault()).format(Date())
