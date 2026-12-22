package com.lumadesk.input

import android.view.KeyEvent

/**
 * Mapeia códigos KeyEvent do Android (capa teclado Lenovo / Bluetooth)
 * para Virtual-Keys (VK_*) do Windows e detecta caracteres acentuados (ABNT2)
 * que devem ser injetados via KEYEVENTF_UNICODE.
 */
object AndroidKeyToVk {
    const val VK_CONTROL = 0x11
    const val VK_MENU = 0x12 // Alt
    const val VK_LWIN = 0x5B
    const val VK_TAB = 0x09
    const val VK_ESCAPE = 0x1B
    const val VK_C = 0x43
    const val VK_V = 0x56
    const val VK_Z = 0x5A

    /**
     * Retorna o code point Unicode se a tecla digitada produzir um caractere não-ASCII
     * (ex.: ç, ã, é, ô, €) sem modificadores de atalho (Ctrl/Alt/Meta).
     */
    fun extractDirectUnicode(event: KeyEvent): Int? {
        if (event.action != KeyEvent.ACTION_DOWN) return null
        if (event.isCtrlPressed || event.isAltPressed || event.isMetaPressed) return null
        val unicode = event.unicodeChar
        if (unicode > 0x7F && unicode != KeyEvent.KEYCODE_UNKNOWN) {
            return unicode
        }
        return null
    }

    fun toVkCode(keyCode: Int): Int = when (keyCode) {
        // Letras A-Z
        in KeyEvent.KEYCODE_A..KeyEvent.KEYCODE_Z ->
            0x41 + (keyCode - KeyEvent.KEYCODE_A)

        // Números 0-9
        in KeyEvent.KEYCODE_0..KeyEvent.KEYCODE_9 ->
            0x30 + (keyCode - KeyEvent.KEYCODE_0)

        // Numpad
        in KeyEvent.KEYCODE_NUMPAD_0..KeyEvent.KEYCODE_NUMPAD_9 ->
            0x60 + (keyCode - KeyEvent.KEYCODE_NUMPAD_0)
        KeyEvent.KEYCODE_NUMPAD_MULTIPLY -> 0x6A
        KeyEvent.KEYCODE_NUMPAD_ADD -> 0x6B
        KeyEvent.KEYCODE_NUMPAD_SUBTRACT -> 0x6D
        KeyEvent.KEYCODE_NUMPAD_DOT -> 0x6E
        KeyEvent.KEYCODE_NUMPAD_DIVIDE -> 0x6F
        KeyEvent.KEYCODE_NUM_LOCK -> 0x90

        // Teclas F1-F12
        in KeyEvent.KEYCODE_F1..KeyEvent.KEYCODE_F12 ->
            0x70 + (keyCode - KeyEvent.KEYCODE_F1)

        // Controles básicos
        KeyEvent.KEYCODE_ENTER, KeyEvent.KEYCODE_NUMPAD_ENTER -> 0x0D // VK_RETURN
        KeyEvent.KEYCODE_DEL -> 0x08 // VK_BACK
        KeyEvent.KEYCODE_FORWARD_DEL -> 0x2E // VK_DELETE
        KeyEvent.KEYCODE_TAB -> 0x09 // VK_TAB
        KeyEvent.KEYCODE_SPACE -> 0x20 // VK_SPACE
        KeyEvent.KEYCODE_ESCAPE -> 0x1B // VK_ESCAPE
        KeyEvent.KEYCODE_CAPS_LOCK -> 0x14 // VK_CAPITAL
        KeyEvent.KEYCODE_INSERT -> 0x2D // VK_INSERT
        KeyEvent.KEYCODE_SYSRQ -> 0x2C // VK_SNAPSHOT (PrintScreen)
        KeyEvent.KEYCODE_SCROLL_LOCK -> 0x91
        KeyEvent.KEYCODE_BREAK -> 0x13

        // Setas e navegação
        KeyEvent.KEYCODE_DPAD_LEFT -> 0x25
        KeyEvent.KEYCODE_DPAD_UP -> 0x26
        KeyEvent.KEYCODE_DPAD_RIGHT -> 0x27
        KeyEvent.KEYCODE_DPAD_DOWN -> 0x28
        KeyEvent.KEYCODE_MOVE_HOME -> 0x24
        KeyEvent.KEYCODE_MOVE_END -> 0x23
        KeyEvent.KEYCODE_PAGE_UP -> 0x21
        KeyEvent.KEYCODE_PAGE_DOWN -> 0x22

        // Modificadores
        KeyEvent.KEYCODE_SHIFT_LEFT -> 0xA0 // VK_LSHIFT
        KeyEvent.KEYCODE_SHIFT_RIGHT -> 0xA1 // VK_RSHIFT
        KeyEvent.KEYCODE_CTRL_LEFT -> 0xA2 // VK_LCONTROL
        KeyEvent.KEYCODE_CTRL_RIGHT -> 0xA3 // VK_RCONTROL
        KeyEvent.KEYCODE_ALT_LEFT -> 0xA4 // VK_LMENU
        KeyEvent.KEYCODE_ALT_RIGHT -> 0xA5 // VK_RMENU
        KeyEvent.KEYCODE_META_LEFT -> 0x5B // VK_LWIN
        KeyEvent.KEYCODE_META_RIGHT -> 0x5C // VK_RWIN

        // Pontuação OEM padrão US/ABNT
        KeyEvent.KEYCODE_MINUS -> 0xBD
        KeyEvent.KEYCODE_EQUALS -> 0xBB
        KeyEvent.KEYCODE_LEFT_BRACKET -> 0xDB
        KeyEvent.KEYCODE_RIGHT_BRACKET -> 0xDD
        KeyEvent.KEYCODE_BACKSLASH -> 0xDC
        KeyEvent.KEYCODE_SEMICOLON -> 0xBA
        KeyEvent.KEYCODE_APOSTROPHE -> 0xDE
        KeyEvent.KEYCODE_COMMA -> 0xBC
        KeyEvent.KEYCODE_PERIOD -> 0xBE
        KeyEvent.KEYCODE_SLASH -> 0xBF
        KeyEvent.KEYCODE_GRAVE -> 0xC0

        // Volume / Mídia
        KeyEvent.KEYCODE_VOLUME_UP -> 0xAF
        KeyEvent.KEYCODE_VOLUME_DOWN -> 0xAE
        KeyEvent.KEYCODE_VOLUME_MUTE -> 0xAD
        KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE -> 0xB3
        KeyEvent.KEYCODE_MEDIA_NEXT -> 0xB0
        KeyEvent.KEYCODE_MEDIA_PREVIOUS -> 0xB1

        else -> 0
    }
}
