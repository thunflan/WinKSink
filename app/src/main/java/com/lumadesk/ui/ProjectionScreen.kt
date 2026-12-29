package com.lumadesk.ui

import android.annotation.SuppressLint
import android.content.Context
import android.view.MotionEvent
import android.view.Surface
import android.view.SurfaceHolder
import android.view.SurfaceView
import android.view.ViewGroup
import android.view.inputmethod.InputMethodManager
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.VolumeOff
import androidx.compose.material.icons.automirrored.rounded.VolumeUp
import androidx.compose.material.icons.rounded.AspectRatio
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.FitScreen
import androidx.compose.material.icons.rounded.Keyboard
import androidx.compose.material.icons.rounded.PowerSettingsNew
import androidx.compose.material.icons.rounded.TouchApp
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import com.lumadesk.input.AndroidKeyToVk
import com.lumadesk.input.StylusHelper
import com.lumadesk.protocol.ViewportMapper
import com.lumadesk.service.LumaSessionState
import com.lumadesk.service.QUALITY_PRESETS
import com.lumadesk.service.TouchMode
import com.lumadesk.stats.StreamStats
import kotlinx.coroutines.delay
import java.util.Locale
import kotlin.math.hypot

/**
 * Tela de projeção 100% limpa em Dark Obsidian:
 * - SurfaceView dimensionado com proporção exata (letterbox) ou preenchimento total.
 * - Pílula de status some automaticamente após 3 segundos.
 * - Alça discreta na borda direita (centralizada verticalmente, sem bloquear o 'X' do Windows).
 * - Multi-touch Windows, Trackpad, Mouse/Touchpad Lenovo e Caneta Stylus (Windows Ink).
 */
