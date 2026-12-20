using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows.Forms;

namespace OdinVault.WindowsShared;

internal static class BackupDownload
{
    // One foreground export at a time per Manager process.
    private static bool busy;

    internal static async Task SaveAsync(HttpClient client, Func<string> key, Guid id, long? expected, bool english)
    {
        string T(string fa, string en) => english ? en : fa;
        if (busy)
        {
            MessageBox.Show(T("ابتدا دانلود جاری را تمام یا لغو کنید.", "Finish or cancel the current download first."), "OdinVault");
            return;
        }

        busy = true;
        string? temporary = null;
        bool cancelledByUser = false, completed = false;
        try
        {
            using var picker = new SaveFileDialog
            {
                Title = T("ذخیره بکاپ در فایل جدید", "Save backup to a new file"),
                Filter = "SQL Server backup (*.bak)|*.bak",
                FileName = $"OdinVault-{id:D}.bak",
                OverwritePrompt = false,
                RestoreDirectory = true
            };
            if (picker.ShowDialog() != DialogResult.OK) return;
            if (File.Exists(picker.FileName) || !string.Equals(Path.GetExtension(picker.FileName), ".bak", StringComparison.OrdinalIgnoreCase))
                throw new IOException(T("نام تازه‌ای با پسوند bak انتخاب کنید. فایل موجود جایگزین نمی‌شود.", "Select a new .bak file. Existing files are never replaced."));

            using var cancellation = new CancellationTokenSource();
            var token = cancellation.Token;
            using var form = new Form
            {
                Text = T("دانلود بکاپ • OdinVault", "Download backup • OdinVault"), Width = 530, Height = 190,
                StartPosition = FormStartPosition.CenterScreen, ControlBox = false,
                RightToLeft = english ? RightToLeft.No : RightToLeft.Yes, AutoScaleMode = AutoScaleMode.Dpi, FormBorderStyle = FormBorderStyle.FixedDialog
            };
            var status = new Label { Dock = DockStyle.Top, Height = 54, Text = T("آماده‌سازی فایل و هش در Agent…", "Preparing the file and its hash…") };
            var bar = new ProgressBar { Dock = DockStyle.Top, Style = ProgressBarStyle.Marquee };
            var cancel = new Button { Dock = DockStyle.Bottom, Text = T("لغو دانلود", "Cancel download"), Height = 40 };
            cancel.Click += (_, _) => { cancel.Enabled = false; cancelledByUser = true; cancellation.Cancel(); };
            form.Controls.Add(bar);
            form.Controls.Add(status);
            form.Controls.Add(cancel);
            form.FormClosing += (_, e) =>
            {
                if (e.CloseReason != CloseReason.UserClosing || completed) return;
                cancelledByUser = true;
                cancellation.Cancel();
                e.Cancel = true;
            };
            form.Show();

            using var request = new HttpRequestMessage(HttpMethod.Get, $"api/backups/{id:D}/download");
            request.Headers.Add("X-OdinVault-Key", key());
            request.Headers.Add("X-OdinVault-Want-SHA256", "1");
            cancellation.CancelAfter(TimeSpan.FromMinutes(10));
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            if (response.StatusCode != System.Net.HttpStatusCode.OK)
                throw new IOException(T("پاسخ کامل فایل دریافت نشد.", "The server did not send the complete file."));
            var hash = response.Headers.TryGetValues("X-OdinVault-SHA256", out var hashes)
                ? hashes.Single().Trim() : null;
            var size = response.Content.Headers.ContentLength ?? expected;
            if (expected is > 0 && size != expected) throw new IOException(T("حجم بکاپ در سرور تغییر کرده است.", "The backup size has changed on the server."));
            if (hash == null && size is not > 0) throw new IOException(T("حجم و هش فایل مشخص نیست.", "The file size and hash are both missing."));
            var pending = picker.FileName + "." + Guid.NewGuid().ToString("N") + ".part";
            await using var input = await response.Content.ReadAsStreamAsync(token);
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true))
            {
                temporary = pending;
                var clock = Stopwatch.StartNew();
                long bytes = 0, last = -300;
                cancellation.CancelAfter(TimeSpan.FromMinutes(3));
                var buffer = new byte[262144];
                if (size > 0) bar.Style = ProgressBarStyle.Continuous;
                while (true)
                {
                    int n = await input.ReadAsync(buffer, token);
                    if (n == 0) break;
                    bytes += n;
                    if (size > 0 && bytes > size) throw new IOException(T("حجم دریافتی بیش از مقدار اعلام‌شده است.", "Received more data than expected."));
                    digest.AppendData(buffer, 0, n);
                    await output.WriteAsync(buffer.AsMemory(0, n), token);
                    if (clock.ElapsedMilliseconds - last < 250) continue;
                    last = clock.ElapsedMilliseconds;
                    cancellation.CancelAfter(TimeSpan.FromMinutes(3));
                    var rate = bytes / Math.Max(0.1, clock.Elapsed.TotalSeconds);
                    status.Text = $"{bytes / 1048576d:N1} MB • {rate / 1048576d:N1} MB/s";
                    if (size is > 0)
                    {
                        bar.Value = (int)(100d * bytes / size.Value);
                        var seconds = Math.Ceiling((size.Value - bytes) / rate);
                        status.Text += english ? $" • {bar.Value}% • about {seconds:N0} s" : $" • {bar.Value}٪ • حدود {seconds:N0} ثانیه";
                    }
                }
                if (bytes == 0 || size > 0 && bytes != size) throw new IOException(T("فایل ناقص است.", "Incomplete backup file."));
            }

            cancellation.CancelAfter(Timeout.InfiniteTimeSpan);
            if (hash != null && !string.Equals(Convert.ToHexString(digest.GetHashAndReset()), hash, StringComparison.OrdinalIgnoreCase))
                throw new IOException(T("هش فایل با مقدار Agent یکسان نیست.", "The backup hash does not match the Agent."));
            token.ThrowIfCancellationRequested();
            File.Move(pending, picker.FileName, overwrite: false);
            temporary = null;
            completed = true;
            form.Close();
            MessageBox.Show(hash == null ? T("فایل ذخیره شد. Agent هش ارائه نکرد.", "File saved. The Agent supplied no hash.") : T("فایل ذخیره و SHA-256 تأیید شد.", "File saved and SHA-256 verified."), "OdinVault");
        }
        catch (OperationCanceledException) { MessageBox.Show(cancelledByUser ? T("دانلود لغو شد.", "Download cancelled.") : T("مهلت دانلود تمام شد. اتصال را بررسی و دوباره تلاش کنید.", "Download timed out. Check your connection and retry."), "OdinVault"); }
        catch (Exception ex) { MessageBox.Show(ex.Message, T("دانلود بکاپ ناموفق بود", "Backup download failed")); }
        finally
        {
            busy = false;
            if (temporary != null)
            {
                try { File.Delete(temporary); }
                catch { MessageBox.Show(T("فایل ناقص در پوشه مقصد باقی مانده است.", "A partial file remains in the destination folder."), "OdinVault"); }
            }
        }
    }
}
