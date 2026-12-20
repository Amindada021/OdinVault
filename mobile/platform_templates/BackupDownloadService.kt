package com.odinvault.odinvault_mobile

import android.app.*
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.*
import android.provider.DocumentsContract
import java.io.*
import java.net.HttpURLConnection
import java.net.URL
import java.security.MessageDigest
import org.json.JSONObject

// All queue mutations happen on the application main thread. The worker only
// publishes snapshots and reads the stop request for its own transfer.
class BackupDownloadService : Service() {
    private class Job(val token: String, val args: Intent, val folder: String) {
        @Volatile var stop = ""
        @Volatile var connection: HttpURLConnection? = null
        @Volatile var snapshot: Map<String, Any> = emptyMap()
        val name = args.getStringExtra("fileName") ?: "backup.bak"
        val expected = args.getLongExtra("expectedSize", 0).coerceAtLeast(0)
        var verified = false
        fun publish(state: String, bytes: Long = 0, total: Long = expected, speed: Long = 0, error: String = "") {
            snapshot = mapOf(
                "serverId" to (args.getStringExtra("serverId") ?: ""),
                "backupId" to (args.getStringExtra("backupId") ?: ""),
                "databaseName" to (args.getStringExtra("databaseName") ?: "Database"),
                "token" to token, "state" to state, "fileName" to name,
                "received" to bytes, "total" to total, "speed" to speed, "error" to error,
                "verified" to verified, "updatedAt" to System.currentTimeMillis())
        }
        fun checkStop() { if (stop.isNotEmpty()) throw InterruptedException() }
    }

    companion object {
        private const val CHANNEL = "odinvault_downloads"
        private const val ID = 4102
        private val jobs = linkedMapOf<String, Job>()
        private var active: Job? = null
        private fun store(c: Context) = c.getSharedPreferences("download_history_v2", Context.MODE_PRIVATE)
        private fun hex(bytes: ByteArray) = bytes.joinToString("") { "%02x".format(it) }
        private fun discardPartial(c: Context, job: Job) {
            // Only a private, token-scoped staging file, never the chosen SAF document.
            val part = File(c.noBackupFilesDir, "downloads/" + job.token + ".part")
            runCatching { part.delete() }
            runCatching { File(part.path + ".sha").delete() }
        }

        private fun record(c: Context, job: Job) {
            val prefs = store(c)
            val edit = prefs.edit()
            if (job.snapshot["state"] == "waiting") {
                prefs.getString(job.token, null)?.let { old ->
                    val archived = java.util.UUID.randomUUID().toString()
                    val obj = runCatching { JSONObject(old).put("token", archived) }.getOrNull() ?: return@let
                    edit.putString(archived, obj.toString())
                }
            }
            prefs.all.keys.filter { it !in jobs && it != job.token }
                .sortedByDescending { runCatching { JSONObject(prefs.getString(it, "{}")!!).optLong("updatedAt") }.getOrDefault(0L) }
                .drop(if (job.snapshot["state"] == "waiting") 48 else 49).forEach { edit.remove(it) }
            edit.putString(job.token, JSONObject(job.snapshot).toString()).apply()
        }
        fun history(c: Context): List<Map<String, Any>> {
            val rows = jobs.values.map { it.snapshot }.toMutableList()
            for ((token, raw) in store(c).all) {
                if (token in jobs) continue
                val obj = runCatching { JSONObject(raw as String) }.getOrNull() ?: continue
                val row = obj.keys().asSequence().associateWith { obj.get(it) }.toMutableMap()
                if (obj.optString("state") in listOf("waiting", "paused")) {
                    row["state"] = "interrupted"
                    row["error"] = "برنامه متوقف شد. از صفحه همان بکاپ دوباره دانلود را بزنید."
                }
                rows.add(row)
            }
            return rows.sortedWith(compareByDescending<Map<String, Any>> { it["token"] == active?.token }
                .thenByDescending { jobs.containsKey(it["token"] as? String ?: "") }
                .thenByDescending { (it["updatedAt"] as? Number)?.toLong() ?: 0L })
        }
        fun status(c: Context, token: String) = jobs[token]?.snapshot ?: history(c).find { it["token"] == token }

        fun enqueue(c: Context, args: Intent): String {
            val base = requireNotNull(args.getStringExtra("baseUrl")).trimEnd('/')
            val id = requireNotNull(args.getStringExtra("backupId"))
            val token = hex(MessageDigest.getInstance("SHA-256").digest("$base/$id".toByteArray()))
            val prior = args.getStringExtra("priorToken")
            require(prior == null || prior == token) { "Agent changed" }
            val current = jobs[token]
            if (current != null) {
                if (current.snapshot["state"] == "paused") command(c, token, "resume")
                return token
            }
            val tree = requireNotNull(c.getSharedPreferences("odinvault_files", Context.MODE_PRIVATE).getString("backup_tree", null))
            val job = Job(token, args, tree)
            job.publish("waiting")
            jobs[token] = job
            try {
                record(c, job)
                wake(c)
            } catch (e: RuntimeException) {
                jobs.remove(token)
                job.publish("failed", error = "سرویس دانلود شروع نشد.")
                record(c, job)
                throw e
            }
            return token
        }
        private fun wake(c: Context) {
            // No credentials in the system-delivered service intent.
            val i = Intent(c, BackupDownloadService::class.java)
            checkNotNull(if (Build.VERSION.SDK_INT >= 26) c.startForegroundService(i) else c.startService(i))
        }
        fun command(c: Context, token: String, action: String) {
            val job = jobs[token] ?: return
            if (action == "resume" && job.snapshot["state"] == "paused") {
                wake(c)
                job.stop = ""
                job.publish("waiting")
                return
            }
            if (action != "pause" && action != "cancel") return
            if (job === active) {
                if (job.snapshot["state"] == "saving") return
                job.stop = if (action == "pause") "paused" else "cancelled"
                job.connection?.let { Thread { runCatching { it.disconnect() } }.start() }
            } else {
                if (action == "cancel") {
                    jobs.remove(token)
                    discardPartial(c, job)
                }
                job.publish(if (action == "pause") "paused" else "cancelled",
                    job.snapshot["received"] as? Long ?: 0L)
                record(c, job)
            }
        }
    }

