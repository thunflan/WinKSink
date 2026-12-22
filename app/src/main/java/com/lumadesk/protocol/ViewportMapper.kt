package com.lumadesk.protocol

import kotlin.math.roundToInt

/**
 * Calcula o viewport exato do vídeo dentro da tela do tablet (letterbox ou fill)
 * e converte coordenadas de toque/mouse/caneta para [0..1] da área ativa do vídeo.
 */
object ViewportMapper {
    data class ViewportSize(
        val widthPx: Int,
        val heightPx: Int
    )

    fun computeViewport(
        containerW: Int,
        containerH: Int,
        videoW: Int,
        videoH: Int,
        fillScreen: Boolean
    ): ViewportSize {
        if (containerW <= 0 || containerH <= 0) return ViewportSize(0, 0)
        if (fillScreen || videoW <= 0 || videoH <= 0) {
            return ViewportSize(containerW, containerH)
        }

        val containerAspect = containerW.toFloat() / containerH.toFloat()
        val videoAspect = videoW.toFloat() / videoH.toFloat()

        return if (videoAspect >= containerAspect) {
            val h = (containerW / videoAspect).roundToInt().coerceIn(1, containerH)
            ViewportSize(containerW, h)
        } else {
            val w = (containerH * videoAspect).roundToInt().coerceIn(1, containerW)
            ViewportSize(w, containerH)
        }
    }

    fun normalizeCoord(posPx: Float, viewSizePx: Int): Float {
        if (viewSizePx <= 0) return 0f
        return (posPx / viewSizePx.toFloat()).coerceIn(0f, 1f)
    }
}
