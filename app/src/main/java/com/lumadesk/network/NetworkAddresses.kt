package com.lumadesk.network

import java.net.Inet4Address
import java.net.NetworkInterface

enum class TransportKind(val label: String, val priority: Int) {
    USB_TETHER("USB-C", 1),
    ETHERNET("Ethernet", 2),
    WIFI("Wi-Fi", 3),
    OTHER("Rede", 4)
}

data class NetworkEndpoint(
    val ip: String,
    val interfaceName: String,
    val kind: TransportKind
)

object NetworkAddresses {
    fun listEndpoints(): List<NetworkEndpoint> {
        val results = mutableListOf<NetworkEndpoint>()
        try {
            val interfaces = NetworkInterface.getNetworkInterfaces() ?: return emptyList()
            while (interfaces.hasMoreElements()) {
                val nif = interfaces.nextElement()
                if (!nif.isUp || nif.isLoopback) continue
                val name = nif.name.lowercase()
                val kind = classifyInterface(name)
                val addrs = nif.inetAddresses
                while (addrs.hasMoreElements()) {
                    val addr = addrs.nextElement()
                    if (addr is Inet4Address && !addr.isLoopbackAddress) {
                        val host = addr.hostAddress ?: continue
                        results.add(NetworkEndpoint(host, nif.name, kind))
                    }
                }
            }
        } catch (_: Exception) {}
        return results.sortedBy { it.kind.priority }
    }

    fun classifyPeerHost(host: String): String {
        if (host == "127.0.0.1" || host == "::1") return "USB-C ADB"
        val eps = listEndpoints()
        val peerPrefix = host.substringBeforeLast('.', "")
        val match = eps.firstOrNull { ep -> ep.ip.substringBeforeLast('.', "") == peerPrefix }
        return match?.kind?.label ?: "Wi-Fi"
    }

    private fun classifyInterface(name: String): TransportKind = when {
        name.contains("rndis") || name.contains("ncm") || name.contains("usb") -> TransportKind.USB_TETHER
        name.startsWith("eth") -> TransportKind.ETHERNET
        name.startsWith("wlan") || name.startsWith("ap") || name.startsWith("p2p") -> TransportKind.WIFI
        else -> TransportKind.OTHER
    }
}