    private val manager by lazy { getSystemService(NOTIFICATION_SERVICE) as NotificationManager }
    override fun onBind(intent: Intent?): IBinder? = null
    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == "cancel") {
            command(this, intent.getStringExtra("token") ?: "", "cancel")
        }
        if (Build.VERSION.SDK_INT >= 26) manager.createNotificationChannel(
            NotificationChannel(CHANNEL, "دانلود بکاپ", NotificationManager.IMPORTANCE_LOW))
        pump()
        return START_NOT_STICKY
    }

    @Volatile private var expired = false

    override fun onTimeout(startId: Int, fgsType: Int) {
        expired = true
        jobs.values.toList().forEach {
            if (it === active) it.stop = "paused"
            command(this, it.token, "pause")
        }
        stopForeground(STOP_FOREGROUND_REMOVE)
        stopSelf()
    }

    private fun pump() {
        if (active != null) return
        val job = jobs.values.firstOrNull { it.snapshot["state"] == "waiting" }
        if (job == null) {
            stopForeground(STOP_FOREGROUND_REMOVE)
            stopSelf()
            return
        }
        active = job
        job.publish("starting")
        try {
            startForeground(ID, notification(job, "آماده‌سازی دانلود"))
        } catch (_: RuntimeException) {
            active = null
            for (item in jobs.values.toList()) {
                if (item.snapshot["state"] == "paused") continue
                jobs.remove(item.token)
                item.publish("failed", error = "شروع دانلود مجاز نیست. برنامه را باز کنید و دوباره تلاش کنید.")
                record(this, item)
            }
            stopSelf()
            return
        }
        Thread {
            val part = File(noBackupFilesDir, "downloads").resolve(job.token + ".part")
            var state = "complete"
            var error = ""
            try {
                val directory = requireNotNull(part.parentFile)
                if (!directory.isDirectory && !directory.mkdirs()) throw IOException()
                transfer(job, part)
            } catch (e: Exception) {
                state = job.stop.ifEmpty { "failed" }
                error = when {
                    state != "failed" -> ""
                    e is TransferError -> e.message ?: ""
                    e is javax.net.ssl.SSLException -> "ارتباط امن برقرار نشد. گواهی سرور را بررسی کنید."
                    e is SecurityException -> "مجوز پوشه مقصد را بررسی کنید."
                    else -> "انتقال ناموفق بود. اتصال و فضای مقصد را بررسی کنید."
                }
            }
            val received = if (state == "complete") job.snapshot["total"] as Long else part.length()
            if (state == "cancelled") discardPartial(this, job)
            Handler(Looper.getMainLooper()).post {
                job.publish(state, received, job.snapshot["total"] as Long, error = error)
                if (state != "paused") jobs.remove(job.token)
                record(this, job)
                active = null
                if (expired && jobs.values.any { it.snapshot["state"] == "waiting" }) {
                    runCatching { wake(applicationContext) }
                }
                if (state == "complete" || state == "failed") {
                    val title = if (state == "failed") "دانلود ناموفق بود" else if (job.verified)
                        "بکاپ ذخیره شد • SHA-256 تأیید شد" else "ذخیره شد • بدون هش سرور"
                    runCatching { manager.notify(ID + 1, builder().setContentTitle(title).setAutoCancel(true).build()) }
                }
                if (!expired) pump()
            }
        }.start()
    }

    private class TransferError(message: String) : Exception(message)
    private fun transfer(job: Job, part: File) {
        var attempt = 0
        while (true) {
            job.checkStop()
            try {
                receive(job, part)
                break
            } catch (e: IOException) {
                job.checkStop()
                if (e is javax.net.ssl.SSLException || attempt >= 3) throw e
                job.connection?.disconnect()
                job.connection = null
                progress(job, "retrying", part.length(), job.expected)
                repeat(10 shl attempt) { Thread.sleep(250); job.checkStop() }
                attempt++
            } finally {
                job.connection?.disconnect()
                job.connection = null
            }
        }
        job.checkStop()
        val total = part.length()
        progress(job, "saving", total, total)
        job.checkStop()
        val tree = Uri.parse(job.folder)
        val db = safeName(job.args.getStringExtra("databaseName") ?: "Database")
        val agent = safeName(job.args.getStringExtra("agentName") ?: "Agent").take(40)
        val stem = safeName(job.name).let { if (it.endsWith(".bak", true)) it.dropLast(4) else it }
        val fileName = safeName(agent + "__" + stem).take(115) + ".bak"
        val selected = DocumentsContract.buildDocumentUriUsingTree(tree, DocumentsContract.getTreeDocumentId(tree))
        val selectedName = contentResolver.query(selected, arrayOf(DocumentsContract.Document.COLUMN_DISPLAY_NAME),
            null, null, null)?.use { if (it.moveToFirst()) it.getString(0) else null }
        val root = if (selectedName == "OdinVault") selected else directory(tree, selected, "OdinVault")
        val folder = directory(tree, root, db)
        val target = requireNotNull(DocumentsContract.createDocument(contentResolver, folder,
            "application/octet-stream", uniqueName(tree, folder, fileName)))
        try {
            requireNotNull(contentResolver.openOutputStream(target, "w")).use { out ->
                part.inputStream().use { input ->
                    val buffer = ByteArray(256 * 1024)
                    var written = 0L
                    while (true) {
                        job.checkStop()
                        val n = input.read(buffer)
                        if (n < 0) break
                        out.write(buffer, 0, n)
                        written += n
                    }
                    check(written == total)
                }
            }
        } catch (e: Exception) {
            runCatching { DocumentsContract.deleteDocument(contentResolver, target) }
            throw e
        }
        part.delete()
        File(part.path + ".sha").delete()
    }

    private fun receive(job: Job, part: File) {
        job.verified = false
        val base = requireNotNull(job.args.getStringExtra("baseUrl")).trimEnd('/')
        val id = job.args.getStringExtra("backupId")
        val marker = File(part.path + ".sha")
        val previous = if (marker.exists()) marker.readText().trim() else ""
        // Without a validator a partial file could belong to an older backup.
        val offset = if (previous.matches(Regex("[a-f0-9]{64}")) || previous.startsWith("date:")) part.length() else 0L
        val url = URL("$base/api/backups/$id/download")
        require(url.protocol in listOf("https", "http") && url.userInfo == null && url.query == null && url.ref == null)
        val c = url.openConnection() as HttpURLConnection
        job.connection = c
        c.instanceFollowRedirects = false
        c.connectTimeout = 15000
        c.readTimeout = 180000
        c.setRequestProperty("Accept-Encoding", "identity")
        c.setRequestProperty("X-OdinVault-Want-SHA256", "1")
        job.args.getStringExtra("apiKey")?.takeIf { it.isNotEmpty() }?.let { c.setRequestProperty("X-OdinVault-Key", it) }
        if (offset > 0) c.setRequestProperty("Range", "bytes=$offset-")
        val code = c.responseCode
        if (code in listOf(408, 429, 500, 502, 503, 504)) throw IOException()
        when (code) {
            401, 403 -> throw TransferError("کلید یا دسترسی Agent را بررسی کنید.")
            404 -> throw TransferError("فایل بکاپ روی Agent در دسترس نیست.")
            200, 206, 416 -> Unit
            else -> throw TransferError("پاسخ سرور HTTP $code")
        }
        val hash = c.getHeaderField("X-OdinVault-SHA256")?.trim()?.lowercase()
        if (hash != null && !hash.matches(Regex("[a-f0-9]{64}"))) throw TransferError("هش سرور معتبر نیست.")
        val validator = hash ?: c.getHeaderField("Last-Modified")?.let { "date:$it" }
        val range = c.getHeaderField("Content-Range") ?: ""
        if (hash == null && previous.matches(Regex("[a-f0-9]{64}"))) {
            throw TransferError("هش مورد انتظار از سرور دریافت نشد.")
        }
        if (code != 200 && (offset == 0L || validator != previous ||
                (code == 206 && !range.startsWith("bytes $offset-")) ||
                (code == 416 && range != "bytes */$offset"))) {
            marker.delete()
            throw IOException()
        }
        if (code == 206) {
            val end = range.substringAfter('-').substringBefore('/').toLongOrNull()
            val length = range.substringAfter('/').toLongOrNull()
            if (end == null || length == null || end < offset || end != length - 1 ||
                (c.contentLengthLong >= 0 && c.contentLengthLong != length - offset)) {
                marker.delete()
                throw IOException()
            }
        }
        val total = if (code == 200) c.contentLengthLong.takeIf { it > 0 } ?: job.expected
            else range.substringAfter('/').toLongOrNull() ?: throw TransferError("بازه دانلود نامعتبر است.")
        if (job.expected > 0 && total != job.expected) throw TransferError("اندازه بکاپ تغییر کرده است.")
        if (code != 416) {
            job.checkStop()
            var received = if (code == 206) offset else 0L
            RandomAccessFile(part, "rw").use { out ->
                if (received == 0L) {
                    out.setLength(0)
                    marker.writeText(validator ?: "")
                }
                out.seek(received)
                var lastBytes = received
                var last = SystemClock.elapsedRealtime()
                progress(job, "downloading", received, total)
                c.inputStream.use { input ->
                    val buffer = ByteArray(256 * 1024)
                    while (true) {
                        job.checkStop()
                        val count = input.read(buffer)
                        if (count < 0) break
                        received += count
                        if (total > 0 && received > total) throw TransferError("اندازه فایل بیشتر از مقدار اعلام‌شده است.")
                        out.write(buffer, 0, count)
                        val now = SystemClock.elapsedRealtime()
                        if (now - last >= 1000) {
                            progress(job, "downloading", received, total, (received - lastBytes) * 1000 / (now - last))
                            last = now
                            lastBytes = received
                        }
                    }
                }
            }
        }
        if (part.length() == 0L || (total > 0 && part.length() != total)) throw EOFException()
        if (hash != null) {
            progress(job, "checking", part.length(), part.length())
            val digest = MessageDigest.getInstance("SHA-256")
            part.inputStream().use { input ->
                val buffer = ByteArray(256 * 1024)
                while (true) {
                    job.checkStop()
                    val count = input.read(buffer)
                    if (count < 0) break
                    digest.update(buffer, 0, count)
                }
            }
            if (hex(digest.digest()) != hash) {
                marker.delete()
                throw TransferError("هش SHA-256 یکسان نیست. فایل تحویل داده نشد.")
            }
            job.verified = true
        } else if (total <= 0) throw TransferError("اندازه و هش بکاپ نامشخص است.")
    }

    private fun progress(job: Job, state: String, bytes: Long, total: Long, speed: Long = 0) {
        job.publish(state, bytes, total, speed)
        val title = when (state) {
            "saving" -> "ذخیره بکاپ"
            "checking" -> "بررسی SHA-256"
            "retrying" -> "تلاش مجدد برای اتصال"
            else -> "دانلود بکاپ"
        }
        if (!expired) runCatching { manager.notify(ID, notification(job, title)) }
    }

    @Suppress("DEPRECATION")
    private fun builder(): Notification.Builder = (if (Build.VERSION.SDK_INT >= 26)
        Notification.Builder(this, CHANNEL) else Notification.Builder(this))
        .setSmallIcon(android.R.drawable.stat_sys_download)
        .setVisibility(Notification.VISIBILITY_SECRET)

    private fun notification(job: Job, title: String): Notification {
        val size = job.snapshot["total"] as Long
        val bytes = job.snapshot["received"] as Long
        val percent = if (size > 0) (bytes * 100 / size).coerceIn(0, 100).toInt() else 0
        val b = builder().setContentTitle(title).setOnlyAlertOnce(true).setOngoing(true)
            .setContentText(if (size > 0) "$percent٪" else "در حال آماده‌سازی")
            .setProgress(100, percent, size <= 0)
        if (job.snapshot["state"] != "saving") {
            val cancel = Intent(this, BackupDownloadService::class.java).setAction("cancel")
                .setData(Uri.parse("odinvault:cancel/" + job.token)).putExtra("token", job.token)
            val pi = PendingIntent.getService(this, ID, cancel, PendingIntent.FLAG_IMMUTABLE)
            b.addAction(Notification.Action.Builder(null, "لغو دانلود", pi).build())
        }
        return b.build()
    }
    private fun safeName(v:String)=v.map{if(it<' '||it in "\\/:*?\"<>|")'_' else it}.joinToString("").trim().trim('.').take(120).ifEmpty{"backup"}
    private fun directory(tree:Uri,parent:Uri,name:String):Uri{val children=DocumentsContract.buildChildDocumentsUriUsingTree(tree,DocumentsContract.getDocumentId(parent));contentResolver.query(children,arrayOf(DocumentsContract.Document.COLUMN_DOCUMENT_ID,DocumentsContract.Document.COLUMN_DISPLAY_NAME,DocumentsContract.Document.COLUMN_MIME_TYPE),null,null,null)?.use{c->while(c.moveToNext())if(c.getString(1)==name&&c.getString(2)==DocumentsContract.Document.MIME_TYPE_DIR)return DocumentsContract.buildDocumentUriUsingTree(tree,c.getString(0))};return requireNotNull(DocumentsContract.createDocument(contentResolver,parent,DocumentsContract.Document.MIME_TYPE_DIR,name))}
    private fun uniqueName(tree:Uri,parent:Uri,name:String):String{val children=DocumentsContract.buildChildDocumentsUriUsingTree(tree,DocumentsContract.getDocumentId(parent));val names=mutableSetOf<String>();contentResolver.query(children,arrayOf(DocumentsContract.Document.COLUMN_DISPLAY_NAME),null,null,null)?.use{c->while(c.moveToNext())names.add(c.getString(0))};if(!names.contains(name))return name;val dot=name.lastIndexOf('.');val stem=if(dot>0)name.substring(0,dot)else name;val ext=if(dot>0)name.substring(dot)else "";var i=2;while(names.contains("$stem ($i)$ext"))i++;return "$stem ($i)$ext"}
}