@SuppressLint("ClickableViewAccessibility")
@Composable
fun ProjectionScreen(
    state: LumaSessionState,
    stats: StreamStats,
    hudExpanded: Boolean,
    onHudExpandedChange: (Boolean) -> Unit,
    onQualityChange: (Int) -> Unit,
    onFpsChange: (Int) -> Unit,
    onLatencyChange: (Int) -> Unit,
    onCodecChange: (String) -> Unit,
    onToggleAudio: () -> Unit,
    onFitScreenChange: (Boolean) -> Unit,
    onTouchModeChange: (TouchMode) -> Unit,
    onToggleShortcutBar: () -> Unit,
    onToggleAutoTouchKeyboard: () -> Unit,
    onToggleWindowsKeyboard: () -> Unit,
    onMouseMove: (Float, Float) -> Unit,
    onMouseRelative: (Float, Float) -> Unit,
    onMouseDown: (Int) -> Unit,
    onMouseUp: (Int) -> Unit,
    onMouseWheel: (Float, Float) -> Unit,
    onTouch: (Char, Int, Float, Float) -> Unit,
    onPen: (Char, Float, Float, Float, Int, Int, Int) -> Unit,
    onKeyDown: (Int) -> Unit,
    onKeyUp: (Int) -> Unit,
    onSurfaceReady: (Surface) -> Unit,
    onSurfaceDestroyed: () -> Unit,
    onDisconnect: () -> Unit
) {
    val context = LocalContext.current
    val density = LocalDensity.current
    var showConnectBanner by remember { mutableStateOf(true) }

    val touchModeRef = rememberUpdatedState(state.touchMode)
    val videoWRef = rememberUpdatedState(stats.width)
    val videoHRef = rememberUpdatedState(stats.height)

    // Pílula de conexão aparece por 3s e desaparece completamente
    LaunchedEffect(state.connectedHost) {
        showConnectBanner = true
        delay(3_000)
        showConnectBanner = false
    }

    // Estado interno do modo trackpad e rejeição de palma
    val inputState = remember { ProjectionInputState() }

    BoxWithConstraints(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black)
    ) {
        val containerWPx = with(density) { maxWidth.roundToPx() }
        val containerHPx = with(density) { maxHeight.roundToPx() }
        val vp = ViewportMapper.computeViewport(
            containerW = containerWPx,
            containerH = containerHPx,
            videoW = stats.width,
            videoH = stats.height,
            fillScreen = state.fitScreen
        )
        val vpWDp = with(density) { vp.widthPx.toDp() }
        val vpHDp = with(density) { vp.heightPx.toDp() }

        // Superfície de vídeo exatamente na área útil
        Box(
            modifier = Modifier
                .size(width = vpWDp, height = vpHDp)
                .align(Alignment.Center)
        ) {
            AndroidView(
                modifier = Modifier.fillMaxSize(),
                factory = { ctx ->
                    SurfaceView(ctx).apply {
                        layoutParams = ViewGroup.LayoutParams(
                            ViewGroup.LayoutParams.MATCH_PARENT,
                            ViewGroup.LayoutParams.MATCH_PARENT
                        )
                        isFocusable = true
                        isFocusableInTouchMode = true
                        keepScreenOn = true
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

                        setOnGenericMotionListener { v, event ->
                            if (v.width <= 0 || v.height <= 0) return@setOnGenericMotionListener false
                            val toolType = event.getToolType(0)
                            val isStylus = toolType == MotionEvent.TOOL_TYPE_STYLUS ||
                                toolType == MotionEvent.TOOL_TYPE_ERASER

                            when (event.actionMasked) {
                                MotionEvent.ACTION_HOVER_MOVE, MotionEvent.ACTION_HOVER_ENTER -> {
                                    val nx = ViewportMapper.normalizeCoord(event.x, v.width)
                                    val ny = ViewportMapper.normalizeCoord(event.y, v.height)
                                    if (isStylus) {
                                        inputState.stylusInRange = true
                                        val (tx, ty) = StylusHelper.computeTiltDegrees(
                                            event.getAxisValue(MotionEvent.AXIS_TILT),
                                            event.getAxisValue(MotionEvent.AXIS_ORIENTATION)
                                        )
                                        val flags = extractPenFlags(event, toolType)
                                        onPen('H', nx, ny, 0f, tx, ty, flags)
                                    } else {
                                        onMouseMove(nx, ny)
                                    }
                                    true
                                }

                                MotionEvent.ACTION_HOVER_EXIT -> {
                                    if (isStylus) {
                                        inputState.stylusInRange = false
                                        val nx = ViewportMapper.normalizeCoord(event.x, v.width)
                                        val ny = ViewportMapper.normalizeCoord(event.y, v.height)
                                        onPen('X', nx, ny, 0f, 0, 0, 0)
                                        true
                                    } else false
                                }

                                MotionEvent.ACTION_SCROLL -> {
                                    val vScroll = event.getAxisValue(MotionEvent.AXIS_VSCROLL)
                                    val hScroll = event.getAxisValue(MotionEvent.AXIS_HSCROLL)
                                    if (vScroll != 0f || hScroll != 0f) {
                                        onMouseWheel(vScroll, hScroll)
                                    }
                                    true
                                }

                                MotionEvent.ACTION_BUTTON_PRESS -> {
                                    onMouseDown(mapButton(event.actionButton))
                                    true
                                }

                                MotionEvent.ACTION_BUTTON_RELEASE -> {
                                    onMouseUp(mapButton(event.actionButton))
                                    true
                                }

                                else -> false
                            }
                        }

                        setOnTouchListener { v, event ->
                            if (v.width <= 0 || v.height <= 0) return@setOnTouchListener false
                            val action = event.actionMasked
                            val actionIdx = event.actionIndex
                            val toolType = event.getToolType(actionIdx)

                            // 1. Caneta Stylus (sempre tem prioridade e ativa rejeição de palma)
                            if (toolType == MotionEvent.TOOL_TYPE_STYLUS || toolType == MotionEvent.TOOL_TYPE_ERASER) {
                                inputState.stylusInRange = true
                                val flags = extractPenFlags(event, toolType)
                                when (action) {
                                    MotionEvent.ACTION_DOWN, MotionEvent.ACTION_POINTER_DOWN -> {
                                        emitPenSample('D', event, actionIdx, v.width, v.height, flags, onPen)
                                    }
                                    MotionEvent.ACTION_MOVE -> {
                                        for (h in 0 until event.historySize) {
                                            val nx = ViewportMapper.normalizeCoord(event.getHistoricalX(0, h), v.width)
                                            val ny = ViewportMapper.normalizeCoord(event.getHistoricalY(0, h), v.height)
                                            val p = event.getHistoricalPressure(0, h)
                                            val (tx, ty) = StylusHelper.computeTiltDegrees(
                                                event.getHistoricalAxisValue(MotionEvent.AXIS_TILT, 0, h),
                                                event.getHistoricalAxisValue(MotionEvent.AXIS_ORIENTATION, 0, h)
                                            )
                                            onPen('M', nx, ny, p, tx, ty, flags)
                                        }
                                        emitPenSample('M', event, 0, v.width, v.height, flags, onPen)
                                    }
                                    MotionEvent.ACTION_UP, MotionEvent.ACTION_POINTER_UP, MotionEvent.ACTION_CANCEL -> {
                                        emitPenSample('U', event, actionIdx, v.width, v.height, flags, onPen)
                                    }
                                }
                                return@setOnTouchListener true
                            }

                            // 2. Mouse físico / Capa teclado Touchpad (clique & arraste direto)
                            if (toolType == MotionEvent.TOOL_TYPE_MOUSE) {
                                val nx = ViewportMapper.normalizeCoord(event.x, v.width)
                                val ny = ViewportMapper.normalizeCoord(event.y, v.height)
                                val btn = mapButton(event.actionButton)
                                when (action) {
                                    MotionEvent.ACTION_DOWN -> {
                                        onMouseMove(nx, ny)
                                        onMouseDown(btn)
                                    }
                                    MotionEvent.ACTION_MOVE -> onMouseMove(nx, ny)
                                    MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> {
                                        onMouseMove(nx, ny)
                                        onMouseUp(btn)
                                    }
                                }
                                return@setOnTouchListener true
                            }

                            // 3. Rejeição de palma enquanto a caneta estiver próxima
                            if (inputState.stylusInRange) return@setOnTouchListener true

                            // 4. Toque com dedos conforme modo escolhido
                            when (touchModeRef.value) {
                                TouchMode.DISABLED -> false

                                TouchMode.WINDOWS_TOUCH -> {
                                    handleMultiTouch(event, v.width, v.height, onTouch)
                                    true
                                }

                                TouchMode.TRACKPAD -> {
                                    val scaleX = (videoWRef.value.takeIf { it > 0 } ?: v.width).toFloat() / v.width.toFloat()
                                    val scaleY = (videoHRef.value.takeIf { it > 0 } ?: v.height).toFloat() / v.height.toFloat()
                                    handleTrackpad(
                                        event = event,
                                        state = inputState,
                                        speedX = scaleX * 1.35f,
                                        speedY = scaleY * 1.35f,
                                        onMoveRel = onMouseRelative,
                                        onDown = onMouseDown,
                                        onUp = onMouseUp,
                                        onWheel = onMouseWheel
                                    )
                                    true
                                }
                            }
                        }
                    }
                }
            )
        }

        // Pílula efêmera de conexão (some após 3s) ou aviso de reconexão breve (Connection Loss Delay)
        AnimatedVisibility(
            visible = (showConnectBanner || state.isReconnecting) && !hudExpanded,
            enter = fadeIn(),
            exit = fadeOut(),
            modifier = Modifier
                .align(Alignment.TopCenter)
                .padding(top = 16.dp)
        ) {
            Row(
                modifier = Modifier
                    .clip(RoundedCornerShape(999.dp))
                    .background(ObsidianColors.BgHudGlass)
                    .border(1.dp, ObsidianColors.BorderSubtle, RoundedCornerShape(999.dp))
                    .padding(horizontal = 14.dp, vertical = 7.dp),
                verticalAlignment = Alignment.CenterVertically
            ) {
                Box(
                    modifier = Modifier
                        .size(7.dp)
                        .clip(CircleShape)
                        .background(if (state.isReconnecting) ObsidianColors.Warning else ObsidianColors.Success)
                )
                Spacer(Modifier.width(8.dp))
                Text(
                    text = if (state.isReconnecting) {
                        "Reconectando ao Windows..."
                    } else {
                        "Conectado • ${stats.transportLabel} • ${stats.codecName}"
                    },
                    color = ObsidianColors.TextPrimary,
                    fontSize = 12.sp,
                    fontWeight = FontWeight.Medium
                )
            }
        }

        val diag by com.lumadesk.stats.DiagLog.pipeline.collectAsState()
        val diagLines by com.lumadesk.stats.DiagLog.lines.collectAsState()

        // Overlay automático de Troubleshoot enquanto a tela ainda não recebeu o 1º quadro decodificado
        if (diag.decodedFrames == 0L && !hudExpanded) {
            Column(
                modifier = Modifier
                    .align(Alignment.Center)
                    .width(340.dp)
                    .clip(RoundedCornerShape(16.dp))
                    .background(ObsidianColors.BgHudGlass)
                    .border(1.dp, ObsidianColors.BorderSubtle, RoundedCornerShape(16.dp))
                    .padding(16.dp),
                verticalArrangement = Arrangement.spacedBy(8.dp)
            ) {
                Text(
                    text = "Diagnóstico da conexão (aguardando vídeo...)",
                    color = ObsidianColors.TextPrimary,
                    fontSize = 13.sp,
                    fontWeight = FontWeight.SemiBold
                )
                val check: (Boolean, String) -> String = { ok, label -> "${if (ok) "✓" else "⏳"} $label" }
                Text(
                    text = listOf(
                        check(diag.tcpConnected, "TCP conectado (:47989)"),
                        check(diag.streamConfigOk, "Configuração do vídeo (resolução/FPS)"),
                        check(diag.spsPpsOk, "Cabeçalho SPS/PPS recebido"),
                        check(diag.keyframeOk, "Keyframe IDR recebido"),
                        check(diag.decoderOk, "Decoder ativo (${diag.decoderName})")
                    ).joinToString("\n"),
                    color = ObsidianColors.TextSecondary,
                    fontSize = 11.5.sp,
                    fontFamily = FontFamily.Monospace
                )
                Text(
                    text = "TCP frames: ${diag.tcpFrames} • UDP pkts: ${diag.udpPackets} • UDP frames: ${diag.udpFrames}",
                    color = ObsidianColors.Accent,
                    fontSize = 10.5.sp,
                    fontFamily = FontFamily.Monospace
                )
                if (diag.lastError.isNotEmpty()) {
                    Text(
                        text = diag.lastError,
                        color = ObsidianColors.Warning,
                        fontSize = 10.5.sp,
                        fontFamily = FontFamily.Monospace
                    )
                }
                if (diagLines.isNotEmpty()) {
                    Text(
                        text = diagLines.takeLast(5).joinToString("\n"),
                        color = ObsidianColors.TextMuted,
                        fontSize = 9.5.sp,
                        fontFamily = FontFamily.Monospace
                    )
                }
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    TextButton(
                        onClick = { copyDiagToClipboard(context) },
                        colors = ButtonDefaults.textButtonColors(contentColor = ObsidianColors.Accent)
                    ) {
                        Text("Copiar diagnóstico", fontSize = 11.5.sp)
                    }
                    TextButton(
                        onClick = onDisconnect,
                        colors = ButtonDefaults.textButtonColors(contentColor = ObsidianColors.Danger)
                    ) {
                        Text("Desconectar", fontSize = 11.5.sp)
                    }
                }
            }
        }

        // Alça discreta na borda direita (centro vertical — nunca atrapalha o 'X' das janelas do Windows)
        if (!hudExpanded) {
            Box(
                modifier = Modifier
                    .align(Alignment.CenterEnd)
                    .width(26.dp)
                    .height(104.dp)
                    .clickable(
                        interactionSource = remember { MutableInteractionSource() },
                        indication = null
                    ) { onHudExpandedChange(true) },
                contentAlignment = Alignment.CenterEnd
            ) {
                Box(
                    modifier = Modifier
                        .padding(end = 5.dp)
                        .width(4.dp)
                        .height(54.dp)
                        .clip(RoundedCornerShape(999.dp))
                        .background(Color.White.copy(alpha = 0.28f))
                )
            }
        }

        // Backdrop sutil para fechar o painel ao tocar fora
        AnimatedVisibility(
            visible = hudExpanded,
            enter = fadeIn(),
            exit = fadeOut(),
            modifier = Modifier.fillMaxSize()
        ) {
            Box(
                modifier = Modifier
                    .fillMaxSize()
                    .background(Color.Black.copy(alpha = 0.28f))
                    .clickable(
                        interactionSource = remember { MutableInteractionSource() },
                        indication = null
                    ) { onHudExpandedChange(false) }
            )
        }

        // Painel lateral retrátil Dark Obsidian
        AnimatedVisibility(
            visible = hudExpanded,
            enter = slideInHorizontally(initialOffsetX = { it }) + fadeIn(),
            exit = slideOutHorizontally(targetOffsetX = { it }) + fadeOut(),
            modifier = Modifier
                .align(Alignment.CenterEnd)
                .fillMaxHeight()
                .padding(14.dp)
        ) {
            Surface(
                modifier = Modifier
                    .width(306.dp)
                    .fillMaxHeight(),
                shape = RoundedCornerShape(18.dp),
                color = ObsidianColors.BgHudGlass,
                border = BorderStroke(1.dp, ObsidianColors.BorderSubtle)
            ) {
                Column(
                    modifier = Modifier
                        .fillMaxSize()
                        .verticalScroll(rememberScrollState())
                        .padding(16.dp),
                    verticalArrangement = Arrangement.spacedBy(12.dp)
                ) {
                    // Header
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Column {
                            Text(
                                text = "LumaDesk",
                                color = ObsidianColors.TextPrimary,
                                fontSize = 16.sp,
                                fontWeight = FontWeight.SemiBold
                            )
                            Text(
                                text = "${stats.fps}/${stats.receivedFps} FPS • P50 ${String.format(Locale.US, "%.1f", stats.decodeLatencyMs)}ms • P95 ${String.format(Locale.US, "%.1f", stats.decodeP95Ms)}ms",
                                color = ObsidianColors.Accent,
                                fontSize = 10.5.sp,
                                fontFamily = FontFamily.Monospace
                            )
                        }
                        Box(
                            modifier = Modifier
                                .size(30.dp)
                                .clip(RoundedCornerShape(8.dp))
                                .background(ObsidianColors.BgElevated)
                                .clickable { onHudExpandedChange(false) },
                            contentAlignment = Alignment.Center
                        ) {
                            Icon(
                                Icons.Rounded.Close,
                                contentDescription = "Fechar",
                                tint = ObsidianColors.TextSecondary,
                                modifier = Modifier.size(16.dp)
                            )
                        }
                    }

                    // Telemetria detalhada (estilo Moonlight/spacedesk)
                    Column(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clip(RoundedCornerShape(10.dp))
                            .background(ObsidianColors.BgSurface)
                            .border(1.dp, ObsidianColors.BorderSubtle, RoundedCornerShape(10.dp))
                            .padding(horizontal = 10.dp, vertical = 8.dp),
                        verticalArrangement = Arrangement.spacedBy(6.dp)
                    ) {
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.SpaceBetween
                        ) {
                            StatMini("Vídeo", stats.resolution)
                            StatMini("Banda", "${String.format(Locale.US, "%.1f", stats.bitrateMbps)}M")
                            StatMini("RTT", "${stats.rttMs}ms")
                            StatMini("FEC/Drop", "${stats.fecRecovered}/${stats.droppedFrames}")
                        }
                        Text(
                            text = "Decoder: ${stats.decoderName} • ${stats.transportLabel}",
                            color = ObsidianColors.TextMuted,
                            fontSize = 9.5.sp,
                            fontFamily = FontFamily.Monospace,
                            maxLines = 1
                        )
                        TextButton(
                            onClick = { copyDiagToClipboard(context) },
                            contentPadding = PaddingValues(horizontal = 6.dp, vertical = 0.dp),
                            colors = ButtonDefaults.textButtonColors(contentColor = ObsidianColors.Accent)
                        ) {
                            Text("Copiar log de diagnóstico", fontSize = 10.5.sp)
                        }
                    }

                    // Botões rápidos: Áudio, Proporção, Barra de Atalhos
                    val lang by com.lumadesk.i18n.L10n.resolvedLang.collectAsState()
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                        QuickToggleTile(
                            modifier = Modifier.weight(1f),
                            icon = if (state.audioEnabled) Icons.AutoMirrored.Rounded.VolumeUp else Icons.AutoMirrored.Rounded.VolumeOff,
                            label = if (state.audioEnabled) com.lumadesk.i18n.L10n.t("audio_on", lang) else com.lumadesk.i18n.L10n.t("audio_off", lang),
                            active = state.audioEnabled,
                            onClick = onToggleAudio
                        )
                        QuickToggleTile(
                            modifier = Modifier.weight(1f),
                            icon = if (state.fitScreen) Icons.Rounded.FitScreen else Icons.Rounded.AspectRatio,
                            label = if (state.fitScreen) com.lumadesk.i18n.L10n.t("fill", lang) else com.lumadesk.i18n.L10n.t("fit", lang),
                            active = state.fitScreen,
                            onClick = { onFitScreenChange(!state.fitScreen) }
                        )
                    }

                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                        QuickToggleTile(
                            modifier = Modifier.weight(1f),
                            icon = Icons.Rounded.Keyboard,
                            label = if (state.showShortcutBar) "${com.lumadesk.i18n.L10n.t("shortcuts", lang)} ON" else com.lumadesk.i18n.L10n.t("shortcuts", lang),
                            active = state.showShortcutBar,
                            onClick = onToggleShortcutBar
                        )
                        QuickToggleTile(
                            modifier = Modifier.weight(1f),
                            icon = Icons.Rounded.TouchApp,
                            label = state.touchMode.label,
                            active = state.touchMode != TouchMode.DISABLED,
                            onClick = {
                                val next = TouchMode.entries[(state.touchMode.ordinal + 1) % TouchMode.entries.size]
                                onTouchModeChange(next)
                            }
                        )
                    }

                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                        QuickToggleTile(
                            modifier = Modifier.weight(1f),
                            icon = Icons.Rounded.Keyboard,
                            label = if (state.autoTouchKeyboard) com.lumadesk.i18n.L10n.t("auto_kb_on", lang) else com.lumadesk.i18n.L10n.t("auto_kb_off", lang),
                            active = state.autoTouchKeyboard,
                            onClick = onToggleAutoTouchKeyboard
                        )
                        QuickToggleTile(
                            modifier = Modifier.weight(1f),
                            icon = Icons.Rounded.Keyboard,
                            label = com.lumadesk.i18n.L10n.t("win_kb", lang),
                            active = false,
                            onClick = {
                                onToggleWindowsKeyboard()
                                onHudExpandedChange(false)
                            }
                        )
                    }

                    HorizontalDivider(color = ObsidianColors.BorderSubtle)

                    // Qualidade
                    SectionLabel("Quality")
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(6.dp)
                    ) {
                        QUALITY_PRESETS.forEachIndexed { idx, preset ->
                            ObsidianChip(
                                modifier = Modifier.weight(1f),
                                label = preset.label,
                                selected = idx == state.qualityIndex,
                                onClick = { onQualityChange(idx) }
                            )
                        }
                    }

                    // FPS
                    SectionLabel("FPS")
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(6.dp)
                    ) {
                        listOf(30, 60, 90, 120).forEach { target ->
                            ObsidianChip(
                                modifier = Modifier.weight(1f),
                                label = "$target",
                                selected = state.targetFps == target,
                                onClick = { onFpsChange(target) }
                            )
                        }
                    }

                    // Latência
                    SectionLabel("Latency")
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(6.dp)
                    ) {
                        listOf(0 to "Zero", 1 to "Balanced", 2 to "Stable").forEach { (mode, label) ->
                            ObsidianChip(
                                modifier = Modifier.weight(1f),
                                label = label,
                                selected = state.latencyMode == mode,
                                onClick = { onLatencyChange(mode) }
                            )
                        }
                    }

                    // Codec (mostra HEVC quando suportado em hardware)
                    if (state.hevcSupported) {
                        SectionLabel("Codec")
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.spacedBy(6.dp)
                        ) {
                            ObsidianChip(
                                modifier = Modifier.weight(1f),
                                label = "H.264",
                                selected = state.codec != "hevc",
                                onClick = { onCodecChange("h264") }
                            )
                            ObsidianChip(
                                modifier = Modifier.weight(1f),
                                label = "HEVC (H.265)",
                                selected = state.codec == "hevc",
                                onClick = { onCodecChange("hevc") }
                            )
                        }
                    }

                    // Modo de toque detalhado
                    SectionLabel("Touch")
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(6.dp)
                    ) {
                        TouchMode.entries.forEach { mode ->
                            ObsidianChip(
                                modifier = Modifier.weight(1f),
                                label = mode.label,
                                selected = state.touchMode == mode,
                                onClick = { onTouchModeChange(mode) }
                            )
                        }
                    }

                    Spacer(Modifier.weight(1f, fill = true))

                    TextButton(
                        onClick = {
                            onHudExpandedChange(false)
                            onDisconnect()
                        },
                        modifier = Modifier
                            .fillMaxWidth()
                            .clip(RoundedCornerShape(12.dp))
                            .background(ObsidianColors.DangerSoft)
                            .border(1.dp, ObsidianColors.Danger.copy(alpha = 0.35f), RoundedCornerShape(12.dp)),
                        contentPadding = PaddingValues(vertical = 10.dp)
                    ) {
                        Icon(
                            Icons.Rounded.PowerSettingsNew,
                            contentDescription = null,
                            tint = ObsidianColors.Danger,
                            modifier = Modifier.size(16.dp)
                        )
                        Spacer(Modifier.width(6.dp))
                        Text(
                            text = com.lumadesk.i18n.L10n.t("disconnect", lang),
                            color = ObsidianColors.Danger,
                            fontSize = 13.sp,
                            fontWeight = FontWeight.SemiBold
                        )
                    }
                }
            }
        }

        // Barra opcional de atalhos rápidos no rodapé
        AnimatedVisibility(
            visible = state.showShortcutBar && !hudExpanded,
            enter = fadeIn(),
            exit = fadeOut(),
            modifier = Modifier
                .align(Alignment.BottomCenter)
                .padding(bottom = 14.dp)
        ) {
            Row(
                modifier = Modifier
                    .clip(RoundedCornerShape(14.dp))
                    .background(ObsidianColors.BgHudGlass)
                    .border(1.dp, ObsidianColors.BorderSubtle, RoundedCornerShape(14.dp))
                    .padding(horizontal = 8.dp, vertical = 6.dp),
                horizontalArrangement = Arrangement.spacedBy(4.dp),
                verticalAlignment = Alignment.CenterVertically
            ) {
                ShortcutPill("Win") { tapKey(AndroidKeyToVk.VK_LWIN, onKeyDown, onKeyUp) }
                ShortcutPill("Alt+Tab") { tapCombo(AndroidKeyToVk.VK_MENU, AndroidKeyToVk.VK_TAB, onKeyDown, onKeyUp) }
                ShortcutPill("Esc") { tapKey(AndroidKeyToVk.VK_ESCAPE, onKeyDown, onKeyUp) }
                ShortcutPill("Ctrl+Z") { tapCombo(AndroidKeyToVk.VK_CONTROL, AndroidKeyToVk.VK_Z, onKeyDown, onKeyUp) }
                ShortcutPill("Ctrl+C") { tapCombo(AndroidKeyToVk.VK_CONTROL, AndroidKeyToVk.VK_C, onKeyDown, onKeyUp) }
                ShortcutPill("Ctrl+V") { tapCombo(AndroidKeyToVk.VK_CONTROL, AndroidKeyToVk.VK_V, onKeyDown, onKeyUp) }
                ShortcutPill("Teclado") {
                    val imm = context.getSystemService(Context.INPUT_METHOD_SERVICE) as? InputMethodManager
                    @Suppress("DEPRECATION")
                    imm?.toggleSoftInput(InputMethodManager.SHOW_FORCED, 0)
                }
            }
        }
    }
}

