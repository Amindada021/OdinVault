package com.odinvault.odinvault_mobile

import android.app.Activity
import android.content.Intent
import android.content.pm.PackageInfo
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.provider.Settings
import androidx.core.content.FileProvider
import io.flutter.plugin.common.MethodChannel
import java.io.ByteArrayOutputStream
import java.io.File
import java.net.URL
import java.security.MessageDigest
import javax.net.ssl.HttpsURLConnection
import org.json.JSONObject

class UpdateFileProvider : FileProvider()

/** Explicit, user-initiated updates from the public OdinVault release repository. */
@Suppress("DEPRECATION")
internal class AppUpdater(private val activity: Activity) {
    private data class Release(val version: String, val url: String, val checksumUrl: String, val size: Long)
    private data class Prepared(val release: Release, val file: File)
    private var latest: Release? = null
    private var prepared: Prepared? = null
    private var busy = false
    private val maxApkBytes = 250L * 1024 * 1024
    private val allowedHosts = setOf("api.github.com", "github.com", "release-assets.githubusercontent.com",
        "objects.githubusercontent.com", "github-releases.githubusercontent.com")
    private val versionPattern = Regex("[0-9]{1,6}\\.[0-9]{1,6}\\.[0-9]{1,6}")

    fun handle(call: io.flutter.plugin.common.MethodCall, result: MethodChannel.Result) {
        if (activity.packageName != "com.odinvault.odinvault_mobile") {
            result.error("preview", "به‌روزرسانی مستقیم در نسخه آزمایشی فعال نیست.", null)
            return
        }
        when (call.method) {
            "check" -> work(result) {
                val installed = installedInfo().versionName ?: error("نسخه نصب‌شده مشخص نیست.")
                val release = findRelease(installed)
                latest = release
                mapOf("installed" to installed, "available" to release?.version, "size" to release?.size)
            }
            "download" -> {
                val release = latest
                if (release == null || call.argument<String>("version") != release.version) {
                    result.error("stale", "ابتدا دوباره نسخه جدید را بررسی کنید.", null)
                    return
                }
                work(result) {
                    prepared = download(release)
                    true
                }
            }
            "install" -> install(result)
            else -> result.notImplemented()
        }
    }

    private fun work(result: MethodChannel.Result, block: () -> Any?) {
        if (busy) {
            result.error("busy", "عملیات به‌روزرسانی در حال اجراست.", null)
            return
        }
        busy = true
        Thread {
            try {
                val value = block()
                activity.runOnUiThread {
                    busy = false
                    if (!activity.isDestroyed) result.success(value)
                }
            } catch (e: Exception) {
                activity.runOnUiThread {
                    busy = false
                    if (!activity.isDestroyed) {
                        val message = if (e is UpdateException) e.message
                            else "اتصال به GitHub یا بررسی فایل ناموفق بود. دوباره تلاش کنید."
                        result.error("update_failed", message, null)
                    }
                }
            }
        }.start()
    }

    private class UpdateException(message: String) : Exception(message)
    private fun requireUpdate(condition: Boolean, message: String) {
        if (!condition) throw UpdateException(message)
    }

