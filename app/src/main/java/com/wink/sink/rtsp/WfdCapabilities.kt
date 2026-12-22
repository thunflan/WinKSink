package com.wink.sink.rtsp

/**
 * Gera os parâmetros WFD (Wi-Fi Display / Miracast) otimizados para menor latência possível.
 */
object WfdCapabilities {

    /**
     * Anuncia suporte a H.264 com prioridade em 1920x1080p60 / 1280x720p60.
     * Formato:
     * native profile level cea_support vesa_support hh_support latency min_slice slice_enc frame_rate_control max_hres max_vres
     */
    const val LOW_LATENCY_VIDEO_FORMATS =
        "wfd_video_formats: 00 00 02 04 0001DEFF 157C7FFF 00000FFF 00 0000 0000 00 none none"

    /**
     * Quando áudio está desligado no HUD, envia "none" para evitar buffering/encoding extra no Windows.
     */
    fun audioCodecs(audioEnabled: Boolean): String {
        return if (audioEnabled) {
            "wfd_audio_codecs: LPCM 00000003 00, AAC 0000000F 00"
        } else {
            "wfd_audio_codecs: none"
        }
    }

    fun clientRtpPorts(udpPort: Int): String {
        return "wfd_client_rtp_ports: RTP/AVP/UDP;unicast $udpPort 0 mode=play"
    }

    fun buildGetParameterResponse(
        requestedParams: List<String>,
        rtpPort: Int,
        audioEnabled: Boolean
    ): String {
        val lines = mutableListOf<String>()
        for (param in requestedParams) {
            when (param.trim()) {
                "wfd_video_formats" -> lines.add(LOW_LATENCY_VIDEO_FORMATS)
                "wfd_audio_codecs" -> lines.add(audioCodecs(audioEnabled))
                "wfd_client_rtp_ports" -> lines.add(clientRtpPorts(rtpPort))
                "wfd_content_protection" -> lines.add("wfd_content_protection: none")
                "wfd_uibc_capability" -> lines.add("wfd_uibc_capability: none") // Fase 2
                "wfd_connector_type" -> lines.add("wfd_connector_type: 05") // HDMI/Internal
                "wfd_standby_resume_capability" -> lines.add("wfd_standby_resume_capability: none")
            }
        }
        return lines.joinToString("\r\n", postfix = if (lines.isNotEmpty()) "\r\n" else "")
    }
}