private class ProjectionInputState {
    var stylusInRange = false
    var lastTrackX = 0f
    var lastTrackY = 0f
    var lastScrollY = 0f
    var trackDownTimeMs = 0L
    var trackMaxMovePx = 0f
    var trackMaxPointers = 0
}

private fun extractPenFlags(event: MotionEvent, toolType: Int): Int {
    var flags = 0
    if ((event.buttonState and MotionEvent.BUTTON_STYLUS_PRIMARY) != 0) {
        flags = flags or StylusHelper.FLAG_BARREL
    }
    if (toolType == MotionEvent.TOOL_TYPE_ERASER || (event.buttonState and MotionEvent.BUTTON_STYLUS_SECONDARY) != 0) {
        flags = flags or StylusHelper.FLAG_ERASER
    }
    return flags
}

private fun emitPenSample(
    action: Char,
    event: MotionEvent,
    idx: Int,
    width: Int,
    height: Int,
    flags: Int,
    onPen: (Char, Float, Float, Float, Int, Int, Int) -> Unit
) {
    val nx = ViewportMapper.normalizeCoord(event.getX(idx), width)
    val ny = ViewportMapper.normalizeCoord(event.getY(idx), height)
    val pressure = event.getPressure(idx)
    val (tx, ty) = StylusHelper.computeTiltDegrees(
        event.getAxisValue(MotionEvent.AXIS_TILT, idx),
        event.getAxisValue(MotionEvent.AXIS_ORIENTATION, idx)
    )
    onPen(action, nx, ny, pressure, tx, ty, flags)
}