    private fun findRelease(installed: String): Release? {
        val json = JSONObject(readText("https://api.github.com/repos/Amindada021/OdinVault/releases/latest", 1024 * 1024))
        requireUpdate(!json.optBoolean("draft") && !json.optBoolean("prerelease"), "نسخه پایدار پیدا نشد.")
        val tag = json.getString("tag_name")
        requireUpdate(tag.startsWith("v") && versionPattern.matches(tag.drop(1)), "برچسب انتشار نامعتبر است.")
        val assets = json.getJSONArray("assets")
        val apkPattern = Regex("OdinVault-Mobile-v([0-9]{1,6}\\.[0-9]{1,6}\\.[0-9]{1,6})\\.apk")
        val apks = (0 until assets.length()).map { assets.getJSONObject(it) }
            .filter { apkPattern.matches(it.optString("name")) }
        requireUpdate(apks.size == 1, "فایل Android در نسخه رسمی یکتا نیست.")
        val apk = apks.single()
        val name = apk.getString("name")
        val version = apkPattern.matchEntire(name)!!.groupValues[1]
        if (!newer(version, installed)) return null
        val checksums = (0 until assets.length()).map { assets.getJSONObject(it) }
            .filter { it.optString("name") == "$name.sha256" }
        requireUpdate(checksums.size == 1, "هش نسخه جدید موجود نیست.")
        val base = "https://github.com/Amindada021/OdinVault/releases/download/$tag/"
        requireUpdate(apk.getString("browser_download_url") == base + name &&
            checksums.single().getString("browser_download_url") == base + name + ".sha256",
            "نشانی فایل انتشار معتبر نیست.")
        val size = apk.getLong("size")
        requireUpdate(size in 1L..maxApkBytes, "حجم فایل به‌روزرسانی معتبر نیست.")
        return Release(version, base + name, base + name + ".sha256", size)
    }

    private fun newer(candidate: String, current: String): Boolean {
        requireUpdate(versionPattern.matches(candidate) && versionPattern.matches(current), "شماره نسخه معتبر نیست.")
        val a = candidate.split('.').map { it.toInt() }
        val b = current.split('.').map { it.toInt() }
        for (i in a.indices) if (a[i] != b[i]) return a[i] > b[i]
        return false
    }

    private fun open(url: String): HttpsURLConnection {
        var next = URL(url)
        repeat(6) {
            requireUpdate(next.protocol == "https" && next.host in allowedHosts &&
                next.userInfo == null && (next.port == -1 || next.port == 443), "مسیر دانلود امن نیست.")
            val conn = next.openConnection() as HttpsURLConnection
            conn.instanceFollowRedirects = false
            conn.connectTimeout = 15000
            conn.readTimeout = 30000
            conn.setRequestProperty("User-Agent", "OdinVault-Android")
            try {
                val status = conn.responseCode
                if (status == 200) return conn
                if (status in setOf(301, 302, 303, 307, 308)) {
                    val location = conn.getHeaderField("Location") ?: throw UpdateException("مسیر دانلود ناقص است.")
                    next = URL(next, location)
                } else throw UpdateException("دریافت اطلاعات از GitHub ناموفق بود (HTTP $status).")
            } catch (e: Exception) {
                conn.disconnect()
                throw e
            }
            conn.disconnect()
        }
        throw UpdateException("تعداد تغییر مسیر بیش از حد مجاز است.")
    }

    private fun readText(url: String, max: Int): String {
        val conn = open(url)
        try {
            conn.inputStream.use { input ->
                val output = ByteArrayOutputStream()
                val buffer = ByteArray(8192)
                while (true) {
                    val n = input.read(buffer)
                    if (n < 0) break
                    requireUpdate(output.size() + n <= max, "حجم اطلاعات انتشار غیرعادی است.")
                    output.write(buffer, 0, n)
                }
                return output.toString("UTF-8")
            }
        } finally { conn.disconnect() }
    }

