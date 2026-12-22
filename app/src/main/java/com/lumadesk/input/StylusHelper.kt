package com.lumadesk.input

import kotlin.math.atan
import kotlin.math.cos
import kotlin.math.roundToInt
import kotlin.math.sin
import kotlin.math.tan

/**
 * Converte inclinação esférica do Android (AXIS_TILT + AXIS_ORIENTATION em radianos)
 * para tiltX/tiltY cartesianos esperados pelo Windows Ink (-90..90 graus).
 */
object StylusHelper {
    const val FLAG_BARREL: Int = 0x01
    const val FLAG_ERASER: Int = 0x02

    fun computeTiltDegrees(tiltRad: Float, orientationRad: Float): Pair<Int, Int> {
        val clampedTilt = tiltRad.toDouble().coerceIn(0.0, 1.55)
        if (clampedTilt <= 0.0001) return 0 to 0

        val tanTilt = tan(clampedTilt)
        val orient = orientationRad.toDouble()
        val tiltXDeg = Math.toDegrees(atan(sin(orient) * tanTilt)).roundToInt().coerceIn(-90, 90)
        val tiltYDeg = Math.toDegrees(atan(-cos(orient) * tanTilt)).roundToInt().coerceIn(-90, 90)
        return tiltXDeg to tiltYDeg
    }
}