private fun mapButton(actionButton: Int): Int = when (actionButton) {
    MotionEvent.BUTTON_SECONDARY -> 1
    MotionEvent.BUTTON_TERTIARY -> 2
    MotionEvent.BUTTON_BACK -> 3
    MotionEvent.BUTTON_FORWARD -> 4
    else -> 0
}

private fun handleMultiTouch(
    event: MotionEvent,
    width: Int,
    height: Int,
    onTouch: (Char, Int, Float, Float) -> Unit
) {
    val action = event.actionMasked
    val actionIdx = event.actionIndex
    when (action) {
        MotionEvent.ACTION_DOWN, MotionEvent.ACTION_POINTER_DOWN -> {
            val id = event.getPointerId(actionIdx)
            if (id in 0..9) {
                onTouch(
                    'D',
                    id,
                    ViewportMapper.normalizeCoord(event.getX(actionIdx), width),
                    ViewportMapper.normalizeCoord(event.getY(actionIdx), height)
                )
            }
        }
        MotionEvent.ACTION_MOVE -> {
            for (i in 0 until event.pointerCount) {
                val id = event.getPointerId(i)
                if (id in 0..9) {
                    onTouch(
                        'M',
                        id,
                        ViewportMapper.normalizeCoord(event.getX(i), width),
                        ViewportMapper.normalizeCoord(event.getY(i), height)
                    )
                }
            }
        }
        MotionEvent.ACTION_UP, MotionEvent.ACTION_POINTER_UP -> {
            val id = event.getPointerId(actionIdx)
            if (id in 0..9) {
                onTouch(
                    'U',
                    id,
                    ViewportMapper.normalizeCoord(event.getX(actionIdx), width),
                    ViewportMapper.normalizeCoord(event.getY(actionIdx), height)
                )
            }
        }
        MotionEvent.ACTION_CANCEL -> {
            for (i in 0 until event.pointerCount) {
                val id = event.getPointerId(i)
                if (id in 0..9) {
                    onTouch(
                        'C',
                        id,
                        ViewportMapper.normalizeCoord(event.getX(i), width),
                        ViewportMapper.normalizeCoord(event.getY(i), height)
                    )
                }
            }
        }
    }
}