    private fun download(release: Release): Prepared {
        val name = "OdinVault-Mobile-v${release.version}.apk"
        val checksum = readText(release.checksumUrl, 2048).trim()
        val match = Regex("([a-fA-F0-9]{64})[ \\t]+\\*?" + Regex.escape(name)).matchEntire(checksum)
            ?: throw UpdateException("فایل هش انتشار معتبر نیست.")
        val expected = match.groupValues[1].lowercase()
        val folder = File(activity.cacheDir, "odinvault_update")
        requireUpdate(folder.isDirectory || folder.mkdirs(), "پوشه موقت به‌روزرسانی ایجاد نشد.")
        requireUpdate(folder.usableSpace > release.size + 10 * 1024 * 1024, "فضای خالی کافی برای دریافت نسخه جدید نیست.")
        val file = File.createTempFile("update-", ".apk", folder)
        try {
            val digest = MessageDigest.getInstance("SHA-256")
            val deadline = android.os.SystemClock.elapsedRealtime() + 15 * 60 * 1000L
            val conn = open(release.url)
            try {
                conn.inputStream.use { input ->
                    file.outputStream().use { output ->
                        var received = 0L
                        val buffer = ByteArray(128 * 1024)
                        while (true) {
                            requireUpdate(!activity.isDestroyed && !activity.isFinishing, "دانلود با بسته شدن برنامه متوقف شد.")
                            requireUpdate(android.os.SystemClock.elapsedRealtime() < deadline, "مهلت دانلود تمام شد.")
                            val n = input.read(buffer)
                            if (n < 0) break
                            received += n
                            requireUpdate(received <= release.size, "حجم دریافتی با انتشار مطابقت ندارد.")
                            digest.update(buffer, 0, n)
                            output.write(buffer, 0, n)
                        }
                        requireUpdate(received == release.size, "دانلود کامل نشده است.")
                    }
                }
            } finally { conn.disconnect() }
            requireUpdate(hex(digest.digest()) == expected, "هش فایل با نسخه رسمی مطابقت ندارد.")
            verifyPackage(file, release)
            folder.listFiles()?.filter { it != file && it.isFile }?.forEach { it.delete() }
            return Prepared(release, file)
        } catch (e: Exception) {
            file.delete()
            throw e
        }
    }

    private fun flags() = if (Build.VERSION.SDK_INT >= 28) PackageManager.GET_SIGNING_CERTIFICATES else PackageManager.GET_SIGNATURES
    private fun installedInfo() = activity.packageManager.getPackageInfo(activity.packageName, flags())
    private fun code(info: PackageInfo): Long = if (Build.VERSION.SDK_INT >= 28) info.longVersionCode else info.versionCode.toLong()
    private fun hex(bytes: ByteArray) = bytes.joinToString("") { "%02x".format(it.toInt() and 0xff) }
    private fun signers(info: PackageInfo): Set<String> {
        val signatures = if (Build.VERSION.SDK_INT >= 28) info.signingInfo?.apkContentsSigners else info.signatures
        return signatures?.map { hex(MessageDigest.getInstance("SHA-256").digest(it.toByteArray())) }?.toSet() ?: emptySet()
    }

    private fun verifyPackage(file: File, release: Release) {
        val current = installedInfo()
        val archive = activity.packageManager.getPackageArchiveInfo(file.absolutePath, flags())
            ?: throw UpdateException("فایل APK قابل بررسی نیست.")
        requireUpdate(archive.packageName == activity.packageName && archive.versionName == release.version &&
            code(archive) > code(current) && newer(release.version, current.versionName ?: ""),
            "شناسه یا نسخه APK با برنامه نصب‌شده سازگار نیست.")
        val expected = signers(current)
        requireUpdate(expected.isNotEmpty() && signers(archive) == expected, "امضای APK با برنامه نصب‌شده مطابقت ندارد.")
    }

    private fun install(result: MethodChannel.Result) {
        val update = prepared
        if (busy || update == null || update.release != latest || !update.file.isFile || activity.isFinishing || activity.isDestroyed) {
            result.error("not_ready", "ابتدا فایل نسخه جدید را دریافت کنید.", null)
            return
        }
        try {
            if (Build.VERSION.SDK_INT >= 26 && !activity.packageManager.canRequestPackageInstalls()) {
                activity.startActivity(Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:${activity.packageName}")))
                result.success("permission")
                return
            }
            val uri = FileProvider.getUriForFile(activity, "${activity.packageName}.updates", update.file)
            val intent = Intent(Intent.ACTION_VIEW).setDataAndType(uri, "application/vnd.android.package-archive")
                .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
            activity.startActivity(intent)
            result.success("installer")
        } catch (e: Exception) {
            result.error("install_failed", if (e is UpdateException) e.message else "پنجره نصب Android باز نشد.", null)
        }
    }
}
