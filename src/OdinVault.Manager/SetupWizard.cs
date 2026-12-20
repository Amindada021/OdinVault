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
    private readonly Button next = ActionButton(UiText.Setup("next"));
    private readonly Button back = ActionButton(UiText.Setup("back"));
    private readonly Button later = ActionButton(UiText.Setup("later"));
    private readonly ComboBox existing = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox host = new() { Text = "localhost", RightToLeft = RightToLeft.No };
    private readonly TextBox login = new() { RightToLeft = RightToLeft.No, PlaceholderText = "SQL login" };
    private readonly TextBox password = new() { RightToLeft = RightToLeft.No, UseSystemPasswordChar = true };
    private readonly CheckBox integrated = new() { Text = UiText.Setup("integrated"), Checked = true, AutoSize = true };
    private readonly CheckBox trust = new() { Text = UiText.Setup("trust"), AutoSize = true };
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
    private string mobileSummary = UiText.Setup("noPhone");
    private string backupSummary = UiText.Setup("noBackup");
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
        Text = UiText.Setup("title");
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 10.5f);
        var rtl = UiText.IsPersian(UiLayout.CurrentLanguage);
        RightToLeft = rtl ? RightToLeft.Yes : RightToLeft.No;
        heading.TextAlign = message.TextAlign = rtl ? ContentAlignment.MiddleRight : ContentAlignment.MiddleLeft;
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
        existing.SelectedIndexChanged += (_, _) => next.Text = existing.SelectedIndex > 0 ? UiText.Setup("check") : UiText.Setup("connect");
        address.TextChanged += (_, _) => testedUrl = null;
        Deactivate += (_, _) => key.UseSystemPasswordChar = true;
        FormClosing += (_, e) =>
        {
            if (working && step == 2 && e.CloseReason == CloseReason.UserClosing) { Status(UiText.Setup("busy")); e.Cancel = true; }
            if (working && tested && step == 3 && e.CloseReason == CloseReason.UserClosing)
                e.Cancel = MessageBox.Show(this, UiText.Setup("closing"),
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes;
        };
        FormClosed += (_, _) =>
        {
            lifetime.Cancel();
            password.Clear();
            key.Clear();
            // The wizard reuses inputs across pages. Detached controls are not disposed by the form.
            foreach (var control in new Control[] { existing, host, login, password, integrated, trust,
                names, folder, schedule, keep, address, key })
                if (control.Parent == null) control.Dispose();
        };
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
        Status(UiText.Setup("checking"));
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
                if (step == 0 && !ready) next.Text = UiText.Setup("retry");
            }
        }
    }

    internal static string Guidance(Exception error)
    {
        var text = error.Message;
        string tip = error switch
        {
            System.ComponentModel.Win32Exception { NativeErrorCode: 1223 } => UiText.Setup("noConsent"),
            FileNotFoundException or UnauthorizedAccessException => UiText.Setup("access"),
            OperationCanceledException => UiText.Setup("timeout"),
            HttpRequestException => UiText.Setup("port"),
            _ when text.Contains("certificate", StringComparison.OrdinalIgnoreCase) => UiText.Setup("cert"),
            _ when text.Contains("login", StringComparison.OrdinalIgnoreCase) => UiText.Setup("login"),
            _ when text.Contains("directory", StringComparison.OrdinalIgnoreCase) || text.Contains("denied", StringComparison.OrdinalIgnoreCase) => UiText.Setup("folderRights"),
            _ when text.Contains("کلید Agent") => UiText.Setup("keyRead"),
            _ when text.Contains("key", StringComparison.OrdinalIgnoreCase) || text.Contains("401") => UiText.Setup("keyMatch"),
            _ => UiText.Setup("guidance")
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
        existing.Items.Add(UiText.Setup("new"));
        foreach (var item in databases) existing.Items.Add($"{item.Name}   •   {item.Host} / {item.DatabaseName}");
        var index = databases.ToList().FindIndex(x => x.Id == selected?.Id);
        existing.SelectedIndex = index >= 0 ? index + 1 : databases.Count > 0 ? 1 : 0;
        ready = true;
        Render(0);
        Status(string.Format(UiText.Setup("count"), databases.Count));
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
                throw new InvalidOperationException(UiText.Setup("disabled"));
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
            later.Text = page == 5 ? UiText.Setup("close") : UiText.Setup("finishLater");
            var titles = new[] { UiText.Setup("service"), UiText.Setup("server"), UiText.Setup("database"), UiText.Setup("backup"), UiText.Setup("phone"), UiText.Setup("summary") };
            heading.Text = string.Format(UiText.Setup("step"), page + 1, titles[page]);
            switch (page)
            {
                case 0:
                    Explain(UiText.Setup("intro"));
                    using (var service = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\OdinVaultAgent"))
                    {
                        if (service == null)
                            Explain(UiText.Setup("missing"));
                        else if (!ready)
                            Option(UiText.Setup("start"), StartAgent);
                    }
                    if (ready) Explain(UiText.Setup("existing"), existing);
                    else Explain(UiText.Setup("wait"));
                    next.Text = ready ? existing.SelectedIndex > 0 ? UiText.Setup("check") : UiText.Setup("connect") : UiText.Setup("retry");
                    break;
                case 1:
                    Explain(UiText.Setup("instances"), host);
                    Explain(UiText.Setup("examples"));
                    body.Controls.Add(integrated);
                    Explain(UiText.Setup("account"));
                    Explain(UiText.Setup("user"), login);
                    Explain(UiText.Setup("password"), password);
                    body.Controls.Add(trust);
                    Explain(UiText.Setup("warning"));
                    next.Text = UiText.Setup("list");
                    break;
                case 2:
                    Explain(UiText.Setup("choose"), names);
                    Explain(UiText.Setup("path"), folder);
                    Option(UiText.Setup("browse"), () =>
                    {
                        using var picker = new FolderBrowserDialog { Description = UiText.Setup("shared") };
                        if (picker.ShowDialog(this) == DialogResult.OK) folder.Text = picker.SelectedPath;
                        Status("");
                        return Task.CompletedTask;
                    });
                    Explain(UiText.Setup("copies"), keep);
                    Explain(UiText.Setup("times"), schedule);
                    next.Text = UiText.Setup("save");
                    break;
                case 3:
                    Explain($"{selected!.Name}   •   {selected.Host} / {selected.DatabaseName}");
                    Explain(string.Format(UiText.Setup("details"), selected.Policy?.BackupDirectory, ScheduleEditor.FormatCron(selected.Policy?.ScheduleCron)));
                    Explain(UiText.Setup("registered"));
                    if (tested) Option(UiText.Setup("skipBackup"), () => { Render(4); return Task.CompletedTask; });
                    next.Text = tested ? UiText.Setup("run") : UiText.Setup("recheck");
                    break;
                case 4:
                    try { address.Text = api.GetMobileBaseUrl(); }
                    catch { address.Text = $"http://{Environment.MachineName}:5188"; }
                    Explain(UiText.Setup("android"), address);
                    Explain(UiText.Setup("https"));
                    var choose = ActionButton(UiText.Setup("ip"));
                    choose.Click += (_, _) => MobileConnectionPage.ChooseNetwork(choose, ip =>
                    {
                        if (!Uri.TryCreate(address.Text, UriKind.Absolute, out var current) ||
                            current.Scheme is not ("http" or "https"))
                        {
                            Status(UiText.Setup("enterUrl"), true);
                            return;
                        }
                        address.Text = new UriBuilder(current.Scheme, ip, current.Port).Uri.GetLeftPart(UriPartial.Authority);
                        Status(UiText.Setup("ipSelected"));
                    });
                    body.Controls.Add(choose);
                    Option(UiText.Setup("probe"), async () =>
                    {
                        var url = MobileUrl();
                        var result = await api.TestAgentEndpointAsync(url);
                        testedUrl = result.Success ? url : null;
                        if (IsDisposed) return;
                        Status(result.Success ? UiText.Setup("responded") : UiText.Setup("probeError") + result.Message, !result.Success);
                    });
                    try { key.Text = api.GetApiKey(); }
                    catch { key.Clear(); Explain(UiText.Setup("noKey")); }
                    Explain(UiText.Setup("trusted"), key);
                    Option(UiText.Setup("reveal"), () => { key.UseSystemPasswordChar = !key.UseSystemPasswordChar; Status(""); return Task.CompletedTask; });
                    Option(UiText.Setup("skip"), () => { Render(5); return Task.CompletedTask; });
                    next.Text = UiText.Setup("savePhone");
                    break;
                case 5:
                    key.Clear();
                    Explain(string.Format(UiText.Setup("success"), selected!.DatabaseName));
                    Explain(backupSummary);
                    Explain(mobileSummary);
                    Explain(UiText.Setup("edit"));
                    next.Text = UiText.Setup("history");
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
            throw new InvalidOperationException(UiText.Setup("invalidUrl"));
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
                    throw new InvalidOperationException(UiText.Setup("credentials"));
                var items = await api.DiscoverDatabasesAsync(new DiscoverSqlServerRequest(host.Text.Trim(), null,
                    integrated.Checked ? null : login.Text.Trim(), integrated.Checked ? null : password.Text, trust.Checked), lifetime.Token);
                if (IsDisposed) return;
                names.Items.Clear();
                foreach (var db in items.Where(x => x.CanBackup && !x.IsSystem && !x.IsRegistered)) names.Items.Add(db.Name);
                if (names.Items.Count == 0)
                {
                    Status(UiText.Setup("empty"), true);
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
                    throw new InvalidOperationException(UiText.Setup("absolute"));
                if (remote && !folder.Text.Trim().StartsWith(@"\\", StringComparison.Ordinal))
                    throw new InvalidOperationException(UiText.Setup("unc"));
                var name = names.Text;
                if (MessageBox.Show(this, string.Format(UiText.Setup("confirmNew"), name, host.Text, folder.Text, schedule.DisplayText, keep.Value),
                    UiText.Setup("register"), MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) { Status(""); return; }
                selected = await api.CreateDatabaseAsync(new CreateDatabaseRequest(name, host.Text.Trim(), null, name,
                    integrated.Checked ? null : login.Text.Trim(), integrated.Checked ? null : password.Text,
                    trust.Checked, folder.Text.Trim(), (int)keep.Value, true, schedule.ScheduleCron, true), lifetime.Token)
                    ?? throw new InvalidOperationException(UiText.Setup("unknown"));
                if (IsDisposed) return;
                password.Clear();
                databases = databases.Append(selected).ToList();
                existing.Items.Add($"{selected.Name}   •   {selected.Host} / {selected.DatabaseName}");
                existing.SelectedIndex = databases.Count;
                await TestSelection();
                break;
            case 3:
                if (!tested) { await TestSelection(); return; }
                if (MessageBox.Show(this, string.Format(UiText.Setup("confirmBackup"), selected!.DatabaseName),
                    UiText.Setup("confirm"), MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) { Status(""); return; }
                backupSummary = UiText.Setup("unconfirmed");
                var progress = new Progress<string>(text => { if (step == 3 && working) Status(text); });
                await api.RunBackupAsync(selected.Id, lifetime.Token, progress);
                if (IsDisposed) return;
                backupSummary = UiText.Setup("created");
                Render(4);
                break;
            case 4:
                var url = MobileUrl();
                if (testedUrl != url) { Status(UiText.Setup("firstCheck"), true); return; }
                api.SaveMobileBaseUrl(url);
                mobileSummary = UiText.Setup("saved");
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
        backupSummary = UiText.Setup("noBackup");
        Render(3);
        Status(UiText.Setup("testing"));
        await api.TestDatabaseAsync(selected!.Id, lifetime.Token);
        if (IsDisposed) return;
        tested = true;
        Render(3);
        Status(UiText.Setup("connected"));
    }
}
