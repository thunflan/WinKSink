package com.lumadesk.update

import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.provider.Settings
import androidx.core.content.FileProvider
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONObject
import java.io.File
import java.io.FileOutputStream
import java.net.HttpURLConnection
import java.net.URL

data class AndroidUpdateInfo(
    val currentVersion: String,
    val latestVersion: String,
    val downloadUrl: String,
    val assetName: String,
    val releasePageUrl: String
)

/**
 * Verificador e instalador de atualizações via GitHub Releases para Android:
 * - Consulta https://api.github.com/repos/thunflan/lumadesk/releases/latest
 * - Baixa o APK oficial para cacheDir/updates/ e abre o instalador nativo via FileProvider.
 */
object AppUpdater {
    private const val REPO_OWNER = "thunflan"
    private const val REPO_NAME = "lumadesk"
    private const val LATEST_API_URL = "https://api.github.com/repos/$REPO_OWNER/$REPO_NAME/releases/latest"

    fun getCurrentVersion(context: Context): String {
        return try {
            val pi = context.packageManager.getPackageInfo(context.packageName, 0)
            pi.versionName ?: "1.0.0"
        } catch (_: Exception) {
            "1.0.0"
        }
    }

    fun isNewerVersion(current: String, candidate: String): Boolean {
        val c = parseVersion(current) ?: return false
        val n = parseVersion(candidate) ?: return false
        for (i in 0..2) {
            if (n[i] != c[i]) return n[i] > c[i]
        }
        return false
    }

    private fun parseVersion(raw: String): IntArray? {
        val clean = raw.trim().removePrefix("v").removePrefix("V").substringBefore('-')
        val parts = clean.split('.').filter { it.isNotEmpty() }
        if (parts.isEmpty()) return null
        val major = parts.getOrNull(0)?.toIntOrNull() ?: return null
        val minor = parts.getOrNull(1)?.toIntOrNull() ?: 0
        val patch = parts.getOrNull(2)?.toIntOrNull() ?: 0
        return intArrayOf(major, minor, patch)
    }

    private fun isTrustedDownloadUrl(url: String): Boolean {
        return try {
            val u = URL(url)
            val host = u.host.lowercase()
            u.protocol.equals("https", ignoreCase = true) &&
                (host == "github.com" || host.endsWith(".githubusercontent.com"))
        } catch (_: Exception) {
            false
        }
    }

    suspend fun checkForUpdate(context: Context): AndroidUpdateInfo? = withContext(Dispatchers.IO) {
        try {
            val current = getCurrentVersion(context)
            val conn = (URL(LATEST_API_URL).openConnection() as HttpURLConnection).apply {
                connectTimeout = 8_000
                readTimeout = 8_000
                requestMethod = "GET"
                setRequestProperty("Accept", "application/vnd.github+json")
                setRequestProperty("User-Agent", "LumaDesk-Android/$current")
            }
            if (conn.responseCode !in 200..299) {
                conn.disconnect()
                return@withContext null
            }
            val body = conn.inputStream.bufferedReader().use { it.readText() }
            conn.disconnect()

            val json = JSONObject(body)
            val tag = json.optString("tag_name", "")
            val htmlUrl = json.optString("html_url", "https://github.com/$REPO_OWNER/$REPO_NAME/releases")
            if (tag.isBlank() || !isNewerVersion(current, tag)) return@withContext null

            val assets = json.optJSONArray("assets") ?: return@withContext null
            var apkUrl: String? = null
            var apkName: String? = null
            for (i in 0 until assets.length()) {
                val asset = assets.optJSONObject(i) ?: continue
                val name = asset.optString("name", "")
                val dl = asset.optString("browser_download_url", "")
                if (name.endsWith(".apk", ignoreCase = true) && isTrustedDownloadUrl(dl)) {
                    apkUrl = dl
                    apkName = name
                    break
                }
            }
            if (apkUrl == null || apkName == null) return@withContext null

            AndroidUpdateInfo(
                currentVersion = current,
                latestVersion = tag.removePrefix("v").removePrefix("V"),
                downloadUrl = apkUrl,
                assetName = apkName,
                releasePageUrl = htmlUrl
            )
        } catch (_: Exception) {
            null
        }
    }

    suspend fun downloadAndInstall(
        context: Context,
        update: AndroidUpdateInfo,
        onProgress: (Int) -> Unit
    ): Boolean = withContext(Dispatchers.IO) {
        if (!isTrustedDownloadUrl(update.downloadUrl)) return@withContext false

        val updatesDir = File(context.cacheDir, "updates").apply { mkdirs() }
        val apkFile = File(updatesDir, "LumaDesk-update.apk")
        if (apkFile.exists()) apkFile.delete()

        try {
            val conn = (URL(update.downloadUrl).openConnection() as HttpURLConnection).apply {
                instanceFollowRedirects = true
                connectTimeout = 15_000
                readTimeout = 30_000
                setRequestProperty("User-Agent", "LumaDesk-Android/${update.currentVersion}")
            }
            if (conn.responseCode !in 200..299) {
                conn.disconnect()
                return@withContext false
            }
            val total = conn.contentLengthLong
            conn.inputStream.use { input ->
                FileOutputStream(apkFile).use { output ->
                    val buf = ByteArray(32 * 1024)
                    var downloaded = 0L
                    var lastPct = -1
                    while (true) {
                        val n = input.read(buf)
                        if (n <= 0) break
                        output.write(buf, 0, n)
                        downloaded += n
                        if (total > 0) {
                            val pct = ((downloaded * 100L) / total).toInt().coerceIn(0, 100)
                            if (pct != lastPct) {
                                lastPct = pct
                                withContext(Dispatchers.Main) { onProgress(pct) }
                            }
                        }
                    }
                }
            }
            conn.disconnect()
        } catch (_: Exception) {
            return@withContext false
        }

        withContext(Dispatchers.Main) {
            launchApkInstaller(context, apkFile)
        }
        true
    }

    private fun launchApkInstaller(context: Context, apkFile: File) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O &&
            !context.packageManager.canRequestPackageInstalls()
        ) {
            val settingsIntent = Intent(
                Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
                Uri.parse("package:${context.packageName}")
            ).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            context.startActivity(settingsIntent)
            return
        }

        val apkUri = FileProvider.getUriForFile(
            context,
            "${context.packageName}.fileprovider",
            apkFile
        )
        val installIntent = Intent(Intent.ACTION_VIEW).apply {
            setDataAndType(apkUri, "application/vnd.android.package-archive")
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        }
        context.startActivity(installIntent)
    }
}