private fun handleTrackpad(
    event: MotionEvent,
    state: ProjectionInputState,
    speedX: Float,
    speedY: Float,
    onMoveRel: (Float, Float) -> Unit,
    onDown: (Int) -> Unit,
    onUp: (Int) -> Unit,
    onWheel: (Float, Float) -> Unit
) {
    when (event.actionMasked) {
        MotionEvent.ACTION_DOWN -> {
            state.lastTrackX = event.x
            state.lastTrackY = event.y
            state.trackDownTimeMs = event.eventTime
            state.trackMaxMovePx = 0f
            state.trackMaxPointers = 1
        }
        MotionEvent.ACTION_POINTER_DOWN -> {
            state.trackMaxPointers = maxOf(state.trackMaxPointers, event.pointerCount)
            state.lastScrollY = (event.getY(0) + event.getY(1)) * 0.5f
        }
        MotionEvent.ACTION_MOVE -> {
            if (event.pointerCount == 1 && state.trackMaxPointers == 1) {
                val dx = event.x - state.lastTrackX
                val dy = event.y - state.lastTrackY
                state.lastTrackX = event.x
                state.lastTrackY = event.y
                state.trackMaxMovePx = maxOf(state.trackMaxMovePx, hypot(dx, dy))
                onMoveRel(dx * speedX, dy * speedY)
            } else if (event.pointerCount >= 2) {
                val midY = (event.getY(0) + event.getY(1)) * 0.5f
                val dy = midY - state.lastScrollY
                state.lastScrollY = midY
                state.trackMaxMovePx = maxOf(state.trackMaxMovePx, kotlin.math.abs(dy))
                if (kotlin.math.abs(dy) > 1.5f) {
                    onWheel(dy / 45f, 0f)
                }
            }
        }
        MotionEvent.ACTION_UP -> {
            val elapsed = event.eventTime - state.trackDownTimeMs
            if (elapsed < 220L && state.trackMaxMovePx < 14f) {
                val btn = if (state.trackMaxPointers >= 2) 1 else 0
                onDown(btn)
                onUp(btn)
            }
        }
    }
}

