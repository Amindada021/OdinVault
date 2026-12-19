using Microsoft.Win32;
using System.Diagnostics;

namespace OdinVault.Manager;

internal sealed class SetupWizard : Form
{
    private readonly AgentApiClient api;
    private readonly bool dark;
    private readonly Label heading = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight };
    private readonly Label message = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight, AutoEllipsis = true };
    private readonly FlowLayoutPanel body = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
    private readonly Button next = ActionButton("ادامه");
    private readonly Button back = ActionButton("قبلی");
    private readonly Button later = ActionButton("بعداً");
    private readonly ComboBox existing = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox host = new() { Text = "localhost", RightToLeft = RightToLeft.No };
    private readonly TextBox login = new() { RightToLeft = RightToLeft.No, PlaceholderText = "SQL login" };
    private readonly TextBox password = new() { RightToLeft = RightToLeft.No, UseSystemPasswordChar = true };
    private readonly CheckBox integrated = new() { Text = "ورود با حساب ویندوز سرویس بکاپ", Checked = true, AutoSize = true };
    private readonly CheckBox trust = new() { Text = "پیشرفته • اعتماد به گواهی SQL بدون بررسی زنجیره", AutoSize = true };
    private readonly ComboBox names = new() { DropDownStyle = ComboBoxStyle.DropDownList, RightToLeft = RightToLeft.No };
    private readonly TextBox folder = new() { RightToLeft = RightToLeft.No };
    private readonly ScheduleEditor schedule = new() { Height = 190 };
    private readonly NumericUpDown keep = new() { Minimum = 1, Maximum = 1000, Value = 7 };
    private readonly TextBox address = new() { RightToLeft = RightToLeft.No };
    private readonly TextBox key = new() { RightToLeft = RightToLeft.No, ReadOnly = true, UseSystemPasswordChar = true };
    private IReadOnlyList<DatabaseResponse> databases = [];
    private DatabaseResponse? selected;
    internal static string LocalFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "OdinVault", "storage");
    private bool remote;
    private string? testedUrl;
    private string mobileSummary = "اتصال گوشی تنظیم نشد.";
    private string backupSummary = "بکاپ جدیدی درخواست نشد.";
    private int step;
    private bool working;
    private bool ready;
    private bool tested;
    private readonly CancellationTokenSource lifetime = new();
    internal bool OpenHistory { get; private set; }

    internal SetupWizard(AgentApiClient api, bool dark)
    {
        this.api = api;
        this.dark = dark;
        Text = "OdinVault   •   راه‌اندازی و عیب‌یابی";
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 10.5f);
        RightToLeft = RightToLeft.Yes;
        ClientSize = new Size(770, 650);
        MinimumSize = new Size(500, 410);
        MinimizeBox = false;
        BackColor = dark ? Color.FromArgb(21, 32, 49) : Color.White;
        ForeColor = dark ? Color.WhiteSmoke : Color.FromArgb(24, 42, 63);
        heading.Font = new Font(Font.FontFamily, 16, FontStyle.Bold);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(22, 8, 22, 14) };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 66));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 80));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, AutoScroll = true };
        buttons.Controls.AddRange([next, back, later]);
        layout.Controls.Add(heading, 0, 0);
        layout.Controls.Add(body, 0, 1);
        layout.Controls.Add(message, 0, 2);
        layout.Controls.Add(buttons, 0, 3);
        Controls.Add(layout);
        next.BackColor = Color.FromArgb(22, 93, 181);
        next.ForeColor = Color.White;
        next.Click += async (_, _) => await Guard(Advance);
        back.Click += (_, _) => Render(step switch { 2 => 1, 3 => 0, _ => step - 1 });
        later.Click += (_, _) => Close();
        integrated.CheckedChanged += (_, _) => login.Enabled = password.Enabled = !integrated.Checked;
        login.Enabled = password.Enabled = false;
        existing.SelectedIndexChanged += (_, _) => next.Text = existing.SelectedIndex > 0 ? "بررسی اتصال" : "اتصال به SQL Server";
        address.TextChanged += (_, _) => testedUrl = null;
        Deactivate += (_, _) => key.UseSystemPasswordChar = true;
        FormClosing += (_, e) =>
        {
            if (working && step == 2 && e.CloseReason == CloseReason.UserClosing) { Status("لطفاً تا پایان درخواست ثبت صبر کنید."); e.Cancel = true; }
            if (working && tested && step == 3 && e.CloseReason == CloseReason.UserClosing)
                e.Cancel = MessageBox.Show(this, "بستن راهنما بکاپ سرور را لغو نمی‌کند. بعداً تاریخچه را بررسی کنید. خارج می‌شوید؟",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes;
        };
        FormClosed += (_, _) => { lifetime.Cancel(); password.Clear(); key.Clear(); };
        body.SizeChanged += (_, _) => FitFields();
        Shown += async (_, _) =>
        {
            var area = Screen.FromControl(this).WorkingArea;
            Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
            CenterToParent();
            Render(0);
            await Guard(CheckAgent);
        };
        LoadSqlInstances();
    }

    private static Button ActionButton(string caption) => new()
    {
        Text = caption, AutoSize = true, MinimumSize = new Size(96, 42),
        FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, Padding = new Padding(8, 3, 8, 3)
    };

    private void FitFields()
    {
        var width = Math.Max(280, body.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 24);
        foreach (Control control in body.Controls)
        {
            if (control is Label) control.MaximumSize = new Size(width, 0);
            else if (control is TextBoxBase or ComboBox or ScheduleEditor) control.Width = width;
        }
    }

    private void Explain(string text, Control? field = null)
    {
        body.Controls.Add(new Label { Text = text, AutoSize = true, Margin = new Padding(4, 10, 4, 5) });
        if (field == null) return;
        field.AccessibleName = text;
        field.Margin = new Padding(4, 2, 4, 9);
        body.Controls.Add(field);
    }

    private void Option(string caption, Func<Task> onClick)
    {
        var button = ActionButton(caption);
        button.Click += async (_, _) => await Guard(onClick);
        body.Controls.Add(button);
    }

    private void LoadSqlInstances()
    {
        host.Items.Add("localhost");
        try
        {
            using var instances = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Microsoft SQL Server\Instance Names\SQL");
            foreach (var name in instances?.GetValueNames() ?? [])
                if (!name.Equals("MSSQLSERVER", StringComparison.OrdinalIgnoreCase)) host.Items.Add(@"localhost\" + name);
            if (host.Items.Count == 2 && instances?.GetValue("MSSQLSERVER") == null) host.SelectedIndex = 1;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
    }

    private async Task Guard(Func<Task> action)
    {
        if (working) return;
        working = true;
        body.Enabled = back.Enabled = next.Enabled = false;
        Status("در حال بررسی…");
        try { await action(); }
        catch (Exception ex) when (!lifetime.IsCancellationRequested)
        {
            Status(Guidance(ex), true);
        }
        catch (Exception) when (lifetime.IsCancellationRequested) { }
        finally
        {
            working = false;
            if (!IsDisposed)
            {
                body.Enabled = next.Enabled = true;
                back.Enabled = step is 1 or 2 or 3;
                if (step == 0 && !ready) next.Text = "بررسی دوباره";
            }
        }
    }

    internal static string Guidance(Exception error)
    {
        var text = error.Message;
        string tip = error switch
        {
            System.ComponentModel.Win32Exception { NativeErrorCode: 1223 } => "اجازه شروع سرویس داده نشد. در صورت نیاز از مدیر ویندوز کمک بگیرید.",
            FileNotFoundException or UnauthorizedAccessException => "دسترسی حساب ویندوز به پوشه و کلید سرویس را بررسی کنید.",
            OperationCanceledException => "پاسخ به‌موقع نرسید. وضعیت سرویس و اینترنت را بررسی کنید.",
            HttpRequestException => "سرویس OdinVaultAgent و دسترسی محلی به پورت 5188 را بررسی کنید.",
            _ when text.Contains("certificate", StringComparison.OrdinalIgnoreCase) => "نام سرور و اعتبار گواهی SQL را بررسی کنید.",
            _ when text.Contains("login", StringComparison.OrdinalIgnoreCase) => "نام کاربری و رمز یا دسترسی حساب سرویس به SQL را بررسی کنید.",
            _ when text.Contains("directory", StringComparison.OrdinalIgnoreCase) || text.Contains("denied", StringComparison.OrdinalIgnoreCase) => "پوشه باید برای حساب سرویس SQL و سرویس بکاپ قابل نوشتن باشد.",
            _ when text.Contains("کلید Agent") => "ابتدا سرویس بکاپ را اجرا و مجوز خواندن کلید را بررسی کنید.",
            _ when text.Contains("key", StringComparison.OrdinalIgnoreCase) || text.Contains("401") => "کلید مدیریت باید با کلید سرویس همین رایانه برابر باشد.",
            _ => "از راه‌اندازی و عیب‌یابی، اتصال و دسترسی‌ها را دوباره بررسی کنید."
        };
        return $"{tip}\r\n{text}";
    }

    private void Status(string text, bool failure = false)
    {
        if (IsDisposed) return;
        message.Text = text;
        message.ForeColor = failure ? dark ? Color.LightSalmon : Color.Firebrick : ForeColor;
    }

    private async Task CheckAgent()
    {
        ready = false;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        databases = await api.GetDatabasesAsync(limit.Token);
        if (IsDisposed) return;
        existing.Items.Clear();
        existing.Items.Add("اتصال جدید");
        foreach (var item in databases) existing.Items.Add($"{item.Name}   •   {item.Host} / {item.DatabaseName}");
        var index = databases.ToList().FindIndex(x => x.Id == selected?.Id);
        existing.SelectedIndex = index >= 0 ? index + 1 : databases.Count > 0 ? 1 : 0;
        ready = true;
        Render(0);
        Status($"سرویس پاسخ داد و دسترسی مدیریت تأیید شد. تعداد دیتابیس‌های ثبت‌شده • {databases.Count}");
    }

    private async Task StartAgent()
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"), "start OdinVaultAgent")
        {
            UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden
        });
        if (process != null)
        {
            await process.WaitForExitAsync(lifetime.Token);
            if (process.ExitCode == 1058)
                throw new InvalidOperationException("سرویس غیرفعال است. نوع شروع OdinVaultAgent را در Services ویندوز بررسی کنید.");
        }
        for (var i = 0; i < 6; i++)
        {
            await Task.Delay(1000, lifetime.Token);
            try { await CheckAgent(); return; }
            catch (HttpRequestException) when (i < 5) { }
            catch (InvalidOperationException) when (i < 5) { }
        }
    }

    private void Render(int page)
    {
        step = page;
        body.SuspendLayout();
        try
        {
            foreach (var old in body.Controls.Cast<Control>().Where(x => x is Label or Button).ToArray())
                old.Dispose();
            body.Controls.Clear();
            body.AutoScrollPosition = Point.Empty;
            Status("");
            back.Enabled = !working && page is 1 or 2 or 3;
            later.Text = page == 5 ? "بستن" : "ادامه در فرصتی دیگر";
            var titles = new[] { "سرویس بکاپ", "انتخاب سرور", "دیتابیس و محل ذخیره", "اولین بکاپ", "اتصال گوشی • اختیاری", "نتیجه راه‌اندازی" };
            heading.Text = $"{page + 1} از ۶     {titles[page]}";
            switch (page)
            {
                case 0:
                    Explain("پنجره مدیریت روی این رایانه اجرا شده است. سرویس بکاپ در پس‌زمینه کار می‌کند، حتی وقتی پنجره مدیریت بسته باشد.");
                    using (var service = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\OdinVaultAgent"))
                    {
                        if (service == null)
                            Explain("سرویس ویندوز پیدا نشد. اگر سرویس جداگانه اجرا نشده، بسته Windows Setup را روی رایانه بکاپ نصب کنید.");
                        else if (!ready)
                            Option("شروع سرویس با تأیید ویندوز", StartAgent);
                    }
                    if (ready) Explain("برای بررسی تنظیمات فعلی یک دیتابیس را انتخاب کنید یا اتصال جدید بسازید.", existing);
                    else Explain("اگر سرویس تازه نصب شده است چند ثانیه صبر کنید و «بررسی دوباره» را بزنید. از بخش Services ویندوز نیز می‌توانید OdinVaultAgent را بررسی کنید.");
                    next.Text = ready ? existing.SelectedIndex > 0 ? "بررسی اتصال" : "اتصال به SQL Server" : "بررسی دوباره";
                    break;
                case 1:
                    Explain("نمونه‌های SQL نصب‌شده روی این رایانه در فهرست آمده‌اند. برای سرور دیگر، نام یا آدرس آن را وارد کنید.", host);
                    Explain(@"نمونه‌ها • localhost  ،  SERVER\INSTANCE  ،  sql.example.com,1433");
                    body.Controls.Add(integrated);
                    Explain("حساب سرویس ممکن است با حساب فعلی شما متفاوت باشد. برای ورود با کاربر SQL تیک بالا را بردارید.");
                    Explain("نام کاربری SQL", login);
                    Explain("رمز عبور SQL", password);
                    body.Controls.Add(trust);
                    Explain("فقط در صورت تأیید مسئول سرور از گزینه پیشرفته استفاده کنید.");
                    next.Text = "دریافت دیتابیس‌ها";
                    break;
                case 2:
                    Explain("یک دیتابیس قابل دسترس را انتخاب کنید. موارد سیستمی و قبلاً ثبت‌شده در این فهرست نیستند.", names);
                    Explain(@"محل بکاپ • برای سرور دیگر مسیر اشتراکی مانند \\server\backups لازم است.", folder);
                    Option("انتخاب پوشه", () =>
                    {
                        using var picker = new FolderBrowserDialog { Description = "پوشه مشترک بین SQL و سرویس بکاپ" };
                        if (picker.ShowDialog(this) == DialogResult.OK) folder.Text = picker.SelectedPath;
                        Status("");
                        return Task.CompletedTask;
                    });
                    Explain("تعداد نسخه‌های محلی که نگه داشته می‌شوند", keep);
                    Explain("زمان‌بندی • زمان‌های روزانه به ساعت تهران هستند. حالت دستی تا درخواست شما بکاپ نمی‌گیرد.", schedule);
                    next.Text = "ثبت و بررسی اتصال";
                    break;
                case 3:
                    Explain($"{selected!.Name}   •   {selected.Host} / {selected.DatabaseName}");
                    Explain($"پوشه بکاپ • {selected.Policy?.BackupDirectory}\r\nزمان‌بندی • {ScheduleEditor.FormatCron(selected.Policy?.ScheduleCron)}");
                    Explain("ثبت اتصال انجام شده است. دسترسی نوشتن پوشه و مجوز بکاپ SQL هنگام اجرای واقعی بررسی می‌شوند.");
                    if (tested) Option("فعلاً بکاپ نگیر و به اتصال گوشی برو", () => { Render(4); return Task.CompletedTask; });
                    next.Text = tested ? "گرفتن بکاپ" : "بررسی دوباره اتصال";
                    break;
                case 4:
                    try { address.Text = api.GetMobileBaseUrl(); }
                    catch { address.Text = $"http://{Environment.MachineName}:5188"; }
                    Explain("در برنامه اندروید «افزودن Agent» را بزنید. آدرس این رایانه و کلید زیر را وارد کنید. گوشی باید به این نشانی دسترسی داشته باشد.", address);
                    Explain("برای ارتباط بیرون شبکه از HTTPS معتبر استفاده کنید. ذخیره این آدرس، پورت سرویس را تغییر نمی‌دهد.");
                    var choose = ActionButton("انتخاب آدرس شبکه این رایانه");
                    choose.Click += (_, _) => MobileConnectionPage.ChooseNetwork(choose, ip =>
                    {
                        if (!Uri.TryCreate(address.Text, UriKind.Absolute, out var current) ||
                            current.Scheme is not ("http" or "https"))
                        {
                            Status("ابتدا آدرس را با http یا https و پورت وارد کنید.", true);
                            return;
                        }
                        address.Text = new UriBuilder(current.Scheme, ip, current.Port).Uri.GetLeftPart(UriPartial.Authority);
                        Status("آدرس شبکه انتخاب شد. برای HTTPS باید آدرس با گواهی مطابقت داشته باشد.");
                    });
                    body.Controls.Add(choose);
                    Option("بررسی آدرس از این رایانه", async () =>
                    {
                        var url = MobileUrl();
                        var result = await api.TestAgentEndpointAsync(url);
                        testedUrl = result.Success ? url : null;
                        if (IsDisposed) return;
                        Status(result.Success ? "پاسخ از این رایانه دریافت شد. روی گوشی هم ذخیره اتصال را امتحان کنید." : "آدرس، گواهی و پورت را بررسی کنید. " + result.Message, !result.Success);
                    });
                    try { key.Text = api.GetApiKey(); }
                    catch { key.Clear(); Explain("کلید خوانده نشد. مجوز فایل کلید را بررسی کنید یا این مرحله را رد کنید."); }
                    Explain("کلید مدیریت را فقط روی گوشی مورد اعتماد وارد کنید.", key);
                    Option("نمایش یا پنهان کردن کلید", () => { key.UseSystemPasswordChar = !key.UseSystemPasswordChar; Status(""); return Task.CompletedTask; });
                    Option("رد کردن این مرحله", () => { Render(5); return Task.CompletedTask; });
                    next.Text = "ذخیره آدرس و پایان";
                    break;
                case 5:
                    key.Clear();
                    Explain($"سرویس بکاپ پاسخ داد. اتصال به {selected!.DatabaseName} بررسی شد.");
                    Explain(backupSummary);
                    Explain(mobileSummary);
                    Explain("برای تغییر مسیر و زمان‌بندی، دیتابیس را انتخاب و ویرایش کنید. نتیجه اجرا و امکان دانلود در صفحه بکاپ‌هاست.");
                    next.Text = "نمایش تاریخچه";
                    break;
            }
            FitFields();
            if (dark) MainForm.StyleDark(body);
            foreach (var button in new[] { back, later })
            {
                button.ForeColor = ForeColor;
                button.BackColor = BackColor;
            }
        }
        finally { body.ResumeLayout(true); }
    }

    private string MobileUrl()
    {
        if (!Uri.TryCreate(address.Text.Trim(), UriKind.Absolute, out var u) ||
            u.Scheme is not ("http" or "https") || u.UserInfo.Length != 0 || u.Query.Length != 0 ||
            u.Fragment.Length != 0 || u.AbsolutePath != "/" || u.IsLoopback)
            throw new InvalidOperationException("آدرس شبکه این رایانه را بدون مسیر و کلید وارد کنید.");
        return u.GetLeftPart(UriPartial.Authority);
    }

    private async Task Advance()
    {
        switch (step)
        {
            case 0:
                if (!ready) { await CheckAgent(); return; }
                if (existing.SelectedIndex <= 0) { Render(1); return; }
                selected = databases[existing.SelectedIndex - 1];
                await TestSelection();
                break;
            case 1:
                if (host.Text.Trim().Length == 0 || (!integrated.Checked && login.Text.Trim().Length == 0))
                    throw new InvalidOperationException("نام سرور و اطلاعات ورود را تکمیل کنید.");
                var items = await api.DiscoverDatabasesAsync(new DiscoverSqlServerRequest(host.Text.Trim(), null,
                    integrated.Checked ? null : login.Text.Trim(), integrated.Checked ? null : password.Text, trust.Checked), lifetime.Token);
                if (IsDisposed) return;
                names.Items.Clear();
                foreach (var db in items.Where(x => x.CanBackup && !x.IsSystem && !x.IsRegistered)) names.Items.Add(db.Name);
                if (names.Items.Count == 0)
                {
                    Status("سرور پاسخ داد. دیتابیس جدید قابل ثبت پیدا نشد. موارد قبلی را در مرحله اول یا مجوز دسترسی کاربر SQL را بررسی کنید.", true);
                    return;
                }
                names.SelectedIndex = 0;
                var machine = host.Text.Trim().Split('\\', ',')[0];
                remote = !new[] { "localhost", Environment.MachineName, "(local)", ".", "127.0.0.1", "::1" }
                    .Contains(machine, StringComparer.OrdinalIgnoreCase);
                folder.Text = remote ? "" : LocalFolder;
                Render(2);
                break;
            case 2:
                if (!Path.IsPathFullyQualified(folder.Text.Trim()))
                    throw new InvalidOperationException("مسیر کامل پوشه را وارد کنید.");
                if (remote && !folder.Text.Trim().StartsWith(@"\\", StringComparison.Ordinal))
                    throw new InvalidOperationException(@"برای سرور دیگر، یک پوشه اشتراکی مانند \\server\backups وارد کنید.");
                var name = names.Text;
                if (MessageBox.Show(this, $"دیتابیس {name} روی {host.Text} با این تنظیمات ثبت شود؟\n{folder.Text}\n{schedule.DisplayText}\nنگهداری {keep.Value} نسخه • بررسی سلامت فعال",
                    "ثبت دیتابیس", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) { Status(""); return; }
                selected = await api.CreateDatabaseAsync(new CreateDatabaseRequest(name, host.Text.Trim(), null, name,
                    integrated.Checked ? null : login.Text.Trim(), integrated.Checked ? null : password.Text,
                    trust.Checked, folder.Text.Trim(), (int)keep.Value, true, schedule.ScheduleCron, true), lifetime.Token)
                    ?? throw new InvalidOperationException("پاسخ ثبت نامشخص است. پیش از تلاش دوباره فهرست دیتابیس‌ها را بررسی کنید.");
                if (IsDisposed) return;
                password.Clear();
                databases = databases.Append(selected).ToList();
                existing.Items.Add($"{selected.Name}   •   {selected.Host} / {selected.DatabaseName}");
                existing.SelectedIndex = databases.Count;
                await TestSelection();
                break;
            case 3:
                if (!tested) { await TestSelection(); return; }
                if (MessageBox.Show(this, $"اکنون بکاپ {selected!.DatabaseName} گرفته شود؟ قواعد نگهداری و ارسال این دیتابیس اجرا می‌شوند.",
                    "اجرای بکاپ", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) { Status(""); return; }
                backupSummary = "موفقیت بکاپ تأیید نشد. تاریخچه عملیات را قبل از تلاش دوباره بررسی کنید.";
                var progress = new Progress<string>(text => { if (step == 3 && working) Status(text); });
                await api.RunBackupAsync(selected.Id, lifetime.Token, progress);
                if (IsDisposed) return;
                backupSummary = "ساخت فایل بکاپ انجام شد. نتیجه بررسی سلامت و ارسال را در تاریخچه ببینید.";
                Render(4);
                break;
            case 4:
                var url = MobileUrl();
                if (testedUrl != url) { Status("ابتدا آدرس را بررسی کنید یا این مرحله را رد کنید.", true); return; }
                api.SaveMobileBaseUrl(url);
                mobileSummary = "آدرس گوشی ذخیره شد. اتصال نهایی را روی گوشی تأیید کنید.";
                Render(5);
                break;
            case 5:
                OpenHistory = true;
                Close();
                break;
        }
    }

    private async Task TestSelection()
    {
        tested = false;
        backupSummary = "بکاپ جدیدی درخواست نشد.";
        Render(3);
        Status("در حال بررسی اتصال SQL…");
        await api.TestDatabaseAsync(selected!.Id, lifetime.Token);
        if (IsDisposed) return;
        tested = true;
        Render(3);
        Status("اتصال به دیتابیس برقرار شد.");
    }
}
