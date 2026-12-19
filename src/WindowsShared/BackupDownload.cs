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

    internal static async Task SaveAsync(HttpClient client, Func<string> key, Guid id, long? expected)
    {
        if (busy)
        {
            MessageBox.Show("ابتدا دانلود جاری را تمام یا لغو کنید.", "OdinVault");
            return;
        }

        busy = true;
        string? temporary = null;
        try
        {
            using var picker = new SaveFileDialog
            {
                Title = "ذخیره بکاپ در فایل جدید",
                Filter = "SQL Server backup (*.bak)|*.bak",
                FileName = $"OdinVault-{id:D}.bak",
                OverwritePrompt = false,
                RestoreDirectory = true
            };
            if (picker.ShowDialog() != DialogResult.OK) return;
            if (File.Exists(picker.FileName) || !string.Equals(Path.GetExtension(picker.FileName), ".bak", StringComparison.OrdinalIgnoreCase))
                throw new IOException("نام تازه‌ای با پسوند bak انتخاب کنید. فایل موجود جایگزین نمی‌شود.");

            using var cancellation = new CancellationTokenSource();
            var token = cancellation.Token;
            using var form = new Form
            {
                Text = "دانلود بکاپ • OdinVault", Width = 530, Height = 190,
                StartPosition = FormStartPosition.CenterScreen, ControlBox = false,
                RightToLeft = RightToLeft.Yes, FormBorderStyle = FormBorderStyle.FixedDialog
            };
            var status = new Label { Dock = DockStyle.Top, Height = 54, Text = "آماده‌سازی فایل و هش در Agent…" };
            var bar = new ProgressBar { Dock = DockStyle.Top, Style = ProgressBarStyle.Marquee };
            var cancel = new Button { Dock = DockStyle.Bottom, Text = "لغو دانلود", Height = 40 };
            cancel.Click += (_, _) => { cancel.Enabled = false; cancellation.Cancel(); };
            form.Controls.Add(bar);
            form.Controls.Add(status);
            form.Controls.Add(cancel);
            form.Show();

            using var request = new HttpRequestMessage(HttpMethod.Get, $"api/backups/{id:D}/download");
            request.Headers.Add("X-OdinVault-Key", key());
            request.Headers.Add("X-OdinVault-Want-SHA256", "1");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            if (response.StatusCode != System.Net.HttpStatusCode.OK)
                throw new IOException("پاسخ کامل فایل دریافت نشد.");
            var hash = response.Headers.TryGetValues("X-OdinVault-SHA256", out var hashes)
                ? hashes.Single().Trim() : null;
            var size = response.Content.Headers.ContentLength ?? expected;
            if (expected is > 0 && size != expected) throw new IOException("حجم بکاپ در سرور تغییر کرده است.");
            if (hash == null && size is not > 0) throw new IOException("حجم و هش فایل مشخص نیست.");
            var pending = picker.FileName + "." + Guid.NewGuid().ToString("N") + ".part";
            await using var input = await response.Content.ReadAsStreamAsync(token);
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true))
            {
                temporary = pending;
                var clock = Stopwatch.StartNew();
                long bytes = 0, last = -300;
                var buffer = new byte[262144];
                if (size > 0) bar.Style = ProgressBarStyle.Continuous;
                while (true)
                {
                    int n = await input.ReadAsync(buffer, token);
                    if (n == 0) break;
                    bytes += n;
                    if (size > 0 && bytes > size) throw new IOException("حجم دریافتی بیش از مقدار اعلام‌شده است.");
                    digest.AppendData(buffer, 0, n);
                    await output.WriteAsync(buffer.AsMemory(0, n), token);
                    if (clock.ElapsedMilliseconds - last < 250) continue;
                    last = clock.ElapsedMilliseconds;
                    var rate = bytes / Math.Max(0.1, clock.Elapsed.TotalSeconds);
                    status.Text = $"{bytes / 1048576d:N1} MB • {rate / 1048576d:N1} MB/s";
                    if (size is > 0)
                    {
                        bar.Value = (int)(100d * bytes / size.Value);
                        status.Text += $" • {bar.Value}٪ • حدود {Math.Ceiling((size.Value - bytes) / rate):N0} ثانیه";
                    }
                }
                if (bytes == 0 || size > 0 && bytes != size) throw new IOException("فایل ناقص است.");
            }

            if (hash != null && !string.Equals(Convert.ToHexString(digest.GetHashAndReset()), hash, StringComparison.OrdinalIgnoreCase))
                throw new IOException("هش فایل با مقدار Agent یکسان نیست.");
            token.ThrowIfCancellationRequested();
            File.Move(pending, picker.FileName, overwrite: false);
            temporary = null;
            form.Close();
            MessageBox.Show(hash == null ? "فایل ذخیره شد. Agent هش ارائه نکرد." : "فایل ذخیره و SHA-256 تأیید شد.", "OdinVault");
        }
        catch (OperationCanceledException) { MessageBox.Show("دانلود متوقف شد.", "OdinVault"); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "دانلود بکاپ ناموفق بود"); }
        finally
        {
            busy = false;
            if (temporary != null)
            {
                try { File.Delete(temporary); }
                catch { MessageBox.Show("فایل ناقص در پوشه مقصد باقی مانده است.", "OdinVault"); }
            }
        }
    }
}