private fun tapKey(vk: Int, onDown: (Int) -> Unit, onUp: (Int) -> Unit) {
    onDown(vk)
    onUp(vk)
}

private fun tapCombo(mod: Int, key: Int, onDown: (Int) -> Unit, onUp: (Int) -> Unit) {
    onDown(mod)
    onDown(key)
    onUp(key)
    onUp(mod)
}

@Composable
private fun SectionLabel(text: String) {
    Text(
        text = text.uppercase(Locale.getDefault()),
        color = ObsidianColors.TextMuted,
        fontSize = 10.sp,
        fontWeight = FontWeight.SemiBold,
        letterSpacing = 0.8.sp
    )
}

@Composable
private fun StatMini(label: String, value: String) {
    Column(horizontalAlignment = Alignment.CenterHorizontally) {
        Text(text = label, color = ObsidianColors.TextMuted, fontSize = 9.sp)
        Text(
            text = value,
            color = ObsidianColors.TextPrimary,
            fontSize = 11.sp,
            fontWeight = FontWeight.Medium,
            fontFamily = FontFamily.Monospace
        )
    }
}

@Composable
private fun QuickToggleTile(
    modifier: Modifier = Modifier,
    icon: androidx.compose.ui.graphics.vector.ImageVector,
    label: String,
    active: Boolean,
    onClick: () -> Unit
) {
    val bg = if (active) ObsidianColors.AccentSoft else ObsidianColors.BgSurface
    val border = if (active) ObsidianColors.Accent.copy(alpha = 0.5f) else ObsidianColors.BorderSubtle
    val fg = if (active) ObsidianColors.Accent else ObsidianColors.TextSecondary
    Row(
        modifier = modifier
            .clip(RoundedCornerShape(10.dp))
            .background(bg)
            .border(1.dp, border, RoundedCornerShape(10.dp))
            .clickable(onClick = onClick)
            .padding(horizontal = 10.dp, vertical = 9.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.Center
    ) {
        Icon(icon, contentDescription = null, tint = fg, modifier = Modifier.size(15.dp))
        Spacer(Modifier.width(6.dp))
        Text(text = label, color = fg, fontSize = 11.sp, fontWeight = FontWeight.Medium, maxLines = 1)
    }
}

@Composable
private fun ObsidianChip(
    modifier: Modifier = Modifier,
    label: String,
    selected: Boolean,
    onClick: () -> Unit
) {
    TextButton(
        onClick = onClick,
        modifier = modifier.height(32.dp),
        shape = RoundedCornerShape(9.dp),
        colors = ButtonDefaults.textButtonColors(
            containerColor = if (selected) ObsidianColors.Accent else ObsidianColors.BgSurface,
            contentColor = if (selected) ObsidianColors.BgCanvas else ObsidianColors.TextSecondary
        ),
        border = if (selected) null else BorderStroke(1.dp, ObsidianColors.BorderSubtle),
        contentPadding = PaddingValues(horizontal = 6.dp, vertical = 0.dp)
    ) {
        Text(
            text = label,
            fontSize = 11.sp,
            fontWeight = if (selected) FontWeight.Bold else FontWeight.Medium,
            maxLines = 1
        )
    }
}

@Composable
private fun ShortcutPill(label: String, onClick: () -> Unit) {
    Box(
        modifier = Modifier
            .clip(RoundedCornerShape(8.dp))
            .background(ObsidianColors.BgElevated)
            .border(1.dp, ObsidianColors.BorderSubtle, RoundedCornerShape(8.dp))
            .clickable(onClick = onClick)
            .padding(horizontal = 10.dp, vertical = 6.dp)
    ) {
        Text(
            text = label,
            color = ObsidianColors.TextPrimary,
            fontSize = 11.sp,
            fontWeight = FontWeight.Medium
        )
    }
}

private fun copyDiagToClipboard(context: Context) {
    try {
        val cm = context.getSystemService(Context.CLIPBOARD_SERVICE) as android.content.ClipboardManager
        cm.setPrimaryClip(android.content.ClipData.newPlainText("LumaDesk Diag", com.lumadesk.stats.DiagLog.exportReport()))
        android.widget.Toast.makeText(context, "Diagnóstico copiado!", android.widget.Toast.LENGTH_SHORT).show()
    } catch (_: Exception) {}
}
