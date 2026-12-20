using OdinVault.WindowsShared;
namespace OdinVault.Manager;

internal sealed class MainForm : Form
{
    private readonly AgentApiClient _api = new();
    private readonly GitHubUpdateService _updates = new();
    private readonly ManagerSettingsStore _settingsStore = new();
    private ManagerSettings _settings;
    private readonly NotifyIcon _trayIcon = new();
    private readonly System.Windows.Forms.Timer _statusTimer = new() { Interval = 60_000 };
    private readonly HashSet<string> _knownUnreadAlertKeys = new(StringComparer.Ordinal);
    private bool _alertSnapshotInitialized;
    private bool _refreshAllInProgress;
    private bool _wizardOpen;
    private bool _allowExit;
    private readonly Label _agentStatus = new();
    private readonly Label _lastRefresh = new();
    private readonly Label _sidebarAgentStatus = new();
    private readonly DataGridView _grid = new();
    private readonly Button _refreshButton = new();
    private readonly Button _moreButton = new();
    private readonly TextBox _findDatabase = new() { Width = 235, PlaceholderText = "نام، سرور یا دیتابیس (Ctrl+F)", AccessibleName = "جست‌وجوی دیتابیس" };
    private readonly Button _discoverButton = new();
    private readonly Button _editButton = new();
    private readonly Button _testButton = new();
    private readonly Button _backupButton = new();
    private readonly Button _detailsButton = new();
    private readonly Button _updateButton = new();
    private readonly Panel _contentHost = new();
    private readonly Label _pageTitle = new();
    private readonly Dictionary<string, Button> _navigationButtons = new(StringComparer.Ordinal);
    private readonly Label _protectedValue = new();
    private readonly Label _failedValue = new();
    private readonly Label _activeJobsValue = new();
    private readonly Label _storageValue = new();
    private readonly FlowLayoutPanel _attentionList = new();
    private readonly FlowLayoutPanel _activityList = new();
    private readonly BackupChartControl _backupSizeChart = new();
    private readonly BackupChartControl _backupStatusChart = new();
    private readonly BackupChartControl _backupDurationChart = new();
    private readonly BackupChartControl _databaseSizeChart = new();
    private readonly ComboBox _chartRange = new();
    private Control? _dashboardPage;
    private Control? _databasesPage;
    private Control? _backupsPage;
    private Control? _storagePage;
    private Control? _restorePage;
    private Control? _alertsPage;
    private Control? _reportsPage;
    private Control? _settingsPage;
    private Control? _aboutPage;
    private MobileConnectionPage? _mobilePage;
    private Guid? _currentDetailsDatabaseId;
    private readonly CheckBox _settingStartMinimized = new();
    private readonly CheckBox _settingMinimizeToTray = new();
    private readonly CheckBox _settingTrayNotifications = new();
    private readonly CheckBox _settingAutoUpdate = new();
    private readonly ComboBox _settingTheme = new();
    private readonly ComboBox _settingLanguage = new();
    private string _currentPageKey = "dashboard";
    private readonly TextBox _settingMobileUrl = new();
    private readonly Label _settingVersion = new();
    private readonly ComboBox _reportRange = new();
    private readonly Label _reportSuccessRate = new();
    private readonly Label _reportFailureCount = new();
    private readonly Label _reportAverageDuration = new();
    private readonly Label _reportProtected = new();
    private readonly BackupChartControl _reportStatusChart = new();
    private readonly BackupChartControl _reportSizeChart = new();
    private readonly DataGridView _reportDatabaseGrid = new();
    private BackupReportResponse? _backupReport;
    private readonly DataGridView _alertsGrid = new();
    private readonly ComboBox _alertReadFilter = new();
    private readonly ComboBox _alertSeverityFilter = new();
    private AlertsOverviewResponse? _alertsOverview;
    private readonly Label _localStoragePath = new();
    private readonly Label _localStorageFree = new();
    private readonly Label _localStorageStatus = new();
    private readonly DataGridView _storageGrid = new();
    private StorageOverviewResponse? _storageOverview;
    private readonly DataGridView _jobsGrid = new();
    private readonly DataGridView _backupHistoryGrid = new();
    private readonly ComboBox _backupDatabaseFilter = new();
    private readonly ComboBox _backupStatusFilter = new();
    private readonly CheckBox _downloadable = new() { Text = "فقط قابل دانلود", AutoSize = true, Padding = new Padding(3) };
    private readonly Label _historyCount = new() { AutoSize = true, Padding = new Padding(3) };
    private BackupOverviewResponse? _backupOverview;

    internal bool IsOdinDarkTheme =>
        _settings.Theme.Equals("Dark", StringComparison.OrdinalIgnoreCase);

    public MainForm()
    {
        _settings = _settingsStore.Load();
        UiLayout.SetLanguage(_settings.Language);

        Text = "OdinVault Manager";
        StartPosition = FormStartPosition.CenterScreen;
        WindowState = FormWindowState.Maximized;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        MinimizeBox = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(640, 440);
        Size = new Size(1440, 900);
        Font = new Font("Segoe UI", 10F);
        ApplyFormDirection();

        BuildUi();
        ApplyLanguage();
        Deactivate += (_, _) => _mobilePage?.HideApiKey();
        KeyPreview = true;
        KeyDown += async (_, e) =>
        {
            if (e.KeyData == (Keys.Control | Keys.F) && _currentPageKey is "dashboard" or "databases")
            {
                e.SuppressKeyPress = true;
                if (_currentPageKey != "databases" || _currentDetailsDatabaseId != null) ShowPage("databases");
                _findDatabase.Focus();
                _findDatabase.SelectAll();
                return;
            }
            if (e.KeyData == Keys.Escape && _findDatabase.Focused)
            {
                e.SuppressKeyPress = true;
                _findDatabase.Clear();
                return;
            }
            if (e.KeyData == Keys.F1)
            {
                e.SuppressKeyPress = true;
                ShowPage("help");
                return;
            }
            if (e.KeyData != Keys.F5 || !_refreshButton.Enabled) return;
            e.SuppressKeyPress = true;
            switch (_currentPageKey)
            {
                case "backups": await RefreshBackupsPageAsync(); break;
                case "storage": await RefreshStoragePageAsync(); break;
                case "alerts": await RefreshAlertsPageAsync(); break;
                case "reports": await RefreshReportsPageAsync(); break;
                case "databases" when _currentDetailsDatabaseId is Guid id: await ShowDatabaseDetailsAsync(id); break;
                default: await RefreshAllAsync(); break;
            }
        };

        ConfigureTray();
        ApplyTheme();

        _statusTimer.Tick += async (_, _) => { if (_refreshButton.Enabled && Enabled) await RefreshAllAsync(showErrors: false); };

        Shown += async (_, _) =>
        {
            bool needsSetup;
            try
            {
                using var startup = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                needsSetup = (await _api.GetDatabasesAsync(startup.Token)).Count == 0;
            }
            catch { needsSetup = true; }
            if (IsDisposed) return;
            if (needsSetup && !_settings.StartMinimizedToTray)
                await ShowSetupAsync();
            else
                await RefreshAllAsync(showErrors: false);
            if (IsDisposed) return;
            _statusTimer.Start();

            if (!needsSetup && _settings.CheckForUpdatesOnStart)
                await CheckForUpdatesAsync(silent: true);

            if (_settings.StartMinimizedToTray)
                HideToTray(showNotification: false);
        };

        FormClosing += (_, e) =>
        {
            if (!_allowExit &&
                e.CloseReason == CloseReason.UserClosing &&
                _settings.MinimizeToTray)
            {
                e.Cancel = true;
                HideToTray(showNotification: true);
            }
        };

        FormClosed += (_, _) =>
        {
            _statusTimer.Stop();
            _statusTimer.Dispose();
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _compactMenu.Dispose();
            _api.Dispose();
            _updates.Dispose();
        };
    }

    private async Task ShowSetupAsync()
    {
        if (_wizardOpen || IsDisposed) return;
        _wizardOpen = true;
        var restart = _statusTimer.Enabled;
        _statusTimer.Stop();
        try
        {
            using var wizard = new SetupWizard(_api, IsOdinDarkTheme);
            wizard.ShowDialog(this);
            if (IsDisposed) return;
            if (wizard.OpenHistory) ShowPage("backups");
            else if (_currentPageKey == "settings") LoadSettingsIntoControls();
            await RefreshAllAsync(showErrors: false);
        }
        finally
        {
            _wizardOpen = false;
            if (restart && !IsDisposed) _statusTimer.Start();
        }
    }

    internal static void StyleDark(Control control) =>
        ApplyThemeRecursive(control, true, Color.FromArgb(15, 23, 42), Color.FromArgb(30, 41, 59),
            Color.FromArgb(241, 245, 249), Color.FromArgb(190, 202, 220), Color.FromArgb(71, 85, 105));

    private readonly Label _pageHint = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleRight };
    private readonly Button _menu = new() { Text = "☰   فهرست", Dock = DockStyle.Fill, FlatStyle = FlatStyle.Flat };
    private readonly ContextMenuStrip _compactMenu = new();
    private Control? _guidePage;
    private readonly Panel _viewport = new() { Dock = DockStyle.Fill, AutoScroll = true, RightToLeft = RightToLeft.No };
    private readonly Dictionary<string, string> _icons = new()
    {
        ["dashboard"] = "⌂", ["databases"] = "▤", ["backups"] = "↓", ["restore"] = "↶",
        ["alerts"] = "⚠", ["reports"] = "▥", ["storage"] = "◫", ["mobile"] = "▯",
        ["settings"] = "⚙", ["help"] = "?", ["about"] = "ⓘ"
    };

    private void BuildUi()
    {
        var shell = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Tag = "shell",
            Margin = Padding.Empty, Padding = Padding.Empty, BackColor = Color.FromArgb(246, 248, 252)
        };
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 218));
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(shell);
        var rail = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Color.White,
            Margin = Padding.Empty, Padding = new Padding(12, 6, 12, 14)
        };
        rail.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
        rail.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        rail.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        shell.Controls.Add(rail, 0, 0);
        shell.SetRowSpan(rail, 2);
        rail.Controls.Add(new Label
        {
            Text = "OdinVault", Font = new Font(Font.FontFamily, 19, FontStyle.Bold),
            ForeColor = Color.FromArgb(37, 99, 235), TextAlign = ContentAlignment.MiddleCenter, Dock = DockStyle.Fill
        }, 0, 0);
        var navigation = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
            AutoScroll = true, Margin = Padding.Empty, BackColor = Color.White
        };
        rail.Controls.Add(navigation, 0, 1);
        foreach (var key in _icons.Keys)
        {
            var button = new Button
            {
                Height = 44, Width = 165, TextAlign = ContentAlignment.MiddleRight,
                FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, Padding = new Padding(6, 0, 6, 0),
                Margin = new Padding(2, key is "alerts" or "storage" or "settings" ? 16 : 2, 2, 2),
                Font = new Font("Segoe UI", 10f, FontStyle.Bold)
            };
            button.FlatAppearance.BorderSize = 0;
            button.Click += (_, _) => ShowPage(key);
            _navigationButtons.Add(key, button);
            navigation.Controls.Add(button);
            _compactMenu.Items.Add(key, null, (_, _) => ShowPage(key)).Name = key;
        }
        navigation.SizeChanged += (_, _) =>
        {
            foreach (var button in _navigationButtons.Values)
                button.Width = Math.Max(90, navigation.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 8);
        };
        _sidebarAgentStatus.Dock = DockStyle.Fill;
        _sidebarAgentStatus.Text = "در حال بررسی سرویس";
        _sidebarAgentStatus.TextAlign = ContentAlignment.MiddleCenter;
        _sidebarAgentStatus.Cursor = Cursors.Hand;
        _sidebarAgentStatus.Click += async (_, _) => await ShowSetupAsync();
        rail.Controls.Add(_sidebarAgentStatus, 0, 2);

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 2, Padding = new Padding(14, 8, 14, 4), Tag = "shell"
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 0));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 58));
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 42));
        _menu.Click += (_, _) => _compactMenu.Show(_menu, 0, _menu.Height);
        header.Controls.Add(_menu, 0, 0);
        _pageTitle.Dock = _agentStatus.Dock = _lastRefresh.Dock = DockStyle.Fill;
        _pageTitle.Font = new Font(Font.FontFamily, 18f, FontStyle.Bold);
        _pageTitle.TextAlign = ContentAlignment.MiddleRight;
        _agentStatus.TextAlign = _lastRefresh.TextAlign = ContentAlignment.MiddleLeft;
        _agentStatus.Font = new Font(Font.FontFamily, 9.5f, FontStyle.Bold);
        _agentStatus.Cursor = Cursors.Hand;
        _agentStatus.Click += async (_, _) => await ShowSetupAsync();
        _lastRefresh.Font = new Font(Font.FontFamily, 9f);
        _pageTitle.AutoEllipsis = _lastRefresh.AutoEllipsis = true;
        header.Controls.Add(_pageTitle, 1, 0);
        header.Controls.Add(_pageHint, 1, 1);
        header.Controls.Add(_agentStatus, 2, 0);
        header.Controls.Add(_lastRefresh, 2, 1);
        shell.Controls.Add(header, 1, 0);
        shell.Controls.Add(_viewport, 1, 1);
        _contentHost.Padding = new Padding(12, 0, 12, 12);
        _contentHost.BackColor = Color.FromArgb(246, 248, 252);
        _viewport.Controls.Add(_contentHost);
        _viewport.SizeChanged += (_, _) => SizeContent();
        void Adapt()
        {
            var compact = ClientSize.Width < LogicalToDeviceUnits(1140);
            rail.Visible = !compact;
            _menu.Visible = compact;
            shell.ColumnStyles[0].Width = compact ? 0 : LogicalToDeviceUnits(218);
            header.ColumnStyles[0].Width = compact ? LogicalToDeviceUnits(116) : 0;
            SizeContent();
        }
        Resize += (_, _) => Adapt();
        DpiChanged += (_, _) => Adapt();
        Adapt();
        ConfigureDatabaseGrid();
        ShowPage("dashboard");
    }

    private void SizeContent()
    {
        var (w, h) = _currentPageKey switch
        {
            "dashboard" => (820, 1020),
            "settings" => (820, 735),
            "mobile" => (970, 825),
            "reports" => (900, 815),
            "about" => (850, 790),
            "help" => (640, 660),
            "restore" => (760, 495),
            "databases" when _currentDetailsDatabaseId != null => (940, 790),
            _ => (850, 585)
        };
        _contentHost.Size = new Size(
            Math.Max(LogicalToDeviceUnits(w), _viewport.ClientSize.Width - SystemInformation.VerticalScrollBarWidth),
            Math.Max(LogicalToDeviceUnits(h), _viewport.ClientSize.Height - SystemInformation.HorizontalScrollBarHeight));
    }

    private void Caption(string key, string title)
    {
        var caption = $"{_icons[key]}    {title}";
        _navigationButtons[key].Text = caption;
        _navigationButtons[key].AccessibleName = title;
        _compactMenu.Items[key]!.Text = caption;
    }

    private string PageHint(string key) => key switch
    {
        "dashboard" => "برای شروع، راه‌اندازی را بزنید. وضعیت با F5 تازه می‌شود.",
        "databases" => "برای بکاپ تیک بزنید. برای زمان‌بندی، یک ردیف را انتخاب و ویرایش کنید.",
        "backups" => "عملیات جاری در بالا و فایل‌های قابل دانلود در تاریخچه پایین صفحه‌اند.",
        "storage" => "مقصد دوم اختیاری است. مسیر محلی در ویرایش دیتابیس قرار دارد.",
        "restore" => "بازیابی در یک دیتابیس جدید انجام می‌شود.",
        "alerts" => "برای پیگیری، روی هشدار دوبار کلیک کنید.",
        "reports" => "بازه گزارش را انتخاب کنید و نتیجه را در فایل ذخیره کنید.",
        "mobile" => "گوشی باید به نشانی همین رایانه دسترسی داشته باشد.",
        "settings" => "ظاهر، رفتار پنجره و راه‌اندازی دوباره را اینجا تنظیم کنید.",
        "help" => "مشکل را انتخاب کنید و مستقیم به مرحله مربوط بروید.",
        _ => "نسخه نصب‌شده و امکانات برنامه"
    };

    private Control BuildGuide()
    {
        var list = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(8) };
        void Row(string title, string hint, EventHandler click)
        {
            var index = list.RowStyles.Count;
            list.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / 6));
            var card = new Panel { Dock = DockStyle.Fill, Margin = new Padding(4, 6, 4, 6), Padding = new Padding(14), BackColor = Color.White };
            var action = CreateToolbarButton(title);
            action.AutoSize = false;
            action.Width = LogicalToDeviceUnits(184);
            action.Dock = DockStyle.Right;
            action.Click += click;
            card.Controls.Add(new Label { Text = hint, Dock = DockStyle.Fill, Padding = new Padding(12, 0, 12, 0), TextAlign = ContentAlignment.MiddleRight });
            card.Controls.Add(action);
            list.Controls.Add(card, 0, index);
        }
        Row("راه‌اندازی و سرویس", "اگر اولین بار است یا سرویس پاسخ نمی‌دهد، نصب و اتصال را بررسی کنید. مدیریت و سرویس با یک نصب‌کننده عرضه می‌شوند.", async (_, _) => await ShowSetupAsync());
        Row("اتصال به سرور", "برای افزودن چند دیتابیس از یک سرور، اطلاعات ورود SQL را وارد کنید. حساب ویندوز سرویس ممکن است با حساب شما فرق داشته باشد.", async (_, _) => await DiscoverDatabasesAsync());
        Row("پوشه و زمان‌بندی", "از ویرایش دیتابیس مسیر را تغییر دهید. سرویس SQL و سرویس بکاپ هر دو باید بتوانند در پوشه بنویسند.", (_, _) => ShowPage("databases"));
        Row("نتیجه و دانلود", "اگر فایل را نمی‌بینید، وضعیت ساخت و موجود بودن نسخه محلی را در تاریخچه بررسی کنید.", (_, _) => ShowPage("backups"));
        Row("اتصال گوشی", "روی گوشی از نشانی شبکه رایانه استفاده کنید. localhost روی گوشی به خود گوشی اشاره می‌کند.", (_, _) => ShowPage("mobile"));
        Row("پشتیبان دوم", "برای نگهداری یک نسخه دیگر، مقصد ارسال یا دریافت را تنظیم کنید. این مرحله برای اولین بکاپ لازم نیست.", (_, _) => { using var dialog = new ReplicaSetupForm(_api); dialog.ShowDialog(this); });
        return list;
    }

    private void ShowPage(string key)
    {
        _mobilePage?.HideApiKey();
        _currentPageKey = key;
        _currentDetailsDatabaseId = null;
        _viewport.AutoScrollPosition = Point.Empty;
        _pageHint.Text = PageHint(key);
        SizeContent();
        _contentHost.SuspendLayout();
        try
        {
            _contentHost.Controls.Clear();

            switch (key)
            {
                case "databases":
                    _pageTitle.Text = UiText.Get("page.databases", _settings.Language);
                    _databasesPage ??= BuildDatabasesPage();
                    _contentHost.Controls.Add(_databasesPage);
                    break;
                case "dashboard":
                    _pageTitle.Text = UiText.Get("page.dashboard", _settings.Language);
                    _dashboardPage ??= BuildDashboardPage();
                    _contentHost.Controls.Add(_dashboardPage);
                    break;
                case "backups":
                    _pageTitle.Text = UiText.Get("page.backups", _settings.Language);
                    _backupsPage ??= BuildBackupsPage();
                    _contentHost.Controls.Add(_backupsPage);
                    _ = RefreshBackupsPageAsync();
                    break;
                case "storage":
                    _pageTitle.Text = UiText.Get("page.storage", _settings.Language);
                    _storagePage ??= BuildStoragePage();
                    _contentHost.Controls.Add(_storagePage);
                    _ = RefreshStoragePageAsync();
                    break;
                case "restore":
                    _pageTitle.Text = UiText.Get("page.restore", _settings.Language);
                    _restorePage ??= BuildRestorePage();
                    _contentHost.Controls.Add(_restorePage);
                    break;
                case "alerts":
                    _pageTitle.Text = UiText.Get("page.alerts", _settings.Language);
                    _alertsPage ??= BuildAlertsPage();
                    _contentHost.Controls.Add(_alertsPage);
                    _ = RefreshAlertsPageAsync();
                    break;
                case "reports":
                    _pageTitle.Text = UiText.Get("page.reports", _settings.Language);
                    _reportsPage ??= BuildReportsPage();
                    _contentHost.Controls.Add(_reportsPage);
                    _ = RefreshReportsPageAsync();
                    break;
                case "mobile":
                    try
                    {
                        _pageTitle.Text = UiText.Get("page.mobile", _settings.Language);
                        _mobilePage ??= new MobileConnectionPage(_api, ApplyThemeToContent);
                        _mobilePage.Reload();
                        _contentHost.Controls.Add(_mobilePage);
                    }
                    catch (Exception ex)
                    {
                        _pageHint.Text = "کلید یا نشانی سرویس خوانده نشد. مجوز حساب ویندوز را بررسی کنید.";
                        _contentHost.Controls.Add(_guidePage ??= BuildGuide());
                        ShowError(ex);
                    }
                    break;
                case "help":
                    _pageTitle.Text = UiText.Get("nav.help", _settings.Language);
                    _guidePage ??= BuildGuide();
                    _contentHost.Controls.Add(_guidePage);
                    break;
                case "about":
                    _pageTitle.Text = UiText.Get("page.about", _settings.Language);
                    _aboutPage ??= BuildAboutPage();
                    _contentHost.Controls.Add(_aboutPage);
                    break;
                default:
                    _pageTitle.Text = UiText.Get("page.settings", _settings.Language);
                    _settingsPage ??= BuildSettingsPage();
                    _contentHost.Controls.Add(_settingsPage);
                    LoadSettingsIntoControls();
                    break;
            }
        }
        finally
        {
            UiLayout.Apply(_contentHost, _settings.Language);
            _pageHint.Text = UiText.Current(_pageHint.Text);
            ApplyThemeToContent();
            _contentHost.ResumeLayout();
        }
    }

    private readonly Label _timing = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight, AutoEllipsis = true };
    private readonly Label _sqlSummary = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight, AutoEllipsis = true };
    private readonly Button _checkSql = CreateToolbarButton("بررسی اتصال‌ها");
    private readonly Button _firstStep = CreateToolbarButton("راه‌اندازی", true);
    private IReadOnlyList<DatabaseResponse> _knownDatabases = [];
    private bool _checkingSql;

    private Control BuildToday()
    {
        var card = new TableLayoutPanel
        {
            ColumnCount = 1, RowCount = 3, Dock = DockStyle.Fill,
            BackColor = Color.White, Margin = new Padding(8), Padding = new Padding(14, 8, 14, 8)
        };
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 55));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, WrapContents = false, Margin = Padding.Empty };
        _firstStep.Click += async (_, _) => await ShowSetupAsync();
        _checkSql.Click += async (_, _) => await CheckSqlAsync();
        _checkSql.Enabled = false;
        actions.Controls.Add(_firstStep);
        foreach (var (label, key) in new[] { ("گرفتن بکاپ", "databases"), ("تاریخچه و دانلود", "backups"), ("اتصال گوشی", "mobile") })
        {
            var button = CreateToolbarButton(label);
            button.Click += (_, _) => ShowPage(key);
            actions.Controls.Add(button);
        }
        actions.Controls.Add(_checkSql);
        _timing.Font = new Font(Font.FontFamily, 10.5f, FontStyle.Bold);
        _timing.Text = "در حال دریافت آخرین بکاپ و زمان‌بندی…";
        _sqlSummary.Text = "وضعیت اتصال SQL هنوز بررسی نشده است.";
        card.Controls.Add(actions, 0, 0);
        card.Controls.Add(_timing, 0, 1);
        card.Controls.Add(_sqlSummary, 0, 2);
        return card;
    }

    private void SetConnections(IReadOnlyList<DatabaseResponse> databases)
    {
        var changed = !_knownDatabases.SequenceEqual(databases);
        _knownDatabases = databases;
        _firstStep.Text = UiText.Current(databases.Count == 0 ? "شروع راه‌اندازی" : "راه‌اندازی مجدد");
        _checkSql.Enabled = !_checkingSql && databases.Any(x => x.IsEnabled);
        if (!changed && databases.Count > 0) return;
        var count = databases.Where(x => x.IsEnabled).Select(x => $"{x.Host}:{x.Port}")
            .Distinct(StringComparer.OrdinalIgnoreCase).Count();
        _sqlSummary.Text = UiText.Current(databases.Count == 0
            ? "هنوز دیتابیسی ثبت نشده است. برای اولین بکاپ «شروع راه‌اندازی» را بزنید."
            : !UiText.IsPersian(_settings.Language) ? $"{count} configured servers • Choose Check SQL to verify access."
            : $"{count} سرور فعال در تنظیمات    •    برای بررسی دسترسی SQL، «بررسی اتصال‌ها» را بزنید.");
    }

    private async Task CheckSqlAsync()
    {
        if (_checkingSql) return;
        _checkSql.Enabled = false;
        _checkingSql = true;
        var active = _knownDatabases.Where(x => x.IsEnabled).ToArray();
        var failed = new List<string>();
        try
        {
            foreach (var db in active)
            {
                if (IsDisposed) return;
                _sqlSummary.Text = !UiText.IsPersian(_settings.Language) ? $"Checking {db.Host} / {db.DatabaseName} …" : $"بررسی دسترسی به {db.Host} / {db.DatabaseName} …";
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                    await _api.TestDatabaseAsync(db.Id, timeout.Token);
                }
                catch (Exception ex) { failed.Add($"{db.Host} / {db.DatabaseName}   •   {SetupWizard.Guidance(ex)}"); }
            }
            if (IsDisposed || !active.SequenceEqual(_knownDatabases.Where(x => x.IsEnabled))) return;
            _sqlSummary.Text = !UiText.IsPersian(_settings.Language)
                ? $"SQL at {DateTime.Now:HH:mm} • {active.Length - failed.Count} of {active.Length} connected • {failed.Count} failed"
                : $"بررسی SQL در {DateTime.Now:HH:mm}   •   {active.Length - failed.Count} اتصال موفق از {active.Length}   •   {failed.Count} ناموفق";
            if (failed.Count > 0)
                OdinDialog.Show(this, string.Join("\r\n\r\n", failed), "بررسی اتصال دیتابیس‌ها", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _checkingSql = false;
            if (!IsDisposed) _checkSql.Enabled = _knownDatabases.Any(x => x.IsEnabled);
        }
    }

    private static string TimingText(DashboardResponse dashboard)
    {
        if (dashboard.Timing == null)
            return UiText.Current("برای مشاهده زمان‌بندی و آخرین موفقیت، سرویس بکاپ ویندوز را به‌روز کنید.");
        var timing = dashboard.Timing;
        var last = timing.LastSuccessUtc is DateTime lastUtc
            ? FormatDashboardTime(DateTime.SpecifyKind(lastUtc, DateTimeKind.Utc)) : "ثبت نشده";
        var next = timing.NextScheduledUtc is DateTime nextUtc
            ? FormatDashboardTime(DateTime.SpecifyKind(nextUtc, DateTimeKind.Utc)) : "تنظیم نشده";
        if (!UiText.IsPersian(UiLayout.CurrentLanguage))
            return $"Last success   {UiText.Current(last)}   •   Next   {UiText.Current(next)}   (local time)" +
                (timing.InvalidSchedules > 0 ? $"   •   Invalid schedules: {timing.InvalidSchedules}" : "");
        return $"آخرین بکاپ موفق   {last}     •     نوبت بعدی   {next}    (ساعت این رایانه)" +
               (timing.InvalidSchedules > 0 ? $"    •    {timing.InvalidSchedules} زمان‌بندی نامعتبر" : "");
    }

    private Control BuildDashboardPage()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Color.FromArgb(246, 248, 252)
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 166));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 190));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.Controls.Add(BuildToday(), 0, 0);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 306));

        var kpis = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, 20),
            Padding = Padding.Empty
        };
        for (var i = 0; i < 4; i++)
            kpis.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));

        kpis.Controls.Add(BuildKpiCard("دیتابیس‌های محافظت‌شده", _protectedValue, "از کل دیتابیس‌های فعال"), 0, 0);
        kpis.Controls.Add(BuildKpiCard("خطاهای ۲۴ ساعت اخیر", _failedValue, "عملیات ناموفق یا متوقف‌شده"), 1, 0);
        kpis.Controls.Add(BuildKpiCard("عملیات فعال", _activeJobsValue, "در صف یا در حال اجرا"), 2, 0);
        kpis.Controls.Add(BuildKpiCard("فضای آزاد بکاپ", _storageValue, "فضای مقصد محلی سرویس"), 3, 0);
        root.Controls.Add(kpis, 0, 1);

        var chartsContainer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0, 0, 0, 18),
            Padding = Padding.Empty,
            BackColor = Color.FromArgb(246, 248, 252)
        };
        chartsContainer.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        chartsContainer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var chartToolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Margin = Padding.Empty,
            Padding = new Padding(4, 2, 4, 2)
        };
        chartToolbar.Controls.Add(new Label
        {
            Text = "بازه نمودارها",
            AutoSize = true,
            Margin = new Padding(8, 8, 4, 0),
            ForeColor = Color.FromArgb(95, 105, 120)
        });

        _chartRange.DropDownStyle = ComboBoxStyle.DropDownList;
        _chartRange.Width = 110;
        _chartRange.Items.Clear();
        _chartRange.Items.AddRange(["۷ روز اخیر", "۳۰ روز اخیر"]);
        _chartRange.SelectedIndex = 1;
        _chartRange.SelectedIndexChanged += async (_, _) =>
        {
            if (IsHandleCreated && !IsDisposed)
                await RefreshDashboardChartsAsync();
        };
        chartToolbar.Controls.Add(_chartRange);
        chartsContainer.Controls.Add(chartToolbar, 0, 0);

        ConfigureCharts();

        var charts = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        charts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        charts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        charts.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _backupSizeChart.Dock = DockStyle.Fill;
        _backupStatusChart.Dock = DockStyle.Fill;
        charts.Controls.Add(_backupSizeChart, 0, 0);
        charts.Controls.Add(_backupStatusChart, 1, 0);
        chartsContainer.Controls.Add(charts, 0, 1);
        root.Controls.Add(chartsContainer, 0, 3);

        var lower = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        lower.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 56));
        lower.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44));

        _attentionList.Dock = DockStyle.Fill;
        _attentionList.FlowDirection = FlowDirection.TopDown;
        _attentionList.WrapContents = false;
        _attentionList.AutoScroll = true;
        _attentionList.Padding = new Padding(10);

        _activityList.Dock = DockStyle.Fill;
        _activityList.FlowDirection = FlowDirection.TopDown;
        _activityList.WrapContents = false;
        _activityList.AutoScroll = true;
        _activityList.Padding = new Padding(10);

        lower.Controls.Add(BuildDashboardSection("نیازمند توجه", _attentionList), 0, 0);
        lower.Controls.Add(BuildDashboardSection("فعالیت‌های اخیر", _activityList), 1, 0);
        root.Controls.Add(lower, 0, 2);

        foreach (var list in new[] { _attentionList, _activityList })
            list.SizeChanged += (_, _) =>
            {
                foreach (Control row in list.Controls) row.Width = Math.Max(240, list.ClientSize.Width - 44);
            };

        RenderEmptyList(_attentionList, "در حال دریافت وضعیت...");
        RenderEmptyList(_activityList, "در حال دریافت فعالیت‌ها...");
        return root;
    }

    private void ConfigureCharts()
    {
        _backupSizeChart.MinimumSize = new Size(0, 180);
        _backupStatusChart.MinimumSize = new Size(0, 180);
        _backupDurationChart.MinimumSize = new Size(0, 180);
        _databaseSizeChart.MinimumSize = new Size(0, 180);
        _backupSizeChart.Dock = DockStyle.Fill;
        _backupStatusChart.Dock = DockStyle.Fill;
        _backupDurationChart.Dock = DockStyle.Fill;
        _databaseSizeChart.Dock = DockStyle.Fill;

        _backupSizeChart.ChartTitle = "روند حجم بکاپ‌های موفق";
        _backupSizeChart.Kind = BackupChartKind.Line;
        _backupSizeChart.ValueFormatter = value => FormatBytes((long)value);
        _backupSizeChart.Margin = new Padding(6);

        _backupStatusChart.ChartTitle = "موفق / ناموفق";
        _backupStatusChart.Kind = BackupChartKind.Bar;
        _backupStatusChart.ValueFormatter = value => value.ToString("0");
        _backupStatusChart.Margin = new Padding(6);

        _backupDurationChart.ChartTitle = "میانگین مدت بکاپ";
        _backupDurationChart.Kind = BackupChartKind.Line;
        _backupDurationChart.ValueFormatter = FormatDurationAxis;
        _backupDurationChart.Margin = new Padding(6);

        _databaseSizeChart.ChartTitle = "آخرین حجم بکاپ هر دیتابیس";
        _databaseSizeChart.Kind = BackupChartKind.Bar;
        _databaseSizeChart.ValueFormatter = value => FormatBytes((long)value);
        _databaseSizeChart.Margin = new Padding(6);
    }

    private async Task RefreshDashboardChartsAsync()
    {
        try
        {
            var days = _chartRange.SelectedIndex == 0 ? 7 : 30;
            var stats = await _api.GetDashboardStatsAsync(days);
            if (stats is not null)
                RenderDashboardCharts(stats);
        }
        catch (Exception ex)
        {
            _backupSizeChart.SetData([]);
            _backupStatusChart.SetData([]);
            _backupDurationChart.SetData([]);
            _databaseSizeChart.SetData([]);
            _agentStatus.Text = $"● نمودارها بروزرسانی نشدند: {ex.Message}";
        }
    }

    private void RenderDashboardCharts(DashboardStatsResponse stats)
    {
        var dateLabels = stats.Daily
            .Select(x => FormatChartDate(x.DateUtc))
            .ToArray();

        _backupSizeChart.SetData(
            dateLabels,
            new BackupChartSeries(
                "حجم",
                stats.Daily
                    .Select(x => (double?)x.TotalSizeBytes)
                    .ToArray()));

        _backupStatusChart.SetData(
            dateLabels,
            new BackupChartSeries(
                "موفق",
                stats.Daily.Select(x => (double?)x.Succeeded).ToArray()),
            new BackupChartSeries(
                "ناموفق",
                stats.Daily.Select(x => (double?)x.Failed).ToArray()));

        _backupDurationChart.SetData(
            dateLabels,
            new BackupChartSeries(
                "مدت",
                stats.Daily.Select(x => x.AverageDurationSeconds).ToArray()));

        var databaseSizes = stats.DatabaseSizes
            .Where(x => x.SizeBytes.HasValue)
            .Take(10)
            .ToArray();

        _databaseSizeChart.SetData(
            databaseSizes.Select(x => ShortenLabel(x.DatabaseName, 15)).ToArray(),
            new BackupChartSeries(
                "حجم",
                databaseSizes.Select(x => (double?)x.SizeBytes!.Value).ToArray()));
    }

    private static string FormatChartDate(DateTime utc)
    {
        var local = utc.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime()
            : utc.ToLocalTime();
        if (!UiText.IsPersian(UiLayout.CurrentLanguage)) return local.ToString("MM/dd", System.Globalization.CultureInfo.InvariantCulture);
        var calendar = new System.Globalization.PersianCalendar();
        return $"{calendar.GetMonth(local):00}/{calendar.GetDayOfMonth(local):00}";
    }

    private static string FormatDurationAxis(double seconds)
    {
        if (seconds < 60)
            return $"{seconds:0}s";
        if (seconds < 3600)
            return $"{seconds / 60:0.#}m";
        return $"{seconds / 3600:0.#}h";
    }

    private static string ShortenLabel(string value, int maxLength) =>
        value.Length <= maxLength
            ? value
            : value[..Math.Max(1, maxLength - 1)] + "…";


    private Control BuildKpiCard(string title, Label value, string subtitle)
    {
        var accent = title.Contains("خطا", StringComparison.Ordinal)
            ? Color.FromArgb(239, 68, 68)
            : title.Contains("عملیات", StringComparison.Ordinal)
                ? Color.FromArgb(14, 165, 233)
                : title.Contains("فضای", StringComparison.Ordinal)
                    ? Color.FromArgb(139, 92, 246)
                    : Color.FromArgb(34, 197, 94);

        var card = new ReaLTaiizor.Controls.Panel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(8),
            Padding = new Padding(1),
            BackColor = Color.White,
            EdgeColor = Color.FromArgb(226, 232, 240)
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 3,
            Margin = Padding.Empty,
            Padding = new Padding(18, 14, 18, 14),
            BackColor = Color.White
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 6));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var accentBar = new Panel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 4, 0, 4),
            BackColor = accent
        };
        layout.Controls.Add(accentBar, 1, 0);
        layout.SetRowSpan(accentBar, 3);

        layout.Controls.Add(new Label
        {
            Text = title,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = Color.FromArgb(100, 116, 139),
            Font = new Font(Font.FontFamily, 9.5F, FontStyle.Bold)
        }, 0, 0);

        value.Text = "—";
        value.Dock = DockStyle.Fill;
        value.TextAlign = ContentAlignment.MiddleRight;
        value.Font = new Font(Font.FontFamily, 23F, FontStyle.Bold);
        value.ForeColor = Color.FromArgb(15, 23, 42);
        layout.Controls.Add(value, 0, 1);

        layout.Controls.Add(new Label
        {
            Text = subtitle,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = Color.FromArgb(148, 163, 184),
            Font = new Font(Font.FontFamily, 9F)
        }, 0, 2);

        card.Controls.Add(layout);
        return card;
    }

    private Control BuildDashboardSection(string title, Control content)
    {
        var card = new ReaLTaiizor.Controls.Panel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(8),
            Padding = new Padding(1),
            BackColor = Color.White,
            EdgeColor = Color.FromArgb(226, 232, 240)
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Color.White
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        layout.Controls.Add(new Label
        {
            Text = title,
            Dock = DockStyle.Fill,
            Padding = new Padding(18, 0, 18, 0),
            TextAlign = ContentAlignment.MiddleRight,
            Font = new Font(Font.FontFamily, 11F, FontStyle.Bold),
            ForeColor = Color.FromArgb(30, 41, 59)
        }, 0, 0);

        content.Margin = new Padding(10, 0, 10, 10);
        layout.Controls.Add(content, 0, 1);
        card.Controls.Add(layout);
        return card;
    }

    private void RenderDashboard(DashboardResponse dashboard)
    {
        _timing.Text = TimingText(dashboard);
        _protectedValue.Text = $"{dashboard.ProtectedDatabases} / {dashboard.EnabledDatabases}";
        _failedValue.Text = dashboard.FailedJobsLast24Hours.ToString();
        _activeJobsValue.Text = dashboard.ActiveJobs.ToString();
        _storageValue.Text = FormatBytes(dashboard.StorageFreeBytes);

        _attentionList.SuspendLayout();
        while (_attentionList.Controls.Count > 0) _attentionList.Controls[0].Dispose();
        if (dashboard.Attention.Count == 0)
        {
            RenderEmptyList(_attentionList, "مورد مهمی نیازمند توجه نیست.");
        }
        else
        {
            foreach (var item in dashboard.Attention)
                _attentionList.Controls.Add(BuildAttentionRow(item));
        }
        _attentionList.ResumeLayout();

        _activityList.SuspendLayout();
        while (_activityList.Controls.Count > 0) _activityList.Controls[0].Dispose();
        if (dashboard.RecentActivity.Count == 0)
        {
            RenderEmptyList(_activityList, "هنوز سابقه بکاپی ثبت نشده است.");
        }
        else
        {
            foreach (var item in dashboard.RecentActivity)
                _activityList.Controls.Add(BuildActivityRow(item));
        }
        _activityList.ResumeLayout();
    }

    private Control BuildAttentionRow(DashboardAttentionResponse item)
    {
        var critical = string.Equals(item.Severity, "critical", StringComparison.OrdinalIgnoreCase);
        var panel = new Panel
        {
            Width = Math.Max(320, _attentionList.ClientSize.Width - 32),
            Height = 82,
            Margin = new Padding(2, 2, 2, 8),
            Padding = new Padding(12),
            BackColor = critical
                ? Color.FromArgb(255, 244, 244)
                : Color.FromArgb(255, 249, 235),
            BorderStyle = BorderStyle.FixedSingle
        };

        panel.Controls.Add(new Label
        {
            Text = $"{(critical ? "●" : "▲")} {item.DatabaseName} — {item.Title}\r\n{item.Message}",
            Dock = DockStyle.Fill,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = critical ? Color.FromArgb(150, 45, 45) : Color.FromArgb(140, 95, 25)
        });
        var open = CreateToolbarButton("بررسی");
        open.AutoSize = false;
        open.Width = LogicalToDeviceUnits(80);
        open.Dock = DockStyle.Left;
        open.Click += async (_, _) =>
        {
            if (item.DatabaseId == Guid.Empty) ShowPage("alerts");
            else await ShowDatabaseDetailsAsync(item.DatabaseId);
        };
        panel.Controls.Add(open);
        return panel;
    }

    private Control BuildActivityRow(DashboardActivityResponse item)
    {
        var succeeded = item.Status == 2;
        var verifyFailed = item.VerificationStatus == 3;
        var statusText = succeeded
            ? verifyFailed ? "فایل ساخته شد، بررسی سلامت ناموفق" : "موفق"
            : item.Status == 3 ? "ناموفق" : "در حال انجام";

        var panel = new Panel
        {
            Width = Math.Max(300, _activityList.ClientSize.Width - 32),
            Height = 70,
            Margin = new Padding(2, 2, 2, 8),
            Padding = new Padding(12),
            BackColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle
        };

        panel.Controls.Add(new Label
        {
            Text = $"{item.DatabaseName}   •   {statusText}\r\n{FormatBytes(item.SizeBytes)}   •   {FormatDashboardTime(item.CompletedAtUtc ?? item.StartedAtUtc)}",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = Color.FromArgb(55, 65, 80)
        });
        var history = CreateToolbarButton("سوابق");
        history.AutoSize = false;
        history.Width = LogicalToDeviceUnits(76);
        history.Dock = DockStyle.Left;
        history.Click += (_, _) => ShowPage("backups");
        panel.Controls.Add(history);
        return panel;
    }

    private static void RenderEmptyList(Control host, string text)
    {
        host.Controls.Add(new Label
        {
            Text = text,
            Width = 420,
            Height = 56,
            Margin = new Padding(6),
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = Color.FromArgb(125, 135, 150)
        });
    }

    private static string FormatBytes(long? value)
    {
        if (value is null)
            return "نامشخص";

        var bytes = value.Value;
        if (bytes < 1024) return $"{bytes:N0} بایت";
        if (bytes < 1024L * 1024) return $"{bytes / 1024d:0.0} کیلوبایت";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024d * 1024):0.0} مگابایت";
        return $"{bytes / (1024d * 1024 * 1024):0.00} گیگابایت";
    }

    private static string FormatDashboardTime(DateTime utc)
    {
        var local = utc.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime()
            : utc.ToLocalTime();
        if (!UiText.IsPersian(UiLayout.CurrentLanguage)) return local.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        var calendar = new System.Globalization.PersianCalendar();
        return $"{calendar.GetYear(local):0000}/{calendar.GetMonth(local):00}/{calendar.GetDayOfMonth(local):00} {local:HH:mm}";
    }

    private Control BuildBackupsPage()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Color.FromArgb(245, 247, 250)
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 42));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 58));

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Margin = new Padding(0, 0, 0, 10),
            Padding = new Padding(4)
        };

        var refresh = new Button
        {
            Text = "بروزرسانی",
            AutoSize = true,
            Height = 36
        };
        refresh.Click += async (_, _) => await RefreshBackupsPageAsync();

        _backupDatabaseFilter.DropDownStyle = ComboBoxStyle.DropDownList;
        _backupDatabaseFilter.Width = 190;
        _backupDatabaseFilter.SelectedIndexChanged += (_, _) => ApplyBackupsFilters();

        _backupStatusFilter.DropDownStyle = ComboBoxStyle.DropDownList;
        _backupStatusFilter.Width = 150;
        _backupStatusFilter.Items.AddRange(
        [
            "همه وضعیت‌ها",
            "در صف",
            "در حال اجرا",
            "موفق",
            "ناموفق",
            "متوقف‌شده"
        ]);
        _backupStatusFilter.SelectedIndex = 0;
        _backupStatusFilter.SelectedIndexChanged += (_, _) => ApplyBackupsFilters();

        toolbar.Controls.Add(refresh);
        toolbar.Controls.Add(_backupStatusFilter);
        toolbar.Controls.Add(new Label
        {
            Text = "وضعیت",
            AutoSize = true,
            Margin = new Padding(8, 9, 3, 0)
        });
        toolbar.Controls.Add(_backupDatabaseFilter);
        toolbar.Controls.Add(new Label
        {
            Text = "دیتابیس",
            AutoSize = true,
            Margin = new Padding(8, 9, 3, 0)
        });
        root.Controls.Add(toolbar, 0, 0);

        _downloadable.CheckedChanged += (_, _) => ApplyBackupsFilters();
        toolbar.Controls.Add(_downloadable);
        toolbar.Controls.Add(_historyCount);
        toolbar.AutoScroll = true;
        ConfigureJobsGrid();
        ConfigureBackupHistoryGrid();

        root.Controls.Add(BuildBackupsSection("عملیات بکاپ", _jobsGrid), 0, 1);
        root.Controls.Add(BuildBackupsSection("تاریخچه بکاپ", _backupHistoryGrid), 0, 2);

        return root;
    }

    private Control BuildBackupsSection(string title, Control content)
    {
        var card = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0, 6, 0, 6),
            Padding = new Padding(1),
            BackColor = Color.White,
            CellBorderStyle = TableLayoutPanelCellBorderStyle.Single
        };
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        card.Controls.Add(new Label
        {
            Text = title,
            Dock = DockStyle.Fill,
            Padding = new Padding(14, 0, 14, 0),
            TextAlign = ContentAlignment.MiddleRight,
            Font = new Font(Font.FontFamily, 11F, FontStyle.Bold),
            ForeColor = Color.FromArgb(45, 55, 70)
        }, 0, 0);
        card.Controls.Add(content, 0, 1);
        return card;
    }

    private void ConfigureJobsGrid()
    {
        ConfigureReadOnlyGrid(_jobsGrid);
        _jobsGrid.Columns.Clear();
        _jobsGrid.Columns.Add("Database", "دیتابیس");
        _jobsGrid.Columns.Add("Status", "وضعیت");
        _jobsGrid.Columns.Add("Stage", "مرحله");
        _jobsGrid.Columns.Add("Progress", "پیشرفت");
        _jobsGrid.Columns.Add("Started", "شروع");
        _jobsGrid.Columns.Add("Updated", "آخرین تغییر");
        _jobsGrid.Columns.Add("Error", "خطا");
    }

    private static string? DownloadBlock(BackupHistoryOverviewResponse backup) => backup switch
    {
        { Status: 3 } => "ساخت بکاپ ناموفق بود. ستون خطا و مسیر ذخیره را بررسی کنید.",
        { Status: not 2 } => "ساخت بکاپ کامل نشده است. پس از پایان عملیات F5 را بزنید.",
        { VerificationStatus: 3 } => "بررسی سلامت ناموفق بود. یک بکاپ سالم دیگر انتخاب کنید.",
        { VerificationStatus: 1 } => "بررسی سلامت هنوز تمام نشده است. کمی بعد F5 را بزنید.",
        { LocalFileAvailable: false } => "نسخه محلی در دسترس نیست. مسیر ذخیره و مقصدهای نسخه دوم را بررسی کنید.",
        _ => null
    };

    private void ConfigureBackupHistoryGrid()
    {
        ConfigureReadOnlyGrid(_backupHistoryGrid);
        _backupHistoryGrid.Columns.Clear();
        _backupHistoryGrid.Columns.Add("Database", "دیتابیس");
        _backupHistoryGrid.Columns.Add("Date", "زمان");
        _backupHistoryGrid.Columns.Add("Status", "وضعیت");
        _backupHistoryGrid.Columns.Add("Verify", "سلامت");
        _backupHistoryGrid.Columns.Add("Size", "حجم");
        _backupHistoryGrid.Columns.Add("Duration", "مدت");
        _backupHistoryGrid.Columns.Add("Local", "فایل محلی");
        _backupHistoryGrid.Columns.Add("Error", "خطا");
        _backupHistoryGrid.Columns.Add(new DataGridViewButtonColumn { Name = "Download", HeaderText = "دریافت" });
        _backupHistoryGrid.Columns["Download"]!.DisplayIndex = 1;
        _backupHistoryGrid.Columns["Date"]!.MinimumWidth = LogicalToDeviceUnits(155);
        _backupHistoryGrid.Columns["Download"]!.MinimumWidth = LogicalToDeviceUnits(78);
        _backupHistoryGrid.CellContentClick += async (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex != _backupHistoryGrid.Columns["Download"]!.Index ||
                _backupHistoryGrid.Rows[e.RowIndex].Tag is not Guid id) return;
            var backup = _backupOverview?.Backups.FirstOrDefault(b => b.Id == id);
            if (backup == null) return;
            if (DownloadBlock(backup) is string reason)
            {
                OdinDialog.Show(this, reason, "دلیل در دسترس نبودن دانلود");
                return;
            }
            await _api.DownloadBackupAsync(id, backup.SizeBytes);
        };
    }

    private static void ConfigureReadOnlyGrid(DataGridView grid)
    {
        grid.Dock = DockStyle.Fill;
        grid.ReadOnly = true;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.MultiSelect = false;
        grid.RowHeadersVisible = false;
        grid.BackgroundColor = Color.White;
        grid.BorderStyle = BorderStyle.None;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersHeight = 48;
        grid.RowTemplate.Height = 44;
        grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(248, 250, 252);
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Color.FromArgb(51, 65, 85);
        grid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI", 9.5F, FontStyle.Bold);
        grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(6, 0, 6, 0);
        grid.DefaultCellStyle.BackColor = Color.White;
        grid.DefaultCellStyle.ForeColor = Color.FromArgb(51, 65, 85);
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(239, 246, 255);
        grid.DefaultCellStyle.SelectionForeColor = Color.FromArgb(29, 78, 216);
        grid.DefaultCellStyle.Padding = new Padding(6, 0, 6, 0);
        grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(250, 252, 255);
        grid.GridColor = Color.FromArgb(226, 232, 240);
    }

    private async Task RefreshBackupsPageAsync()
    {
        try
        {
            _backupOverview = await _api.GetBackupOverviewAsync(300);
            PopulateBackupDatabaseFilter();
            ApplyBackupsFilters();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private void PopulateBackupDatabaseFilter()
    {
        if (_backupOverview is null)
            return;

        var previous = _backupDatabaseFilter.SelectedItem as BackupDatabaseFilterItem;
        var previousId = previous?.Id;

        var databases = _backupOverview.Jobs
            .Select(x => new BackupDatabaseFilterItem(x.DatabaseEndpointId, x.DatabaseName))
            .Concat(_backupOverview.Backups.Select(x =>
                new BackupDatabaseFilterItem(x.DatabaseEndpointId, x.DatabaseName)))
            .GroupBy(x => x.Id)
            .Select(x => x.First())
            .OrderBy(x => x.Name)
            .ToList();

        _backupDatabaseFilter.BeginUpdate();
        _backupDatabaseFilter.Items.Clear();
        _backupDatabaseFilter.Items.Add(new BackupDatabaseFilterItem(null, "همه دیتابیس‌ها"));
        foreach (var item in databases)
            _backupDatabaseFilter.Items.Add(item);

        var selectedIndex = 0;
        if (previousId.HasValue)
        {
            for (var i = 0; i < _backupDatabaseFilter.Items.Count; i++)
            {
                if (_backupDatabaseFilter.Items[i] is BackupDatabaseFilterItem item &&
                    item.Id == previousId)
                {
                    selectedIndex = i;
                    break;
                }
            }
        }

        _backupDatabaseFilter.SelectedIndex = selectedIndex;
        _backupDatabaseFilter.EndUpdate();
    }

    private void ApplyBackupsFilters()
    {
        if (_backupOverview is null)
            return;

        var databaseId = (_backupDatabaseFilter.SelectedItem as BackupDatabaseFilterItem)?.Id;
        var statusFilter = _backupStatusFilter.SelectedIndex - 1;

        var jobs = _backupOverview.Jobs
            .Where(x => !databaseId.HasValue || x.DatabaseEndpointId == databaseId.Value)
            .Where(x => statusFilter < 0 || x.Status == statusFilter)
            .OrderByDescending(x => x.CreatedAtUtc)
            .ToList();

        _jobsGrid.Rows.Clear();
        foreach (var job in jobs)
        {
            var rowIndex = _jobsGrid.Rows.Add(
                job.DatabaseName,
                FormatJobStatus(job.Status),
                FormatJobStage(job.Stage),
                job.Percent.HasValue ? $"{job.Percent.Value}٪" : "—",
                FormatDashboardTime(job.StartedAtUtc ?? job.CreatedAtUtc),
                FormatDashboardTime(job.UpdatedAtUtc),
                job.ErrorMessage ?? "—");

            var row = _jobsGrid.Rows[rowIndex];
            row.Tag = job.Id;
            if (job.Status is 3 or 4)
                row.DefaultCellStyle.ForeColor = IsOdinDarkTheme ? Color.FromArgb(252, 165, 165) : Color.FromArgb(155, 55, 55);
            else if (job.Status == 1)
                row.DefaultCellStyle.ForeColor = IsOdinDarkTheme ? Color.FromArgb(147, 197, 253) : Color.FromArgb(45, 95, 155);
        }

        var backups = _backupOverview.Backups
            .Where(x => !databaseId.HasValue || x.DatabaseEndpointId == databaseId.Value)
            .Where(x => statusFilter < 0 || x.Status == statusFilter)
            .Where(x => !_downloadable.Checked || DownloadBlock(x) == null)
            .OrderByDescending(x => x.StartedAtUtc)
            .ToList();

        _historyCount.Text = backups.Count == 0 ? UiText.Current("بدون نتیجه")
            : UiText.IsPersian(_settings.Language) ? $"{backups.Count} بکاپ" : $"{backups.Count} backups";
        _backupHistoryGrid.Rows.Clear();
        foreach (var backup in backups)
        {
            var duration = backup.CompletedAtUtc.HasValue
                ? FormatDurationAxis(Math.Max(
                    0,
                    (backup.CompletedAtUtc.Value - backup.StartedAtUtc).TotalSeconds))
                : "—";

            var rowIndex = _backupHistoryGrid.Rows.Add(
                backup.DatabaseName,
                FormatDashboardTime(backup.CompletedAtUtc ?? backup.StartedAtUtc),
                FormatBackupStatus(backup.Status),
                FormatVerificationStatus(backup.VerificationStatus),
                FormatBytes(backup.SizeBytes),
                duration,
                backup.LocalFileAvailable ? "موجود" : "ناموجود",
                backup.Error ?? "—");

            var row = _backupHistoryGrid.Rows[rowIndex];
            row.Tag = backup.Id;
            var reason = DownloadBlock(backup);
            row.Cells["Download"].Value = UiText.Current(reason == null ? "دانلود" : "چرا؟");
            row.Cells["Download"].ToolTipText = reason ?? "ذخیره فایل بکاپ روی این رایانه";
            if (backup.Status == 3 || backup.VerificationStatus == 3)
                row.DefaultCellStyle.ForeColor = IsOdinDarkTheme ? Color.FromArgb(252, 165, 165) : Color.FromArgb(155, 55, 55);
        }
    }

    private static string FormatJobStatus(int status) => status switch
    {
        0 => "در صف",
        1 => "در حال اجرا",
        2 => "موفق",
        3 => "ناموفق",
        4 => "متوقف‌شده",
        _ => "نامشخص"
    };

    private static string FormatJobStage(string? stage) => stage?.ToLowerInvariant() switch
    {
        "queued" => "در صف",
        "backup" => "ساخت بکاپ",
        "verify" => "بررسی سلامت",
        "replicating" => "ارسال نسخه دوم",
        "retention" => "پاک‌سازی نسخه‌های قدیمی",
        "complete" => "کامل",
        "failed" => "ناموفق",
        "interrupted" => "متوقف‌شده",
        _ => string.IsNullOrWhiteSpace(stage) ? "—" : stage
    };

    private sealed record BackupDatabaseFilterItem(Guid? Id, string Name)
    {
        public override string ToString() => Name;
    }

    private Control BuildStoragePage()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Color.FromArgb(245, 247, 250)
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 142));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var local = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, 16),
            Padding = new Padding(16),
            BackColor = Color.White,
            CellBorderStyle = TableLayoutPanelCellBorderStyle.Single
        };
        local.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        local.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28));
        local.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));

        _localStoragePath.Dock = DockStyle.Fill;
        _localStoragePath.TextAlign = ContentAlignment.MiddleRight;
        _localStoragePath.Font = new Font(Font.FontFamily, 10F, FontStyle.Bold);
        _localStoragePath.RightToLeft = RightToLeft.No;

        _localStorageFree.Dock = DockStyle.Fill;
        _localStorageFree.TextAlign = ContentAlignment.MiddleRight;
        _localStorageFree.Font = new Font(Font.FontFamily, 17F, FontStyle.Bold);

        _localStorageStatus.Dock = DockStyle.Fill;
        _localStorageStatus.TextAlign = ContentAlignment.MiddleRight;

        local.Controls.Add(WrapStorageMetric("مسیر محلی", _localStoragePath), 0, 0);
        local.Controls.Add(WrapStorageMetric("فضای آزاد", _localStorageFree), 1, 0);
        local.Controls.Add(WrapStorageMetric("وضعیت", _localStorageStatus), 2, 0);
        root.Controls.Add(local, 0, 0);

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Margin = new Padding(0, 0, 0, 10),
            Padding = new Padding(4)
        };

        var refresh = new Button { Text = "بروزرسانی", AutoSize = true, Height = 42, Padding = new Padding(12, 3, 12, 3) };
        refresh.Click += async (_, _) => await RefreshStoragePageAsync();

        var test = new Button { Text = "تست اتصال", AutoSize = true, Height = 36 };
        test.Click += async (_, _) => await TestSelectedStorageAsync();

        var edit = new Button { Text = "ویرایش", AutoSize = true, Height = 36 };
        edit.Click += async (_, _) => await EditSelectedStorageAsync();

        var toggle = new Button { Text = "فعال / غیرفعال", AutoSize = true, Height = 36 };
        toggle.Click += async (_, _) => await ToggleSelectedStorageAsync();

        var replicaSetup = new Button { Text = "مقصدهای نسخه دوم", AutoSize = true, Height = 36 };
        replicaSetup.Click += (_, _) =>
        {
            using var dialog = new ReplicaSetupForm(_api);
            dialog.ShowDialog(this);
            _ = RefreshStoragePageAsync();
        };

        var replicaReceiver = new Button { Text = "محل دریافت روی این سرور", AutoSize = true, Height = 36 };
        replicaReceiver.Click += (_, _) =>
        {
            using var dialog = new ReplicaReceiverForm(_api);
            dialog.ShowDialog(this);
            _ = RefreshStoragePageAsync();
        };

        toolbar.Controls.Add(refresh);
        toolbar.Controls.Add(test);
        toolbar.Controls.Add(edit);
        toolbar.Controls.Add(toggle);
        toolbar.Controls.Add(replicaSetup);
        toolbar.Controls.Add(replicaReceiver);
        root.Controls.Add(toolbar, 0, 1);

        ConfigureReadOnlyGrid(_storageGrid);
        _storageGrid.Columns.Clear();
        _storageGrid.Columns.Add("Name", "نام");
        _storageGrid.Columns.Add("Type", "نوع");
        _storageGrid.Columns.Add("Status", "وضعیت");
        _storageGrid.Columns.Add("Endpoint", "مسیر / حساب / مقصد");
        _storageGrid.Columns.Add("Databases", "دیتابیس‌ها");
        _storageGrid.Columns.Add("Success", "ارسال موفق");
        _storageGrid.Columns.Add("Failed", "ارسال ناموفق");
        _storageGrid.Columns.Add("LastSuccess", "آخرین موفقیت");
        _storageGrid.Columns.Add("LastError", "آخرین خطا");
        root.Controls.Add(BuildBackupsSection("مقصدهای ذخیره‌سازی", _storageGrid), 0, 2);

        return root;
    }

    private Control WrapStorageMetric(string title, Control value)
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Padding = new Padding(8)
        };
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.Controls.Add(new Label
        {
            Text = title,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = Color.FromArgb(110, 120, 135)
        }, 0, 0);
        panel.Controls.Add(value, 0, 1);
        return panel;
    }

    private async Task RefreshStoragePageAsync()
    {
        try
        {
            _storageOverview = await _api.GetStorageOverviewAsync();
            if (_storageOverview is null)
                return;

            _localStoragePath.Text = _storageOverview.Local.Directory;
            _localStorageFree.Text = FormatBytes(_storageOverview.Local.FreeBytes);
            _localStorageStatus.Text = _storageOverview.Local.Exists && _storageOverview.Local.Writable
                ? "● سالم و قابل نوشتن"
                : _storageOverview.Local.Exists
                    ? "▲ مسیر وجود دارد ولی قابل نوشتن نیست"
                    : "● مسیر در دسترس نیست";

            _localStorageStatus.ForeColor =
                _storageOverview.Local.Exists && _storageOverview.Local.Writable
                    ? Color.FromArgb(38, 130, 86)
                    : Color.FromArgb(160, 65, 55);

            _storageGrid.Rows.Clear();
            foreach (var target in _storageOverview.Targets)
            {
                var endpoint = target.Type switch
                {
                    2 => target.AccountEmail ?? target.FolderId ?? "Google Drive",
                    5 => target.BaseUrl ?? "OdinVault Replica",
                    _ => target.FolderId ?? "—"
                };

                var status = !target.IsEnabled
                    ? "غیرفعال"
                    : target.IsConnected
                        ? "متصل"
                        : "نیاز به اتصال";

                var rowIndex = _storageGrid.Rows.Add(
                    target.Name,
                    FormatStorageType(target.Type),
                    status,
                    endpoint,
                    target.LinkedDatabases,
                    target.SucceededReplicas,
                    target.FailedReplicas,
                    target.LastSuccessAtUtc is DateTime success
                        ? FormatDashboardTime(success)
                        : "—",
                    target.LastError ?? "—");

                var row = _storageGrid.Rows[rowIndex];
                row.Tag = target.Id;
                if (!target.IsEnabled)
                    row.DefaultCellStyle.ForeColor = Color.FromArgb(120, 125, 135);
                else if (!target.IsConnected || !string.IsNullOrWhiteSpace(target.LastError))
                    row.DefaultCellStyle.ForeColor = Color.FromArgb(155, 70, 55);
            }
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private StorageTargetOverviewResponse? GetSelectedStorageTarget()
    {
        if (_storageOverview is null ||
            _storageGrid.CurrentRow?.Tag is not Guid id)
            return null;

        return _storageOverview.Targets.FirstOrDefault(x => x.Id == id);
    }

    private async Task TestSelectedStorageAsync()
    {
        var target = GetSelectedStorageTarget();
        if (target is null)
        {
            OdinDialog.Show(this, "ابتدا یک مقصد را انتخاب کنید.", "OdinVault", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        try
        {
            SetBusy(true);
            var result = await _api.TestStorageTargetAsync(target.Id);
            OdinDialog.Show(
                this,
                result?.Message ?? (result?.Success == true ? "اتصال موفق بود." : "تست اتصال ناموفق بود."),
                "تست اتصال",
                MessageBoxButtons.OK,
                result?.Success == true ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            await RefreshStoragePageAsync();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task EditSelectedStorageAsync()
    {
        var target = GetSelectedStorageTarget();
        if (target is null)
        {
            OdinDialog.Show(this, "ابتدا یک مقصد را انتخاب کنید.", "OdinVault", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var dialog = new StorageTargetEditForm(target);
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        try
        {
            SetBusy(true);
            await _api.UpdateStorageTargetAsync(target.Id, dialog.Request);
            await RefreshStoragePageAsync();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task ToggleSelectedStorageAsync()
    {
        var target = GetSelectedStorageTarget();
        if (target is null)
        {
            OdinDialog.Show(this, "ابتدا یک مقصد را انتخاب کنید.", "OdinVault", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var request = new UpdateStorageTargetClientRequest(
            target.Name,
            target.FolderId,
            !target.IsEnabled,
            target.BaseUrl,
            null);

        try
        {
            SetBusy(true);
            await _api.UpdateStorageTargetAsync(target.Id, request);
            await RefreshStoragePageAsync();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private static string FormatStorageType(int type) => type switch
    {
        1 => "Local",
        2 => "Google Drive",
        3 => "S3",
        4 => "SFTP",
        5 => "OdinVault Replica",
        _ => "نامشخص"
    };

    private Control BuildRestorePage()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(20),
            BackColor = Color.White,
            CellBorderStyle = TableLayoutPanelCellBorderStyle.Single
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 86));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));

        root.Controls.Add(new Label
        {
            Text = "بازیابی در دیتابیس جدید",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            Font = new Font(Font.FontFamily, 18F, FontStyle.Bold),
            ForeColor = Color.FromArgb(42, 52, 68)
        }, 0, 0);

        root.Controls.Add(new Label
        {
            Text =
                "یک بکاپ موفق انتخاب کنید که فایل آن روی رایانه سرویس موجود باشد.\r\n\r\n" +
                "• دیتابیس مقصد باید نام جدید داشته باشد.\r\n" +
                "• دیتابیس‌های موجود جایگزین نمی‌شوند.\r\n" +
                "• قبل از اجرا، سلامت بکاپ و فهرست فایل‌ها بررسی می‌شود.\r\n" +
                "• مسیر MDF/LDF از مسیرهای پیش‌فرض خود SQL Server ساخته می‌شود.\r\n" +
                "• اگر سرور در حال بکاپ یا بازیابی است، تا پایان عملیات صبر کنید.",
            Dock = DockStyle.Fill,
            Padding = new Padding(18),
            TextAlign = ContentAlignment.TopRight,
            ForeColor = Color.FromArgb(75, 85, 100),
            Font = new Font(Font.FontFamily, 11F)
        }, 0, 1);

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(8)
        };

        var start = new Button
        {
            Text = "انتخاب بکاپ و بررسی مقصد",
            AutoSize = true,
            Height = 40,
            Padding = new Padding(14, 2, 14, 2)
        };
        start.Click += (_, _) =>
        {
            using var wizard = new RestoreWizardForm(_api);
            wizard.ShowDialog(this);
        };
        actions.Controls.Add(start);
        root.Controls.Add(actions, 0, 2);

        return root;
    }

    private Control BuildAlertsPage()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Color.FromArgb(245, 247, 250)
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Margin = new Padding(0, 0, 0, 10),
            Padding = new Padding(4)
        };

        var refresh = new Button
        {
            Text = "بروزرسانی",
            AutoSize = true,
            Height = 36
        };
        refresh.Click += async (_, _) => await RefreshAlertsPageAsync();

        var markSelected = new Button
        {
            Text = "تأیید / پاک کردن هشدار",
            AutoSize = true,
            Height = 36
        };
        markSelected.Click += async (_, _) => await MarkSelectedAlertReadAsync();

        var markAll = new Button
        {
            Text = "تأیید همه خطاهای قبلی",
            AutoSize = true,
            Height = 36
        };
        markAll.Click += async (_, _) => await MarkAllAlertsReadAsync();

        _alertReadFilter.DropDownStyle = ComboBoxStyle.DropDownList;
        _alertReadFilter.Width = 145;
        _alertReadFilter.Items.AddRange(["همه", "خوانده‌نشده", "خوانده‌شده"]);
        _alertReadFilter.SelectedIndex = 0;
        _alertReadFilter.SelectedIndexChanged += (_, _) => ApplyAlertFilters();

        _alertSeverityFilter.DropDownStyle = ComboBoxStyle.DropDownList;
        _alertSeverityFilter.Width = 140;
        _alertSeverityFilter.Items.AddRange(["همه شدت‌ها", "بحرانی", "هشدار"]);
        _alertSeverityFilter.SelectedIndex = 0;
        _alertSeverityFilter.SelectedIndexChanged += (_, _) => ApplyAlertFilters();

        toolbar.Controls.Add(refresh);
        toolbar.Controls.Add(markSelected);
        toolbar.Controls.Add(markAll);
        toolbar.Controls.Add(_alertReadFilter);
        toolbar.Controls.Add(new Label
        {
            Text = "وضعیت",
            AutoSize = true,
            Margin = new Padding(8, 9, 3, 0)
        });
        toolbar.Controls.Add(_alertSeverityFilter);
        toolbar.Controls.Add(new Label
        {
            Text = "شدت",
            AutoSize = true,
            Margin = new Padding(8, 9, 3, 0)
        });
        root.Controls.Add(toolbar, 0, 0);

        ConfigureReadOnlyGrid(_alertsGrid);
        _alertsGrid.Columns.Clear();
        _alertsGrid.Columns.Add("Read", "وضعیت");
        _alertsGrid.Columns.Add("Severity", "شدت");
        _alertsGrid.Columns.Add("Category", "نوع");
        _alertsGrid.Columns.Add("Database", "دیتابیس / منبع");
        _alertsGrid.Columns.Add("Title", "عنوان");
        _alertsGrid.Columns.Add("Message", "جزئیات");
        _alertsGrid.Columns.Add("Occurred", "زمان");
        _alertsGrid.CellDoubleClick += async (_, e) =>
        {
            if (e.RowIndex >= 0)
                await OpenAlertAsync(_alertsGrid.Rows[e.RowIndex]);
        };

        root.Controls.Add(BuildBackupsSection("فهرست هشدارها", _alertsGrid), 0, 1);
        return root;
    }

    private async Task RefreshAlertsPageAsync()
    {
        try
        {
            _alertsOverview = await _api.GetAlertsAsync(includeRead: true);
            UpdateAlertNavigationBadge(_alertsOverview?.UnreadCount ?? 0);
            ApplyAlertFilters();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private void ApplyAlertFilters()
    {
        if (_alertsOverview is null)
            return;

        IEnumerable<AlertClientResponse> alerts = _alertsOverview.Alerts;

        alerts = _alertReadFilter.SelectedIndex switch
        {
            1 => alerts.Where(x => !x.IsRead),
            2 => alerts.Where(x => x.IsRead),
            _ => alerts
        };

        alerts = _alertSeverityFilter.SelectedIndex switch
        {
            1 => alerts.Where(x => string.Equals(x.Severity, "critical", StringComparison.OrdinalIgnoreCase)),
            2 => alerts.Where(x => string.Equals(x.Severity, "warning", StringComparison.OrdinalIgnoreCase)),
            _ => alerts
        };

        _alertsGrid.Rows.Clear();
        foreach (var alert in alerts
                     .OrderBy(x => x.IsRead)
                     .ThenBy(x => x.Severity == "critical" ? 0 : 1)
                     .ThenByDescending(x => x.OccurredAtUtc))
        {
            var rowIndex = _alertsGrid.Rows.Add(
                alert.IsRead ? "خوانده‌شده" : "جدید",
                FormatAlertSeverity(alert.Severity),
                FormatAlertCategory(alert.Category),
                alert.DatabaseName,
                alert.Title,
                alert.Message,
                FormatDashboardTime(alert.OccurredAtUtc));

            var row = _alertsGrid.Rows[rowIndex];
            row.Tag = alert;

            if (!alert.IsRead)
                row.DefaultCellStyle.Font = new Font(_alertsGrid.Font, FontStyle.Bold);

            row.DefaultCellStyle.ForeColor = alert.Severity == "critical"
                ? Color.FromArgb(155, 50, 50)
                : Color.FromArgb(145, 95, 25);
        }
    }

    private async Task MarkSelectedAlertReadAsync()
    {
        if (_alertsGrid.CurrentRow?.Tag is not AlertClientResponse alert)
        {
            OdinDialog.Show(
                this,
                "ابتدا یک هشدار را انتخاب کنید.",
                "OdinVault",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        if (!alert.IsRead)
            await _api.MarkAlertsReadAsync([alert.Key]);

        await RefreshAlertsPageAsync();
        await RefreshAllAsync(showErrors: false);
    }

    private async Task MarkAllAlertsReadAsync()
    {
        if (_alertsOverview is null)
            return;

        var unreadKeys = _alertsOverview.Alerts
            .Where(x => !x.IsRead)
            .Select(x => x.Key)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (unreadKeys.Length == 0)
            return;

        await _api.MarkAlertsReadAsync(unreadKeys);
        await RefreshAlertsPageAsync();
        await RefreshAllAsync(showErrors: false);
    }

    private async Task OpenAlertAsync(DataGridViewRow row)
    {
        if (row.Tag is not AlertClientResponse alert)
            return;

        if (!alert.IsRead)
        {
            try
            {
                await _api.MarkAlertsReadAsync([alert.Key]);
            }
            catch
            {
                // Navigation should still work if acknowledgement cannot be persisted.
            }
        }

        switch (alert.Category)
        {
            case "backup":
            case "verify":
            case "job":
                ShowPage("backups");
                break;
            case "replica":
            case "storage":
                ShowPage("storage");
                break;
            case "protection":
                if (alert.DatabaseId is Guid databaseId)
                    await ShowDatabaseDetailsAsync(databaseId);
                else
                    ShowPage("databases");
                break;
            default:
                ShowPage("dashboard");
                break;
        }

        _ = RefreshAllAsync();
    }

    private void UpdateAlertNavigationBadge(int unreadCount)
    {
        var title = UiText.Get("nav.alerts", _settings.Language);
        Caption("alerts", unreadCount > 0 ? $"{title} ({unreadCount})" : title);
    }

    private static string FormatAlertSeverity(string severity) =>
        severity.Equals("critical", StringComparison.OrdinalIgnoreCase)
            ? "بحرانی"
            : severity.Equals("warning", StringComparison.OrdinalIgnoreCase)
                ? "هشدار"
                : "اطلاع";

    private static string FormatAlertCategory(string category) => category switch
    {
        "backup" => "بکاپ",
        "verify" => "بررسی سلامت",
        "replica" => "ارسال نسخه دوم",
        "job" => "عملیات",
        "protection" => "حفاظت",
        "storage" => "فضا",
        "health" => "Agent",
        _ => category
    };

    private Control BuildReportsPage()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Color.FromArgb(245, 247, 250)
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 190));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 265));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Margin = new Padding(0, 0, 0, 10),
            Padding = new Padding(4)
        };

        var refresh = CreateToolbarButton("بروزرسانی");
        refresh.Click += async (_, _) => await RefreshReportsPageAsync();

        var export = CreateToolbarButton("خروجی CSV برای Excel", primary: true);
        export.Click += (_, _) => ExportBackupReportCsv();

        _reportRange.DropDownStyle = ComboBoxStyle.DropDownList;
        _reportRange.Width = 130;
        _reportRange.Items.AddRange(["۷ روز", "۳۰ روز", "۹۰ روز"]);
        _reportRange.SelectedIndex = 1;
        _reportRange.SelectedIndexChanged += async (_, _) =>
        {
            if (IsHandleCreated && !IsDisposed)
                await RefreshReportsPageAsync();
        };

        toolbar.Controls.Add(refresh);
        toolbar.Controls.Add(export);
        toolbar.Controls.Add(_reportRange);
        toolbar.Controls.Add(new Label
        {
            Text = "بازه گزارش",
            AutoSize = true,
            Margin = new Padding(8, 9, 3, 0)
        });
        root.Controls.Add(toolbar, 0, 0);

        var kpis = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, 18),
            Padding = new Padding(0, 4, 0, 4)
        };
        for (var i = 0; i < 4; i++)
            kpis.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));

        kpis.Controls.Add(BuildKpiCard("نرخ موفقیت", _reportSuccessRate, "در بازه انتخاب‌شده"), 0, 0);
        kpis.Controls.Add(BuildKpiCard("بکاپ ناموفق", _reportFailureCount, "تعداد بکاپ‌های ناموفق"), 1, 0);
        kpis.Controls.Add(BuildKpiCard("میانگین مدت", _reportAverageDuration, "بکاپ‌های موفق"), 2, 0);
        kpis.Controls.Add(BuildKpiCard("دیتابیس محافظت‌شده", _reportProtected, "از کل دیتابیس فعال"), 3, 0);
        root.Controls.Add(kpis, 0, 1);

        _reportStatusChart.MinimumSize = new Size(0, 190);
        _reportSizeChart.MinimumSize = new Size(0, 190);
        _reportStatusChart.Dock = DockStyle.Fill;
        _reportSizeChart.Dock = DockStyle.Fill;

        _reportStatusChart.ChartTitle = "روند بکاپ و خطاهای بررسی سلامت";
        _reportStatusChart.Kind = BackupChartKind.Bar;
        _reportStatusChart.ValueFormatter = value => value.ToString("0");
        _reportStatusChart.Margin = new Padding(6);

        _reportSizeChart.ChartTitle = "حجم بکاپ‌های موفق";
        _reportSizeChart.Kind = BackupChartKind.Line;
        _reportSizeChart.ValueFormatter = value => FormatBytes((long)value);
        _reportSizeChart.Margin = new Padding(6);

        var charts = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty
        };
        charts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        charts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        charts.Controls.Add(_reportStatusChart, 0, 0);
        charts.Controls.Add(_reportSizeChart, 1, 0);
        root.Controls.Add(charts, 0, 2);

        ConfigureReadOnlyGrid(_reportDatabaseGrid);
        _reportDatabaseGrid.Columns.Clear();
        _reportDatabaseGrid.Columns.Add("Database", "دیتابیس");
        _reportDatabaseGrid.Columns.Add("State", "وضعیت");
        _reportDatabaseGrid.Columns.Add("SuccessRate", "نرخ موفقیت");
        _reportDatabaseGrid.Columns.Add("Succeeded", "موفق");
        _reportDatabaseGrid.Columns.Add("Failed", "ناموفق");
        _reportDatabaseGrid.Columns.Add("Verify", "خطای سلامت");
        _reportDatabaseGrid.Columns.Add("Replica", "ارسال ناموفق");
        _reportDatabaseGrid.Columns.Add("AverageDuration", "میانگین مدت");
        _reportDatabaseGrid.Columns.Add("LatestSize", "آخرین حجم");
        _reportDatabaseGrid.Columns.Add("Growth", "رشد حجم");
        _reportDatabaseGrid.Columns.Add("LatestBackup", "آخرین بکاپ");

        _reportDatabaseGrid.CellDoubleClick += async (_, e) =>
        {
            if (e.RowIndex >= 0 && _reportDatabaseGrid.Rows[e.RowIndex].Tag is Guid databaseId)
                await ShowDatabaseDetailsAsync(databaseId);
        };

        root.Controls.Add(BuildBackupsSection("گزارش دیتابیس‌ها", _reportDatabaseGrid), 0, 3);
        return root;
    }

    private async Task RefreshReportsPageAsync()
    {
        try
        {
            var days = _reportRange.SelectedIndex switch
            {
                0 => 7,
                2 => 90,
                _ => 30
            };

            _backupReport = await _api.GetBackupReportAsync(days);
            if (_backupReport is null)
                return;

            RenderBackupReport(_backupReport);
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private void RenderBackupReport(BackupReportResponse report)
    {
        _reportSuccessRate.Text = report.Summary.SuccessRate.HasValue
            ? $"{report.Summary.SuccessRate.Value:0.0}٪"
            : "—";
        _reportFailureCount.Text = report.Summary.Failed.ToString();
        _reportAverageDuration.Text = report.Summary.AverageDurationSeconds.HasValue
            ? FormatDurationAxis(report.Summary.AverageDurationSeconds.Value)
            : "—";
        _reportProtected.Text =
            $"{report.Summary.ProtectedDatabases} / {report.Summary.EnabledDatabases}";

        var labels = report.Daily
            .Select(x => FormatChartDate(x.DateUtc))
            .ToArray();

        _reportStatusChart.SetData(
            labels,
            new BackupChartSeries("موفق", report.Daily.Select(x => (double?)x.Succeeded).ToArray()),
            new BackupChartSeries("ناموفق", report.Daily.Select(x => (double?)x.Failed).ToArray()),
            new BackupChartSeries("Verify", report.Daily.Select(x => (double?)x.VerifyFailed).ToArray()));

        _reportSizeChart.SetData(
            labels,
            new BackupChartSeries(
                "حجم",
                report.Daily.Select(x => (double?)x.TotalSizeBytes).ToArray()));

        _reportDatabaseGrid.Rows.Clear();
        foreach (var row in report.Databases)
        {
            var rowIndex = _reportDatabaseGrid.Rows.Add(
                row.DatabaseName,
                FormatReportSeverity(row.Severity),
                row.SuccessRate.HasValue ? $"{row.SuccessRate.Value:0.0}٪" : "—",
                row.Succeeded,
                row.Failed,
                row.VerifyFailed,
                row.ReplicaFailed,
                row.AverageDurationSeconds.HasValue
                    ? FormatDurationAxis(row.AverageDurationSeconds.Value)
                    : "—",
                FormatBytes(row.LatestSizeBytes),
                row.SizeGrowthPercent.HasValue
                    ? $"{row.SizeGrowthPercent.Value:+0.0;-0.0;0.0}٪"
                    : "—",
                row.LatestBackupAtUtc.HasValue
                    ? FormatDashboardTime(row.LatestBackupAtUtc.Value)
                    : "—");

            var gridRow = _reportDatabaseGrid.Rows[rowIndex];
            gridRow.Tag = row.DatabaseId;

            gridRow.DefaultCellStyle.ForeColor = row.Severity switch
            {
                "critical" => Color.FromArgb(155, 50, 50),
                "warning" => Color.FromArgb(145, 95, 25),
                _ => Color.FromArgb(55, 65, 80)
            };
        }
    }

    private void ExportBackupReportCsv()
    {
        if (_backupReport is null)
        {
            OdinDialog.Show(
                this,
                "ابتدا گزارش را دریافت کنید.",
                "OdinVault",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        using var dialog = new SaveFileDialog
        {
            Title = "ذخیره گزارش OdinVault",
            Filter = "CSV (Excel)|*.csv",
            FileName = $"OdinVault-Backup-Report-{DateTime.Now:yyyyMMdd-HHmm}.csv",
            AddExtension = true,
            DefaultExt = "csv"
        };

        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        var lines = new List<string>
        {
            "دیتابیس,وضعیت,کل بکاپ,موفق,ناموفق,Verify ناموفق,Replica ناموفق,نرخ موفقیت,میانگین مدت ثانیه,آخرین حجم بایت,حجم قبلی بایت,درصد رشد حجم,آخرین بکاپ"
        };

        foreach (var row in _backupReport.Databases)
        {
            lines.Add(string.Join(",",
                Csv(row.DatabaseName),
                Csv(FormatReportSeverity(row.Severity)),
                row.TotalBackups,
                row.Succeeded,
                row.Failed,
                row.VerifyFailed,
                row.ReplicaFailed,
                row.SuccessRate?.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
                row.AverageDurationSeconds?.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
                row.LatestSizeBytes?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
                row.PreviousSizeBytes?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
                row.SizeGrowthPercent?.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
                Csv(row.LatestBackupAtUtc.HasValue
                    ? FormatDashboardTime(row.LatestBackupAtUtc.Value)
                    : string.Empty)));
        }

        File.WriteAllText(
            dialog.FileName,
            string.Join(Environment.NewLine, lines),
            new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        OdinDialog.Show(
            this,
            "گزارش CSV ذخیره شد و با Excel قابل باز شدن است.",
            "OdinVault",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
    }

    private static string Csv(string value)
    {
        var normalized = value.Replace("\"", "\"\"");
        return $"\"{normalized}\"";
    }

    private static string FormatReportSeverity(string severity) => severity switch
    {
        "critical" => "بحرانی",
        "warning" => "نیاز به بررسی",
        _ => "سالم"
    };

    private Control BuildAboutPage()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 2,
            Margin = Padding.Empty,
            Padding = new Padding(4),
            BackColor = Color.FromArgb(246, 248, 252)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 56));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 44));

        var identity = new ReaLTaiizor.Controls.Panel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(8),
            Padding = new Padding(1),
            BackColor = Color.White,
            EdgeColor = Color.FromArgb(226, 232, 240)
        };

        var identityContent = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 6,
            Padding = new Padding(24),
            BackColor = Color.White
        };
        identityContent.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));
        identityContent.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        identityContent.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));
        identityContent.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        identityContent.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        identityContent.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));

        identityContent.Controls.Add(new Label
        {
            Text = "OdinVault",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.BottomRight,
            Font = new Font(Font.FontFamily, 28F, FontStyle.Bold),
            ForeColor = Color.FromArgb(15, 23, 42)
        }, 0, 0);
        identityContent.Controls.Add(new Label
        {
            Text = "Backup Control Center",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.TopRight,
            Font = new Font(Font.FontFamily, 11F),
            ForeColor = Color.FromArgb(100, 116, 139)
        }, 0, 1);
        identityContent.Controls.Add(new Label
        {
            Text = $"نسخه Manager: {_updates.GetCurrentVersion()}",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            Font = new Font(Font.FontFamily, 11F, FontStyle.Bold),
            ForeColor = Color.FromArgb(37, 99, 235)
        }, 0, 2);
        identityContent.Controls.Add(new Label
        {
            Text = "مدیریت بکاپ، بازیابی، Replica، مانیتورینگ و اتصال موبایل برای SQL Server",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = Color.FromArgb(71, 85, 105)
        }, 0, 3);
        identityContent.Controls.Add(new Label
        {
            Text = "از صفحه سرورها دیتابیس‌ها را انتخاب کنید و برایشان زمان بکاپ تعیین کنید. سرویس حتی پس از بستن این پنجره کار می‌کند. نتیجه و فایل‌ها در بخش بکاپ و دانلود قرار دارند.",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.TopRight,
            AutoEllipsis = true,
            ForeColor = Color.FromArgb(100, 116, 139),
            Padding = new Padding(0, 12, 0, 0)
        }, 0, 4);

        var identityActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false
        };
        var update = CreateToolbarButton("بررسی بروزرسانی", primary: true);
        update.Click += async (_, _) => await CheckForUpdatesAsync(silent: false);
        var mobile = CreateToolbarButton("اتصال موبایل");
        mobile.Click += (_, _) => ShowMobileConnection();
        identityActions.Controls.Add(update);
        identityActions.Controls.Add(mobile);
        identityContent.Controls.Add(identityActions, 0, 5);
        identity.Controls.Add(identityContent);
        root.Controls.Add(identity, 0, 0);
        root.SetRowSpan(identity, 2);

        var features = new ReaLTaiizor.Controls.Panel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(8),
            Padding = new Padding(1),
            BackColor = Color.White,
            EdgeColor = Color.FromArgb(226, 232, 240)
        };

        var featureLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 5,
            Padding = new Padding(20),
            BackColor = Color.White
        };
        featureLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        featureLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        featureLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        for (var i = 1; i < 5; i++)
            featureLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 25));

        var featureTitle = new Label
        {
            Text = "امکانات اصلی",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            Font = new Font(Font.FontFamily, 12F, FontStyle.Bold),
            ForeColor = Color.FromArgb(30, 41, 59)
        };
        featureLayout.Controls.Add(featureTitle, 0, 0);
        featureLayout.SetColumnSpan(featureTitle, 2);

        string[] featureItems =
        [
            "✓ بکاپ زمان‌بندی‌شده SQL Server",
            "✓ Verify و کنترل سلامت فایل بکاپ",
            "✓ بازیابی در دیتابیس جدید",
            "✓ Replica و مقصدهای ذخیره‌سازی",
            "✓ Google Drive و OdinVault Replica",
            "✓ اپ موبایل و اتصال امن به Agent",
            "✓ هشدارها و پیگیری مشکلات",
            "✓ گزارش‌ها، CSV و نمودارهای مدیریتی"
        ];

        for (var i = 0; i < featureItems.Length; i++)
        {
            featureLayout.Controls.Add(new Label
            {
                Text = featureItems[i],
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleRight,
                ForeColor = Color.FromArgb(51, 65, 85),
                Font = new Font(Font.FontFamily, 9.5F, FontStyle.Bold),
                Padding = new Padding(8)
            }, i % 2, 1 + i / 2);
        }

        features.Controls.Add(featureLayout);
        root.Controls.Add(features, 1, 0);

        var architecture = new ReaLTaiizor.Controls.Panel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(8),
            Padding = new Padding(1),
            BackColor = Color.White,
            EdgeColor = Color.FromArgb(226, 232, 240)
        };
        architecture.Controls.Add(new Label
        {
            Text =
                "ساختار اجرا\r\n\r\n" +
                "Agent  •  اجرای عملیات بکاپ و API محلی\r\n" +
                "Manager  •  کنترل، مانیتورینگ، Restore و تنظیمات\r\n" +
                "Mobile  •  مشاهده وضعیت و عملیات مجاز از راه دور\r\n\r\n" +
                "Agent به‌صورت مستقل کار می‌کند؛ بسته شدن Manager باعث توقف زمان‌بندی یا بکاپ‌ها نمی‌شود.",
            Dock = DockStyle.Fill,
            Padding = new Padding(22),
            TextAlign = ContentAlignment.TopRight,
            Font = new Font(Font.FontFamily, 10F),
            ForeColor = Color.FromArgb(71, 85, 105)
        });
        root.Controls.Add(architecture, 1, 1);

        return root;
    }

    private Control BuildSettingsPage()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 2,
            Margin = Padding.Empty,
            Padding = new Padding(4),
            BackColor = Color.FromArgb(245, 247, 250)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 52));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 48));

        root.Controls.Add(BuildSettingsCard(
            UiText.Get("settings.behavior", _settings.Language),
            BuildGeneralSettingsContent()), 0, 0);

        root.Controls.Add(BuildSettingsCard(
            UiText.Get("settings.appearance", _settings.Language),
            BuildAppearanceSettingsContent()), 1, 0);

        root.Controls.Add(BuildSettingsCard(
            UiText.Get("settings.agentMobile", _settings.Language),
            BuildAgentSettingsContent()), 0, 1);

        root.Controls.Add(BuildSettingsCard(
            UiText.Get("settings.updateAbout", _settings.Language),
            BuildUpdateSettingsContent()), 1, 1);

        return root;
    }

    private Control BuildSettingsCard(string title, Control content)
    {
        var card = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(8),
            Padding = new Padding(14),
            BackColor = Color.White,
            CellBorderStyle = TableLayoutPanelCellBorderStyle.Single
        };
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        card.Controls.Add(new Label
        {
            Text = title,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            Font = new Font(Font.FontFamily, 12F, FontStyle.Bold),
            ForeColor = Color.FromArgb(45, 55, 70)
        }, 0, 0);
        card.Controls.Add(content, 0, 1);
        return card;
    }

    private Control BuildGeneralSettingsContent()
    {
        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true
        };

        _settingStartMinimized.Text = "اجرای Manager به‌صورت Minimized در System Tray";
        _settingStartMinimized.AutoSize = true;
        _settingStartMinimized.Margin = new Padding(8);

        _settingMinimizeToTray.Text = "Minimize و بستن پنجره به Tray منتقل شود";
        _settingMinimizeToTray.AutoSize = true;
        _settingMinimizeToTray.Margin = new Padding(8);

        _settingTrayNotifications.Text = "اعلان‌های System Tray نمایش داده شوند";
        _settingTrayNotifications.AutoSize = true;
        _settingTrayNotifications.Margin = new Padding(8);

        _settingAutoUpdate.Text = "هنگام اجرای Manager بروزرسانی بررسی شود";
        _settingAutoUpdate.AutoSize = true;
        _settingAutoUpdate.Margin = new Padding(8);

        var save = new Button
        {
            Text = "ذخیره تنظیمات",
            AutoSize = true,
            Height = 38,
            Margin = new Padding(8, 18, 8, 8)
        };
        save.Click += (_, _) => SaveManagerSettings();

        panel.Controls.AddRange(
        [
            _settingStartMinimized,
            _settingMinimizeToTray,
            _settingTrayNotifications,
            _settingAutoUpdate,
            save
        ]);

        return panel;
    }

    private Control BuildAppearanceSettingsContent()
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 7,
            Padding = new Padding(6)
        };

        panel.Controls.Add(new Label
        {
            Text = UiText.Get("settings.theme", _settings.Language),
            AutoSize = true,
            Margin = new Padding(6)
        }, 0, 0);

        _settingTheme.DropDownStyle = ComboBoxStyle.DropDownList;
        _settingTheme.Width = 180;
        _settingTheme.Items.Clear();
        _settingTheme.Items.AddRange([
            UiText.Get("theme.light", _settings.Language),
            UiText.Get("theme.dark", _settings.Language)
        ]);
        panel.Controls.Add(_settingTheme, 0, 1);

        panel.Controls.Add(new Label
        {
            Text = UiText.Get("settings.language", _settings.Language),
            AutoSize = true,
            Margin = new Padding(6, 14, 6, 4)
        }, 0, 2);

        _settingLanguage.DropDownStyle = ComboBoxStyle.DropDownList;
        _settingLanguage.Width = 180;
        _settingLanguage.Items.Clear();
        _settingLanguage.Items.AddRange([
            UiText.Get("settings.language.fa", _settings.Language),
            UiText.Get("settings.language.en", _settings.Language)
        ]);
        panel.Controls.Add(_settingLanguage, 0, 3);

        panel.Controls.Add(new Label
        {
            Text = UiText.Get("settings.language.note", _settings.Language),
            AutoSize = true,
            MaximumSize = new Size(430, 0),
            ForeColor = Color.FromArgb(105, 115, 130),
            Margin = new Padding(6, 12, 6, 6)
        }, 0, 4);

        panel.Controls.Add(new Label
        {
            Text = "Odin Light / Odin Dark",
            AutoSize = true,
            ForeColor = Color.FromArgb(105, 115, 130),
            Margin = new Padding(6)
        }, 0, 5);

        var apply = new Button
        {
            Text = UiText.Get("settings.apply", _settings.Language),
            AutoSize = true,
            Height = 36,
            Margin = new Padding(6, 12, 6, 6)
        };
        apply.Click += (_, _) =>
        {
            _settings = _settings with
            {
                Theme = _settingTheme.SelectedIndex == 1 ? "Dark" : "Light",
                Language = _settingLanguage.SelectedIndex == 1 ? "en" : "fa"
            };
            try { _settingsStore.Save(_settings); }
            catch (Exception ex)
            {
                _settings = _settingsStore.Load();
                ShowError(ex);
                return;
            }
            ApplyLanguage();
            ApplyTheme();
        };
        panel.Controls.Add(apply, 0, 6);
        return panel;
    }

    private Control BuildAgentSettingsContent()
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            Padding = new Padding(6)
        };

        panel.Controls.Add(new Label
        {
            Text = "Agent محلی: http://127.0.0.1:5188",
            AutoSize = true,
            Margin = new Padding(6)
        }, 0, 0);

        panel.Controls.Add(new Label
        {
            Text = "آدرس فعلی اتصال موبایل",
            AutoSize = true,
            Margin = new Padding(6, 12, 6, 4)
        }, 0, 1);

        _settingMobileUrl.Dock = DockStyle.Top;
        _settingMobileUrl.RightToLeft = RightToLeft.No;
        _settingMobileUrl.ReadOnly = true;
        panel.Controls.Add(_settingMobileUrl, 0, 2);

        var openMobile = CreateToolbarButton("مدیریت اتصال موبایل", primary: true);
        openMobile.Margin = new Padding(6, 14, 6, 6);
        openMobile.Click += (_, _) => ShowPage("mobile");
        panel.Controls.Add(openMobile, 0, 3);

        var setup = CreateToolbarButton("اجرای راهنمای راه‌اندازی");
        setup.Click += async (_, _) => await ShowSetupAsync();
        panel.Controls.Add(setup, 0, 4);

        return panel;
    }

    private Control BuildUpdateSettingsContent()
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            Padding = new Padding(6)
        };

        _settingVersion.Dock = DockStyle.Top;
        _settingVersion.TextAlign = ContentAlignment.MiddleRight;
        _settingVersion.Font = new Font(Font.FontFamily, 11F, FontStyle.Bold);
        panel.Controls.Add(_settingVersion, 0, 0);

        panel.Controls.Add(new Label
        {
            Text = "بروزرسانی‌ها از GitHub Release دریافت می‌شوند و SHA256 Installer قبل از اجرا بررسی می‌شود.",
            AutoSize = true,
            MaximumSize = new Size(430, 0),
            ForeColor = Color.FromArgb(105, 115, 130),
            Margin = new Padding(6, 10, 6, 10)
        }, 0, 1);

        ConfigureButton(_updateButton, "بررسی بروزرسانی", async (_, _) => await CheckForUpdatesAsync(silent: false));
        panel.Controls.Add(_updateButton, 0, 2);

        panel.Controls.Add(new Label
        {
            Text = "OdinVault Manager",
            AutoSize = true,
            Font = new Font(Font.FontFamily, 10F, FontStyle.Bold),
            Margin = new Padding(6, 18, 6, 4)
        }, 0, 3);

        panel.Controls.Add(new Label
        {
            Text = "مدیریت بکاپ، بازیابی، ارسال نسخه دوم و پایش SQL Server.",
            AutoSize = true,
            MaximumSize = new Size(430, 0),
            Margin = new Padding(6)
        }, 0, 4);

        return panel;
    }

    private void LoadSettingsIntoControls()
    {
        _settingStartMinimized.Checked = _settings.StartMinimizedToTray;
        _settingMinimizeToTray.Checked = _settings.MinimizeToTray;
        _settingTrayNotifications.Checked = _settings.ShowTrayNotifications;
        _settingAutoUpdate.Checked = _settings.CheckForUpdatesOnStart;
        _settingTheme.SelectedIndex = _settings.Theme.Equals("Dark", StringComparison.OrdinalIgnoreCase)
            ? 1
            : 0;
        _settingLanguage.SelectedIndex = UiText.IsPersian(_settings.Language) ? 0 : 1;
        try { _settingMobileUrl.Text = _api.GetMobileBaseUrl(); }
        catch { _settingMobileUrl.Text = "مجوز خواندن نشانی اتصال را بررسی کنید."; }
        _settingVersion.Text = $"نسخه مدیریت: {_updates.GetCurrentVersion()}";
    }

    private void SaveManagerSettings()
    {
        _settings = new ManagerSettings(
            _settingStartMinimized.Checked,
            _settingMinimizeToTray.Checked,
            _settingTrayNotifications.Checked,
            _settingAutoUpdate.Checked,
            _settingTheme.SelectedIndex == 1 ? "Dark" : "Light",
            _settingLanguage.SelectedIndex == 1 ? "en" : "fa");

        try { _settingsStore.Save(_settings); }
        catch (Exception ex)
        {
            _settings = _settingsStore.Load();
            ShowError(ex);
            return;
        }
        UiLayout.SetLanguage(_settings.Language);
        ApplyLanguage();
        ApplyTheme();

        OdinDialog.Show(
            this,
            "تنظیمات Manager ذخیره شد.",
            "OdinVault",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
    }

    private void NotifyNewAlerts(AlertsOverviewResponse? alerts)
    {
        if (alerts is null)
            return;

        var currentKeys = alerts.Alerts
            .Where(x => !x.IsRead)
            .Select(x => x.Key)
            .ToHashSet(StringComparer.Ordinal);

        if (!_alertSnapshotInitialized)
        {
            _knownUnreadAlertKeys.Clear();
            _knownUnreadAlertKeys.UnionWith(currentKeys);
            _alertSnapshotInitialized = true;
            return;
        }

        var newAlerts = alerts.Alerts
            .Where(x => !x.IsRead && !_knownUnreadAlertKeys.Contains(x.Key))
            .OrderBy(x => x.Severity == "critical" ? 0 : 1)
            .ThenByDescending(x => x.OccurredAtUtc)
            .ToList();

        _knownUnreadAlertKeys.Clear();
        _knownUnreadAlertKeys.UnionWith(currentKeys);

        if (newAlerts.Count == 0 || !_settings.ShowTrayNotifications)
            return;

        var first = newAlerts[0];
        var message = newAlerts.Count == 1
            ? $"{first.DatabaseName}: {first.Title}"
            : $"{newAlerts.Count} هشدار جدید؛ {first.DatabaseName}: {first.Title}";

        ShowTrayNotification(
            "هشدار جدید OdinVault",
            message,
            first.Severity == "critical" ? ToolTipIcon.Error : ToolTipIcon.Warning);
    }

    private void ConfigureTray()
    {
        var menu = new ContextMenuStrip();

        var open = new ToolStripMenuItem("باز کردن OdinVault");
        open.Click += (_, _) => RestoreFromTray();

        var backupAll = new ToolStripMenuItem("بکاپ همه دیتابیس‌ها الآن");
        backupAll.Click += async (_, _) =>
        {
            if (_wizardOpen || !_refreshButton.Enabled || !Enabled) return;
            backupAll.Enabled = false;
            try { await BackupAllFromTrayAsync(); }
            finally { if (!IsDisposed) backupAll.Enabled = true; }
        };
        var history = new ToolStripMenuItem("تاریخچه و دانلود بکاپ");
        history.Click += (_, _) => { RestoreFromTray(); ShowPage("backups"); };
        var guide = new ToolStripMenuItem("راهنما و عیب‌یابی");
        guide.Click += (_, _) => { RestoreFromTray(); ShowPage("help"); };

        var refresh = new ToolStripMenuItem("بروزرسانی وضعیت");
        refresh.Click += async (_, _) =>
        {
            RestoreFromTray();
            await RefreshAllAsync();
        };

        var exit = new ToolStripMenuItem("بستن مدیریت (سرویس فعال می‌ماند)");
        exit.Click += (_, _) =>
        {
            _allowExit = true;
            Close();
        };

        menu.Items.Add(open);
        menu.Items.Add(history);
        menu.Items.Add(guide);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(backupAll);
        menu.Items.Add(refresh);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exit);

        menu.Opening += (_, _) =>
        {
            foreach (ToolStripItem item in menu.Items) item.Text = UiText.Current(item.Text ?? "");
        };
        _trayIcon.Text = "OdinVault Manager";
        _trayIcon.Icon = SystemIcons.Shield;
        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.Visible = true;
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();
    }

    private void HideToTray(bool showNotification)
    {
        Hide();
        ShowInTaskbar = false;

        if (showNotification && _settings.ShowTrayNotifications)
        {
            _trayIcon.BalloonTipTitle = "OdinVault";
            _trayIcon.BalloonTipText = "برنامه کنار ساعت ویندوز است. سرویس بکاپ و زمان‌بندی‌ها به کار ادامه می‌دهند.";
            _trayIcon.BalloonTipIcon = ToolTipIcon.Info;
            _trayIcon.ShowBalloonTip(3000);
        }
    }

    private void RestoreFromTray()
    {
        ShowInTaskbar = true;
        Show();
        WindowState = FormWindowState.Maximized;
        Activate();
        BringToFront();
    }

    private async Task BackupAllFromTrayAsync()
    {
        try
        {
            var databases = (await _api.GetDatabasesAsync())
                .Where(x => x.IsEnabled && x.Policy?.IsEnabled == true)
                .ToList();

            if (databases.Count == 0)
            {
                ShowTrayNotification("OdinVault", "هیچ دیتابیس فعالی برای بکاپ وجود ندارد.", ToolTipIcon.Info);
                return;
            }

            if (IsDisposed || !OdinDialog.Confirm(Visible ? this : null,
                $"برای هر {databases.Count} دیتابیس فعال بکاپ گرفته شود؟ قوانین نگهداری و ارسال نسخه دوم اجرا می‌شوند.",
                "بکاپ گروهی")) return;
            var succeeded = 0;
            var failed = 0;

            foreach (var database in databases)
            {
                try
                {
                    await _api.RunBackupAsync(database.Id);
                    succeeded++;
                }
                catch
                {
                    failed++;
                }
            }

            ShowTrayNotification(
                "بکاپ همه دیتابیس‌ها",
                $"{succeeded} موفق، {failed} ناموفق",
                failed == 0 ? ToolTipIcon.Info : ToolTipIcon.Warning);

            if (Visible)
                await RefreshAllAsync();
        }
        catch (Exception ex)
        {
            ShowTrayNotification("OdinVault", ex.Message, ToolTipIcon.Error);
        }
    }

    private void ShowTrayNotification(string title, string message, ToolTipIcon icon)
    {
        if (!_settings.ShowTrayNotifications)
            return;

        _trayIcon.BalloonTipTitle = title;
        _trayIcon.BalloonTipText = message.Length > 240 ? message[..240] : message;
        _trayIcon.BalloonTipIcon = icon;
        _trayIcon.ShowBalloonTip(4000);
    }

    private void ApplyFormDirection()
    {
        UiLayout.Apply(this, _settings.Language, translateText: false);
    }

    private void ApplyLanguage()
    {
        UiLayout.SetLanguage(_settings.Language);
        ApplyFormDirection();

        foreach (var key in _icons.Keys)
            Caption(key, UiText.Get($"nav.{key}", _settings.Language));

        if (string.IsNullOrEmpty(_agentStatus.Text)) _agentStatus.Text = UiText.Get("agent.checking", _settings.Language);

        if (_settingLanguage.Items.Count > 0)
        {
            var selectedLanguage = UiText.IsPersian(_settings.Language) ? 0 : 1;
            _settingLanguage.Items.Clear();
            _settingLanguage.Items.AddRange([
                UiText.Get("settings.language.fa", _settings.Language),
                UiText.Get("settings.language.en", _settings.Language)
            ]);
            _settingLanguage.SelectedIndex = selectedLanguage;
        }

        ApplyDirectionRecursive(this, UiText.IsPersian(_settings.Language), _settings.Language);
        _viewport.RightToLeft = RightToLeft.No;
        _contentHost.RightToLeft = UiText.IsPersian(_settings.Language) ? RightToLeft.Yes : RightToLeft.No;
        ShowPage(_currentPageKey);
    }

    private static void ApplyDirectionRecursive(Control control, bool rtl, string language)
    {
        UiLayout.Apply(control, language);
    }

    private void ApplyTheme()
    {
        var dark = _settings.Theme.Equals("Dark", StringComparison.OrdinalIgnoreCase);
        var background = dark ? Color.FromArgb(15, 23, 42) : Color.FromArgb(246, 248, 252);
        var surface = dark ? Color.FromArgb(30, 41, 59) : Color.White;
        var primary = dark ? Color.FromArgb(241, 245, 249) : Color.FromArgb(30, 41, 59);
        var secondary = dark ? Color.FromArgb(148, 163, 184) : Color.FromArgb(100, 116, 139);
        var border = dark ? Color.FromArgb(71, 85, 105) : Color.FromArgb(226, 232, 240);

        BackColor = background;
        ApplyThemeRecursive(
            this,
            dark,
            background,
            surface,
            primary,
            secondary,
            border);

        foreach (var item in _navigationButtons)
        {
            var button = item.Value;
            var active = item.Key == _currentPageKey;
            button.BackColor = active ? dark ? Color.FromArgb(35, 69, 107) : Color.FromArgb(226, 239, 255) : surface;
            button.ForeColor = active ? dark ? Color.FromArgb(189, 221, 255) : Color.FromArgb(19, 77, 157) : primary;
            button.FlatAppearance.MouseOverBackColor = dark ? Color.FromArgb(48, 71, 100) : Color.FromArgb(233, 241, 252);
            button.TextAlign = UiText.IsPersian(_settings.Language) ? ContentAlignment.MiddleRight : ContentAlignment.MiddleLeft;
            button.Invalidate();
        }

        _pageTitle.ForeColor = primary;
        _lastRefresh.ForeColor = secondary;
        _contentHost.BackColor = background;

        // Preserve the semantic Agent status colors while adapting the badge surface.
        var offline = _sidebarAgentStatus.Tag is false;
        var attention = _sidebarAgentStatus.Tag == null;
        _sidebarAgentStatus.ForeColor = offline
            ? (dark ? Color.FromArgb(252, 165, 165) : Color.FromArgb(185, 28, 28))
            : attention
                ? (dark ? Color.FromArgb(253, 186, 116) : Color.FromArgb(180, 83, 9))
                : (dark ? Color.FromArgb(134, 239, 172) : Color.FromArgb(22, 163, 74));
        _sidebarAgentStatus.BackColor = offline
            ? (dark ? Color.FromArgb(69, 10, 10) : Color.FromArgb(254, 242, 242))
            : attention
                ? (dark ? Color.FromArgb(69, 26, 3) : Color.FromArgb(255, 251, 235))
                : (dark ? Color.FromArgb(5, 46, 22) : Color.FromArgb(240, 253, 244));

        Invalidate(true);
    }

    private void ApplyThemeToContent()
    {
        ApplyTheme();
    }

    private static void ApplyThemeRecursive(
        Control control,
        bool dark,
        Color background,
        Color surface,
        Color primary,
        Color secondary,
        Color border)
    {
        if (control is DataGridView grid)
        {
            grid.BackgroundColor = surface;
            grid.GridColor = border;
            grid.ColumnHeadersDefaultCellStyle.BackColor = dark
                ? Color.FromArgb(51, 65, 85)
                : Color.FromArgb(248, 250, 252);
            grid.ColumnHeadersDefaultCellStyle.ForeColor = primary;
            grid.AlternatingRowsDefaultCellStyle.BackColor = dark
                ? Color.FromArgb(36, 49, 68) : Color.FromArgb(250, 252, 255);
            grid.DefaultCellStyle.BackColor = surface;
            grid.DefaultCellStyle.ForeColor = primary;
            grid.DefaultCellStyle.SelectionBackColor = dark
                ? Color.FromArgb(59, 78, 104)
                : Color.FromArgb(226, 235, 246);
            grid.DefaultCellStyle.SelectionForeColor = primary;
        }
        else if (control is BackupChartControl chart)
        {
            chart.BackColor = surface;
            chart.ForeColor = primary;
            chart.GridLineColor = dark ? Color.FromArgb(51, 65, 85) : Color.FromArgb(235, 239, 244);
            chart.SecondaryTextColor = secondary;
            chart.BorderColor = border;
            chart.Invalidate();
        }
        else if (control is ReaLTaiizor.Controls.Panel modernPanel)
        {
            modernPanel.BackColor = surface;
            modernPanel.EdgeColor = border;
            modernPanel.Invalidate();
        }
        else if (control is Form or TabPage or NumericUpDown or ListBox)
        {
            control.BackColor = control is Form ? background : surface;
            control.ForeColor = primary;
        }
        else if (control is TextBoxBase textBox)
        {
            textBox.BackColor = surface;
            textBox.ForeColor = primary;
        }
        else if (control is ComboBox combo)
        {
            combo.BackColor = surface;
            combo.ForeColor = primary;
        }
        else if (control is Button button && control is not ReaLTaiizor.Controls.HopeButton)
        {
            if (button.Tag as string == "primary")
            {
                button.BackColor = Color.FromArgb(27, 91, 177);
                button.ForeColor = Color.White;
                button.FlatAppearance.MouseOverBackColor = Color.FromArgb(21, 73, 147);
                button.FlatAppearance.BorderSize = 0;
            }
            else if (button.FlatStyle != FlatStyle.System)
            {
                button.BackColor = dark ? Color.FromArgb(51, 65, 85) : Color.White;
                button.ForeColor = primary;
                button.FlatAppearance.BorderColor = border;
                button.FlatAppearance.MouseOverBackColor = dark
                    ? Color.FromArgb(71, 85, 105)
                    : Color.FromArgb(248, 250, 252);
            }
        }
        else if (control is Label label)
        {
            var semantic =
                label.ForeColor == Color.FromArgb(190, 65, 65) ||
                label.ForeColor == Color.FromArgb(155, 50, 50) ||
                label.ForeColor == Color.FromArgb(145, 95, 25) ||
                label.ForeColor == Color.FromArgb(150, 45, 45) ||
                label.ForeColor == Color.FromArgb(140, 95, 25) ||
                label.ForeColor == Color.FromArgb(22, 163, 74) ||
                label.ForeColor == Color.FromArgb(185, 28, 28) ||
                label.ForeColor == Color.FromArgb(180, 83, 9) ||
                label.ForeColor == Color.FromArgb(37, 99, 235);

            if (!semantic)
                label.ForeColor = label.Font.Bold ? primary : secondary;
            else if (dark && label.ForeColor == Color.FromArgb(37, 99, 235))
                label.ForeColor = Color.FromArgb(147, 197, 253);
        }
        else if (control is CheckBox checkBox)
        {
            checkBox.ForeColor = primary;
            checkBox.BackColor = checkBox.Parent?.BackColor ?? background;
        }
        else if (control is RadioButton radioButton)
        {
            radioButton.ForeColor = primary;
            radioButton.BackColor = radioButton.Parent?.BackColor ?? background;
        }
        else if (control is Panel or TableLayoutPanel or FlowLayoutPanel)
        {
            if (control.BackColor == Color.White ||
                control.BackColor == Color.FromArgb(30, 41, 59))
            {
                control.BackColor = surface;
            }
            else if (control.BackColor == Color.FromArgb(245, 247, 250) ||
                     control.BackColor == Color.FromArgb(246, 248, 252) ||
                     control.BackColor == Color.FromArgb(15, 23, 42) ||
                     control.BackColor == SystemColors.Control)
            {
                control.BackColor = background;
            }
        }

        foreach (Control child in control.Controls)
            ApplyThemeRecursive(child, dark, background, surface, primary, secondary, border);
    }

    private Control BuildPlaceholderPage(string title, string description)
    {
        var card = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(28),
            BackColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle
        };
        var text = new Label
        {
            Dock = DockStyle.Top,
            Height = 96,
            Text = $"{title}\r\n\r\n{description}",
            TextAlign = ContentAlignment.TopRight,
            ForeColor = Color.FromArgb(70, 80, 95),
            Font = new Font(Font.FontFamily, 11F)
        };
        card.Controls.Add(text);
        return card;
    }

    private Control BuildDatabasesPage()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Color.FromArgb(245, 247, 250)
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 160));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var actionsCard = new Panel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 14),
            Padding = new Padding(18, 18, 18, 14),
            BackColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle
        };

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = true,
            AutoScroll = true,
            Padding = new Padding(2),
            BackColor = Color.White
        };

        ConfigureButton(_refreshButton, "تازه‌سازی", async (_, _) => await RefreshAllAsync());
        ConfigureButton(_discoverButton, "اتصال به سرور", async (_, _) => await DiscoverDatabasesAsync());
        ConfigureButton(_editButton, "ویرایش و زمان‌بندی", async (_, _) => await EditSelectedAsync());
        ConfigureButton(_testButton, "بررسی اتصال", async (_, _) => await TestSelectedAsync());
        ConfigureButton(_backupButton, "بکاپ موارد تیک‌خورده", async (_, _) => await BackupSelectedAsync());
        _backupButton.Tag = "primary";
        ConfigureButton(_detailsButton, "جزئیات", async (_, _) => await ShowSelectedDatabaseDetailsAsync());
        var menu = new ContextMenuStrip { RightToLeft = RightToLeft.Yes };
        menu.Items.Add("افزودن دستی دیتابیس", null, async (_, _) => await AddDatabaseAsync());
        menu.Items.Add("تنظیم نسخه دوم بکاپ", null, (_, _) =>
        {
            using var dialog = new ReplicaSetupForm(_api);
            dialog.ShowDialog(this);
        });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("حذف اتصال ردیف جاری…", null, async (_, _) => await DeleteSelectedAsync());
        menu.Opening += (_, _) =>
        {
            menu.RightToLeft = UiText.IsPersian(_settings.Language) ? RightToLeft.Yes : RightToLeft.No;
            foreach (ToolStripItem item in menu.Items) item.Text = UiText.Current(item.Text ?? "");
        };
        _moreButton.Disposed += (_, _) => menu.Dispose();
        ConfigureButton(_moreButton, "بیشتر ▾", (_, _) => menu.Show(_moreButton, 0, _moreButton.Height));
        _findDatabase.TextChanged += (_, _) => FilterDatabases();
        actions.Controls.AddRange([_backupButton, _discoverButton, _editButton, _testButton,
            _detailsButton, _moreButton, _refreshButton, _findDatabase]);
        actionsCard.Controls.Add(actions);
        root.Controls.Add(actionsCard, 0, 0);

        var gridCard = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(1),
            BackColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle
        };
        gridCard.Controls.Add(_grid);
        root.Controls.Add(gridCard, 0, 1);

        return root;
    }

    private void FilterDatabases()
    {
        var query = _findDatabase.Text.Trim();
        foreach (DataGridViewRow row in _grid.Rows)
        {
            var match = query.Length == 0 || new[] { "Name", "Server", "Database" }.Any(column =>
                Convert.ToString(row.Cells[column].Value)?.Contains(query, StringComparison.OrdinalIgnoreCase) == true);
            if (!match) row.Selected = false;
            row.Visible = match;
        }
    }

    private void ConfigureDatabaseGrid()
    {
        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = false;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _grid.RowHeadersVisible = false;
        _grid.BackgroundColor = Color.White;
        _grid.BorderStyle = BorderStyle.None;
        _grid.EditMode = DataGridViewEditMode.EditOnEnter;
        _grid.ColumnHeadersHeight = 48;
        _grid.RowTemplate.Height = 44;
        _grid.EnableHeadersVisualStyles = false;
        _grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(241, 244, 248);
        _grid.ColumnHeadersDefaultCellStyle.ForeColor = Color.FromArgb(55, 65, 80);
        _grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(226, 235, 246);
        _grid.DefaultCellStyle.SelectionForeColor = Color.FromArgb(30, 40, 55);
        _grid.GridColor = Color.FromArgb(228, 233, 240);

        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_grid.IsCurrentCellDirty && _grid.CurrentCell is DataGridViewCheckBoxCell)
                _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };

        _grid.Columns.Add(new DataGridViewCheckBoxColumn
        {
            Name = "Selected",
            HeaderText = "انتخاب",
            FillWeight = 50,
            ThreeState = false,
            ReadOnly = false
        });
        _grid.Columns.Add(new DataGridViewButtonColumn { Name = "Favorite", HeaderText = "★", FillWeight = 42 });
        _grid.CellContentClick += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex != _grid.Columns["Favorite"]!.Index) return;
            var row = _grid.Rows[e.RowIndex];
            if (row.Tag is not Guid id) return;
            try
            {
                row.Cells["Favorite"].Value = DatabaseFavorites.Toggle(id) ? "★" : "☆";
            }
            catch (Exception ex) { ShowError(ex); }
        };
        _grid.Columns.Add("Name", "نام");
        _grid.Columns.Add("Server", "سرور");
        _grid.Columns.Add("Database", "دیتابیس");
        _grid.Columns.Add("Schedule", "زمان‌بندی");
        _grid.Columns.Add("Retention", "نگهداری");
        _grid.Columns.Add("بررسی سلامت", "بررسی سلامت");
        _grid.Columns.Add("Protection", "محافظت");
        _grid.Columns.Add("LastBackup", "آخرین بکاپ");
        _grid.Columns.Add("BackupSize", "حجم");
        _grid.Columns.Add("Enabled", "فعال");

        foreach (DataGridViewColumn column in _grid.Columns)
            column.MinimumWidth = LogicalToDeviceUnits(column.Name switch
            {
                "Name" or "Server" or "Database" or "Schedule" => 126,
                "LastBackup" => 158,
                "Favorite" => 44,
                "Enabled" or "Selected" => 65,
                _ => 86
            });

        _grid.CellDoubleClick += async (_, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex != _grid.Columns["Selected"]!.Index && e.ColumnIndex != _grid.Columns["Favorite"]!.Index && _grid.Rows[e.RowIndex].Tag is Guid id)
                await ShowDatabaseDetailsAsync(id);
        };
    }

    private static Button CreateToolbarButton(string text, bool primary = false)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = true,
            Height = 40,
            Tag = primary ? "primary" : null,
            MinimumSize = new Size(92, 40),
            Padding = new Padding(14, 3, 14, 3),
            FlatStyle = FlatStyle.Flat,
            Cursor = Cursors.Hand,
            BackColor = primary
                ? Color.FromArgb(37, 99, 235)
                : Color.White,
            ForeColor = primary
                ? Color.White
                : Color.FromArgb(51, 65, 85),
            Font = new Font("Segoe UI", 9.5F, FontStyle.Bold)
        };

        button.FlatAppearance.BorderSize = 1;
        button.FlatAppearance.BorderColor = primary
            ? Color.FromArgb(37, 99, 235)
            : Color.FromArgb(203, 213, 225);
        button.FlatAppearance.MouseOverBackColor = primary
            ? Color.FromArgb(29, 78, 216)
            : Color.FromArgb(248, 250, 252);

        return button;
    }

    private static void ConfigureButton(Button button, string text, EventHandler handler)
    {
        button.Text = text;
        button.AutoSize = true;
        button.Height = 42;
        button.MinimumSize = new Size(0, 42);
        button.Padding = new Padding(14, 4, 14, 4);
        button.FlatStyle = FlatStyle.Flat;
        button.BackColor = Color.White;
        button.ForeColor = Color.FromArgb(51, 65, 85);
        button.Font = new Font("Segoe UI", 9.25F, FontStyle.Bold);
        button.Cursor = Cursors.Hand;
        button.FlatAppearance.BorderSize = 1;
        button.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
        button.FlatAppearance.MouseOverBackColor = Color.FromArgb(248, 250, 252);
        button.Click -= handler;
        button.Click += handler;
    }

    private async Task RefreshAllAsync(bool showErrors = true)
    {
        if (_refreshAllInProgress)
            return;

        _refreshAllInProgress = true;
        SetBusy(true);
        try
        {
            var dashboardTask = _api.GetDashboardAsync();
            var databasesTask = _api.GetDatabasesAsync();
            var overviewsTask = _api.GetDatabaseOverviewsAsync();
            var alertsTask = _api.GetAlertsAsync(includeRead: false);
            var chartDays = _chartRange.SelectedIndex == 0 ? 7 : 30;
            var statsTask = _api.GetDashboardStatsAsync(chartDays);
            try
            {
                await Task.WhenAll(dashboardTask, databasesTask, overviewsTask, statsTask, alertsTask);
            }
            catch when (dashboardTask.IsCompletedSuccessfully && databasesTask.IsCompletedSuccessfully)
            {
                // A failed chart or alert fetch should not suppress the working dashboard.
            }
            if (IsDisposed) return;

            var dashboard = await dashboardTask;
            if (dashboard is not null)
            {
                var agentHealthy = dashboard.Status.Equals("healthy", StringComparison.OrdinalIgnoreCase);
                var protectionHealthy = dashboard.ProtectionStatus.Equals("healthy", StringComparison.OrdinalIgnoreCase);

                _agentStatus.Text = UiText.Current(agentHealthy
                    ? protectionHealthy
                        ? "● سرویس فعال • حفاظت سالم"
                        : "● سرویس فعال • نیاز به بررسی"
                    : "● سرویس مشکل دارد");

                _agentStatus.ForeColor = !agentHealthy
                    ? Color.FromArgb(190, 65, 65)
                    : protectionHealthy
                        ? Color.FromArgb(42, 145, 96)
                        : Color.FromArgb(190, 125, 35);

                _sidebarAgentStatus.Tag = !agentHealthy ? (bool?)false : protectionHealthy ? (bool?)true : null;
                _sidebarAgentStatus.Text = UiText.Current(agentHealthy
                    ? protectionHealthy
                        ? "● سرویس فعال"
                        : "▲ نیاز به بررسی"
                    : "● سرویس پاسخ نمی‌دهد");

                _sidebarAgentStatus.ForeColor = !agentHealthy
                    ? Color.FromArgb(185, 28, 28)
                    : protectionHealthy
                        ? Color.FromArgb(22, 163, 74)
                        : Color.FromArgb(180, 83, 9);
                _sidebarAgentStatus.BackColor = !agentHealthy
                    ? Color.FromArgb(254, 242, 242)
                    : protectionHealthy
                        ? Color.FromArgb(240, 253, 244)
                        : Color.FromArgb(255, 251, 235);

                _trayIcon.Text = agentHealthy
                    ? protectionHealthy
                        ? "OdinVault • Agent Online • Protected"
                        : "OdinVault • Agent Online • Attention"
                    : "OdinVault • Agent Offline";

                RenderDashboard(dashboard);
            }

            var stats = statsTask.IsCompletedSuccessfully ? await statsTask : null;
            if (stats is not null)
                RenderDashboardCharts(stats);

            if (alertsTask.IsCompletedSuccessfully)
            {
                var alertSummary = await alertsTask;
                UpdateAlertNavigationBadge(alertSummary?.UnreadCount ?? 0);
                NotifyNewAlerts(alertSummary);
            }

            var databases = await databasesTask;
            SetConnections(databases);
            var overviews = overviewsTask.IsCompletedSuccessfully
                ? (await overviewsTask).ToDictionary(x => x.Id)
                : new Dictionary<Guid, DatabaseOverviewResponse>();
            var favorites = DatabaseFavorites.Load();
            var focused = _grid.CurrentRow?.Tag as Guid?;
            var marked = _grid.Rows.Cast<DataGridViewRow>()
                .Where(row => row.Tag is Guid && row.Cells["Selected"].Value is true)
                .Select(row => (Guid)row.Tag!).ToHashSet();
            _grid.Rows.Clear();

            foreach (var db in databases.OrderByDescending(x => favorites.Contains(x.Id)))
            {
                overviews.TryGetValue(db.Id, out var overview);
                var rowIndex = _grid.Rows.Add(
                    marked.Contains(db.Id),
                    favorites.Contains(db.Id) ? "★" : "☆",
                    db.Name,
                    db.Port is > 0 ? $"{db.Host}:{db.Port}" : db.Host,
                    db.DatabaseName,
                    ScheduleEditor.FormatCron(db.Policy?.ScheduleCron),
                    db.Policy is null ? "-" : $"{db.Policy.MaxLocalBackups} فایل",
                    db.Policy?.VerifyAfterBackup == true ? "بله" : "خیر",
                    overview is null ? "نامشخص" : overview.IsProtected ? "سالم" : "نیاز به بررسی",
                    overview?.LatestBackupAtUtc is DateTime lastBackup
                        ? FormatDashboardTime(lastBackup)
                        : "—",
                    FormatBytes(overview?.LatestBackupSizeBytes),
                    db.IsEnabled ? "بله" : "خیر");

                _grid.Rows[rowIndex].Tag = db.Id;
                if (db.Id == focused) _grid.CurrentCell = _grid.Rows[rowIndex].Cells["Name"];
                foreach (DataGridViewCell cell in _grid.Rows[rowIndex].Cells)
                {
                    if (cell.OwningColumn.Name != "Selected")
                        cell.ReadOnly = true;
                }
            }

            FilterDatabases();
            if (IsOdinDarkTheme) { StyleDark(_attentionList); StyleDark(_activityList); }
            _lastRefresh.Text = statsTask.IsCompletedSuccessfully && alertsTask.IsCompletedSuccessfully && overviewsTask.IsCompletedSuccessfully
                ? UiText.IsPersian(_settings.Language) ? $"آخرین بروزرسانی • {DateTime.Now:HH:mm:ss}" : $"Updated • {DateTime.Now:HH:mm:ss}"
                : UiText.Current("بعضی بخش‌ها به‌روز نشدند • F5");
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            _timing.Text = UiText.Current("دریافت وضعیت کامل نشد. اطلاعات قبلی ممکن است قدیمی باشند.");
            _sqlSummary.Text = SetupWizard.Guidance(ex).Split('\n')[0].Trim();
            _firstStep.Text = UiText.Current("عیب‌یابی سرویس");
            _knownDatabases = [];
            _checkSql.Enabled = false;
            _agentStatus.Text = UiText.Current("● خطا در دریافت وضعیت");
            _agentStatus.ForeColor = Color.FromArgb(190, 65, 65);
            _sidebarAgentStatus.Tag = false;
            _sidebarAgentStatus.Text = UiText.Current("● مشکل ارتباط");
            _sidebarAgentStatus.ForeColor = Color.FromArgb(245, 135, 135);
            _trayIcon.Text = "OdinVault • Agent Offline";

            if (showErrors)
                ShowError(ex);
        }
        finally
        {
            if (!IsDisposed) SetBusy(false);
            _refreshAllInProgress = false;
        }
    }

    private async Task ShowSelectedDatabaseDetailsAsync()
    {
        if (!TryGetSelectedDatabaseId(out var id))
            return;

        await ShowDatabaseDetailsAsync(id);
    }

    private async Task ShowDatabaseDetailsAsync(Guid id)
    {
        SetBusy(true);
        try
        {
            var details = await _api.GetDatabaseDetailsAsync(id);
            if (details is null)
                return;

            _currentDetailsDatabaseId = id;
            _pageTitle.Text = $"جزئیات {details.Database.Name}";

            _currentPageKey = "databases";
            _pageHint.Text = "آخرین بکاپ‌ها، اطلاعات اتصال و برنامه زمانی این دیتابیس";
            _viewport.AutoScrollPosition = Point.Empty;
            SizeContent();

            _contentHost.Controls.Clear();
            _contentHost.Controls.Add(BuildDatabaseDetailsPage(details));
            ApplyTheme();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private Control BuildDatabaseDetailsPage(DatabaseDetailsResponse details)
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Color.FromArgb(245, 247, 250)
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 126));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Margin = new Padding(0, 0, 0, 10)
        };

        var back = new Button { Text = "بازگشت به دیتابیس‌ها", AutoSize = true, Height = 36 };
        back.Click += (_, _) => ShowPage("databases");
        var backupNow = new Button { Text = "بکاپ الآن", AutoSize = true, Height = 36 };
        backupNow.Click += async (_, _) =>
        {
            try
            {
                SetBusy(true);
                await _api.RunBackupAsync(details.Database.Id, progress: new Progress<string>(text => _agentStatus.Text = $"{details.Database.Name}: {text}"));
                await ShowDatabaseDetailsAsync(details.Database.Id);
                await RefreshAllAsync();
            }
            catch (Exception ex)
            {
                ShowError(ex);
            }
            finally
            {
                SetBusy(false);
            }
        };

        toolbar.Controls.Add(backupNow);
        toolbar.Controls.Add(back);
        root.Controls.Add(toolbar, 0, 0);

        var cards = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, 14)
        };
        for (var i = 0; i < 4; i++)
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));

        cards.Controls.Add(BuildDetailsCard(
            "وضعیت محافظت",
            details.Protection.IsProtected ? "محافظت‌شده" : "نیاز به بررسی",
            details.Database.IsEnabled ? "دیتابیس فعال" : "دیتابیس غیرفعال"), 0, 0);

        cards.Controls.Add(BuildDetailsCard(
            "آخرین بکاپ",
            details.Protection.LatestBackupAtUtc is DateTime last
                ? FormatDashboardTime(last)
                : "بدون سابقه",
            FormatBytes(details.Protection.LatestBackupSizeBytes)), 1, 0);

        cards.Controls.Add(BuildDetailsCard(
            "Verify",
            FormatVerificationStatus(details.Protection.LatestVerificationStatus),
            details.Database.Policy?.VerifyAfterBackup == true ? "بررسی پس از بکاپ فعال است" : "Verify غیرفعال است"), 2, 0);

        cards.Controls.Add(BuildDetailsCard(
            "Replica",
            $"{details.Protection.LatestReplicaSucceeded} / {details.Protection.LatestReplicaTotal}",
            "مقصد موفق / کل مقصد برای آخرین بکاپ"), 3, 0);

        root.Controls.Add(cards, 0, 1);

        var main = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty
        };
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));

        var history = BuildDatabaseHistory(details);
        main.Controls.Add(history, 0, 0);

        var right = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Margin = Padding.Empty
        };
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 20));

        var sizeChart = new BackupChartControl
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(6),
            ChartTitle = "روند حجم بکاپ این دیتابیس",
            Kind = BackupChartKind.Line,
            ValueFormatter = value => FormatBytes((long)value)
        };

        var durationChart = new BackupChartControl
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(6),
            ChartTitle = "مدت زمان بکاپ",
            Kind = BackupChartKind.Line,
            ValueFormatter = FormatDurationAxis
        };

        var successful = details.Backups
            .Where(x => x.Status == 2)
            .OrderBy(x => x.StartedAtUtc)
            .TakeLast(20)
            .ToArray();
        var labels = successful.Select(x => FormatChartDate(x.StartedAtUtc)).ToArray();

        sizeChart.SetData(
            labels,
            new BackupChartSeries("حجم", successful.Select(x => x.SizeBytes.HasValue ? (double?)x.SizeBytes.Value : null).ToArray()));

        durationChart.SetData(
            labels,
            new BackupChartSeries("مدت", successful.Select(x =>
                x.CompletedAtUtc.HasValue
                    ? (double?)Math.Max(0, (x.CompletedAtUtc.Value - x.StartedAtUtc).TotalSeconds)
                    : null).ToArray()));

        right.Controls.Add(sizeChart, 0, 0);
        right.Controls.Add(durationChart, 0, 1);
        right.Controls.Add(BuildDatabaseInfoCard(details), 0, 2);
        main.Controls.Add(right, 1, 0);

        root.Controls.Add(main, 0, 2);
        return root;
    }

    private Control BuildDetailsCard(string title, string value, string subtitle)
    {
        var card = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Margin = new Padding(6),
            Padding = new Padding(14, 10, 14, 10),
            BackColor = Color.White,
            CellBorderStyle = TableLayoutPanelCellBorderStyle.Single
        };
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));

        card.Controls.Add(new Label
        {
            Text = title,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = Color.FromArgb(105, 115, 130)
        }, 0, 0);

        card.Controls.Add(new Label
        {
            Text = value,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            Font = new Font(Font.FontFamily, 16F, FontStyle.Bold),
            ForeColor = Color.FromArgb(40, 50, 65)
        }, 0, 1);

        card.Controls.Add(new Label
        {
            Text = subtitle,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = Color.FromArgb(130, 140, 155),
            Font = new Font(Font.FontFamily, 8.5F)
        }, 0, 2);

        return card;
    }

    private Control BuildDatabaseHistory(DatabaseDetailsResponse details)
    {
        var card = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(6),
            Padding = new Padding(1),
            BackColor = Color.White,
            CellBorderStyle = TableLayoutPanelCellBorderStyle.Single
        };
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        card.Controls.Add(new Label
        {
            Text = "تاریخچه بکاپ",
            Dock = DockStyle.Fill,
            Padding = new Padding(14, 0, 14, 0),
            TextAlign = ContentAlignment.MiddleRight,
            Font = new Font(Font.FontFamily, 11F, FontStyle.Bold)
        }, 0, 0);

        var grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            BackgroundColor = Color.White,
            BorderStyle = BorderStyle.None,
            EnableHeadersVisualStyles = false
        };
        grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(241, 244, 248);
        grid.Columns.Add("Date", "زمان");
        grid.Columns.Add("Status", "وضعیت");
        grid.Columns.Add("Verify", "سلامت");
        grid.Columns.Add("Size", "حجم");
        grid.Columns.Add("Duration", "مدت");
        grid.Columns.Add("Local", "Local");

        foreach (var backup in details.Backups.Take(40))
        {
            var duration = backup.CompletedAtUtc.HasValue
                ? FormatDurationAxis(Math.Max(0, (backup.CompletedAtUtc.Value - backup.StartedAtUtc).TotalSeconds))
                : "—";

            grid.Rows.Add(
                FormatDashboardTime(backup.CompletedAtUtc ?? backup.StartedAtUtc),
                FormatBackupStatus(backup.Status),
                FormatVerificationStatus(backup.VerificationStatus),
                FormatBytes(backup.SizeBytes),
                duration,
                backup.LocalFileAvailable ? "موجود" : "ناموجود");
        }

        card.Controls.Add(grid, 0, 1);
        return card;
    }

    private Control BuildDatabaseInfoCard(DatabaseDetailsResponse details)
    {
        var latestReplicas = details.Backups.Count == 0
            ? Array.Empty<DatabaseReplicaHistoryResponse>()
            : details.Replicas
                .Where(x => x.BackupRecordId == details.Backups[0].Id)
                .ToArray();

        var replicaText = latestReplicas.Length == 0
            ? "Replica: مقصدی برای آخرین بکاپ ثبت نشده"
            : "Replica: " + string.Join(
                " • ",
                latestReplicas.Select(x => $"{x.Name}: {FormatReplicaStatus(x.Status)}"));

        var schedule = ScheduleEditor.FormatCron(details.Database.Policy?.ScheduleCron);
        var text =
            $"SQL Server: {details.Database.Host}{(details.Database.Port is > 0 ? $":{details.Database.Port}" : string.Empty)}\r\n" +
            $"Database: {details.Database.DatabaseName}\r\n" +
            $"زمان‌بندی: {schedule}\r\n" +
            replicaText;

        return new Panel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(6),
            Padding = new Padding(14),
            BackColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle,
            Controls =
            {
                new Label
                {
                    Text = text,
                    Dock = DockStyle.Fill,
                    TextAlign = ContentAlignment.MiddleRight,
                    ForeColor = Color.FromArgb(70, 80, 95)
                }
            }
        };
    }

    private static string FormatBackupStatus(int status) => status switch
    {
        2 => "موفق",
        3 => "ناموفق",
        1 => "در حال اجرا",
        _ => "در انتظار"
    };

    private static string FormatVerificationStatus(int? status) => status switch
    {
        2 => "موفق",
        3 => "ناموفق",
        1 => "در حال بررسی",
        0 => "درخواست نشده",
        _ => "—"
    };

    private static string FormatReplicaStatus(int status) => status switch
    {
        2 => "موفق",
        3 => "ناموفق",
        1 => "در حال ارسال",
        _ => "در انتظار"
    };

    private async Task AddDatabaseAsync()
    {
        using var dialog = new AddDatabaseForm();
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Request is null)
            return;

        SetBusy(true);
        try
        {
            var created = await _api.CreateDatabaseAsync(dialog.Request);
            if (created is not null)
            {
                try
                {
                    await _api.TestDatabaseAsync(created.Id);
                    OdinDialog.Show(
                        this,
                        "دیتابیس ثبت شد و اتصال با موفقیت تست شد.",
                        "OdinVault",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    OdinDialog.Show(
                        this,
                        $"دیتابیس ثبت شد، اما تست اتصال ناموفق بود:{Environment.NewLine}{ex.Message}",
                        "OdinVault",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
            }

            await RefreshAllAsync();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task DiscoverDatabasesAsync()
    {
        using var dialog = new DiscoverDatabasesForm(_api);
        dialog.ShowDialog(this);

        if (dialog.AnyAdded)
            await RefreshAllAsync();
    }

    private async Task EditSelectedAsync()
    {
        if (!TryGetSelectedDatabaseId(out var id))
            return;

        SetBusy(true);
        DatabaseResponse? database;
        try
        {
            database = await _api.GetDatabaseAsync(id);
        }
        catch (Exception ex)
        {
            ShowError(ex);
            return;
        }
        finally
        {
            SetBusy(false);
        }

        if (database is null)
            return;

        using var dialog = new EditDatabaseForm(database);
        if (dialog.ShowDialog(this) != DialogResult.OK ||
            dialog.DatabaseRequest is null ||
            dialog.PolicyRequest is null)
            return;

        SetBusy(true);
        try
        {
            await _api.UpdateDatabaseAsync(id, dialog.DatabaseRequest);
            await _api.UpdateBackupPolicyAsync(id, dialog.PolicyRequest);
            await RefreshAllAsync();

            OdinDialog.Show(
                this,
                "تنظیمات دیتابیس با موفقیت بروزرسانی شد.",
                "OdinVault",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task DeleteSelectedAsync()
    {
        if (!TryGetSelectedDatabaseId(out var id))
            return;

        var row = _grid.SelectedRows.Count == 1 ? _grid.SelectedRows[0] : _grid.CurrentRow;
        var name = row is null ? "این دیتابیس" : Convert.ToString(row.Cells["Name"].Value) ?? "این دیتابیس";

        var answer = OdinDialog.Show(
            this,
            $"«{name}» از OdinVault حذف شود؟{Environment.NewLine}{Environment.NewLine}" +
            "تنظیمات و تاریخچه OdinVault حذف می‌شود، اما فایل‌های بکاپ موجود روی دیسک نگه داشته می‌شوند.",
            "حذف اتصال دیتابیس",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);

        if (answer != DialogResult.Yes)
            return;

        SetBusy(true);
        try
        {
            await _api.DeleteDatabaseAsync(id, deleteHistory: true, deleteFiles: false);
            await RefreshAllAsync();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task TestSelectedAsync()
    {
        if (!TryGetSelectedDatabaseId(out var id))
            return;

        SetBusy(true);
        try
        {
            await _api.TestDatabaseAsync(id);
            OdinDialog.Show(this, "اتصال به SQL Server موفق است.", "تست اتصال", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private bool _updating;

    private async Task CheckForUpdatesAsync(bool silent)
    {
        if (_updating || IsDisposed) return;
        _updating = true;
        _updateButton.Enabled = false;
        try
        {
            var update = await _updates.CheckAsync();
            if (IsDisposed) return;

            if (!update.IsUpdateAvailable)
            {
                if (!silent)
                {
                    OdinDialog.Show(
                        this,
                        $"OdinVault به‌روز است. نسخه فعلی: {update.CurrentVersion}",
                        "بروزرسانی OdinVault",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }
                return;
            }

            var answer = OdinDialog.Show(
                this,
                $"نسخه جدید {update.TagName} موجود است.{Environment.NewLine}" +
                $"نسخه فعلی: {update.CurrentVersion}{Environment.NewLine}{Environment.NewLine}" +
                "دانلود و نصب شود؟",
                "بروزرسانی OdinVault",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Information);

            if (answer != DialogResult.Yes)
                return;

            _updateButton.Text = "در حال دانلود...";
            using var progressDialog = new UpdateProgressForm(update.TagName);
            progressDialog.Show(this);
            progressDialog.BringToFront();

            var progress = new Progress<UpdateDownloadProgress>(value =>
            {
                if (IsDisposed || progressDialog.IsDisposed) return;
                _updateButton.Text = $"دانلود بروزرسانی {value.Percent}%";
                progressDialog.Report(value);
            });

            var installer = await _updates.DownloadInstallerAsync(update, progress);
            if (IsDisposed) return;
            progressDialog.MarkCompleted();

            OdinDialog.Show(
                this,
                "دانلود کامل شد. OdinVault Manager بسته می‌شود و نصب نسخه جدید شروع خواهد شد.",
                "بروزرسانی OdinVault",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);

            GitHubUpdateService.LaunchInstaller(installer);
            Application.Exit();
        }
        catch (Exception ex)
        {
            if (!silent && !IsDisposed)
                ShowError(ex);
        }
        finally
        {
            _updating = false;
            if (!IsDisposed)
            {
                _updateButton.Text = "بررسی بروزرسانی";
                _updateButton.Enabled = true;
            }
        }
    }

    private void ShowMobileConnection()
    {
        ShowPage("mobile");
    }

    private async Task BackupSelectedAsync()
    {
        _grid.EndEdit();

        var selected = _grid.Rows
            .Cast<DataGridViewRow>()
            .Where(r => r.Visible && r.Tag is Guid)
            .Where(r => Convert.ToBoolean(r.Cells["Selected"].Value ?? false))
            .Select(r => new
            {
                Id = (Guid)r.Tag!,
                Name = Convert.ToString(r.Cells["Name"].Value) ?? "Database"
            })
            .ToList();

        if (selected.Count == 0)
        {
            OdinDialog.Show(
                this,
                "حداقل یک دیتابیس را از ستون «انتخاب» تیک بزنید.",
                "OdinVault",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        var answer = OdinDialog.Show(
            this,
            $"برای {selected.Count} دیتابیس تیک‌خورده در فهرست فعلی بکاپ گرفته شود؟\r\n" +
            string.Join("، ", selected.Take(5).Select(x => x.Name)) + (selected.Count > 5 ? " …" : ""),
            "OdinVault",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);

        if (answer != DialogResult.Yes)
            return;

        SetBusy(true);
        var succeeded = 0;
        var errors = new List<string>();

        try
        {
            foreach (var db in selected)
            {
                try
                {
                    _backupButton.Text = $"در حال بکاپ {succeeded + errors.Count + 1} از {selected.Count}";
                    await _api.RunBackupAsync(db.Id, progress: new Progress<string>(text => { if (!IsDisposed) _agentStatus.Text = $"{db.Name}: {text}"; }));
                    succeeded++;
                    foreach (DataGridViewRow row in _grid.Rows)
                        if (Equals(row.Tag, db.Id)) row.Cells["Selected"].Value = false;
                }
                catch (Exception ex)
                {
                    errors.Add($"{db.Name}: {ex.Message}");
                }
            }

            var message = $"{succeeded} بکاپ با موفقیت انجام شد.";
            if (errors.Count > 0)
                message += Environment.NewLine + Environment.NewLine +
                           "خطاها:" + Environment.NewLine +
                           string.Join(Environment.NewLine, errors);

            OdinDialog.Show(
                this,
                message,
                "OdinVault",
                MessageBoxButtons.OK,
                errors.Count == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);

            await RefreshAllAsync();
        }
        finally
        {
            _backupButton.Text = UiText.Current("بکاپ موارد تیک‌خورده");
            SetBusy(false);
        }
    }

    private bool TryGetSelectedDatabaseId(out Guid id)
    {
        id = Guid.Empty;

        if (_grid.SelectedRows.Count == 1 && _grid.SelectedRows[0].Tag is Guid selected)
        {
            id = selected;
            return true;
        }

        OdinDialog.Show(this, "ابتدا یک دیتابیس را انتخاب کنید.", "OdinVault", MessageBoxButtons.OK, MessageBoxIcon.Information);
        return false;
    }

    private void SetBusy(bool busy)
    {
        Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
        if (!busy)
            Cursor.Current = Cursors.Default;
        _moreButton.Enabled = _refreshButton.Enabled = !busy;
        _discoverButton.Enabled = !busy;
        _editButton.Enabled = !busy;
        _testButton.Enabled = !busy;
        _backupButton.Enabled = !busy;
        _detailsButton.Enabled = !busy;
        _updateButton.Enabled = !busy && !_updating;
    }

    private void ShowError(Exception ex)
    {
        OdinDialog.Show(
            this,
            SetupWizard.Guidance(ex),
            "خطای OdinVault",
            MessageBoxButtons.OK,
            MessageBoxIcon.Error);
    }
}

internal sealed class EditDatabaseForm : Form
{
    private readonly TextBox _name = new();
    private readonly TextBox _host = new();
    private readonly NumericUpDown _port = new() { Minimum = 0, Maximum = 65535 };
    private readonly TextBox _database = new();
    private readonly TextBox _username = new();
    private readonly TextBox _password = new() { UseSystemPasswordChar = true };
    private readonly CheckBox _clearPassword = new() { Text = "حذف رمز ذخیره‌شده", AutoSize = true };
    private readonly TextBox _backupDirectory = new();
    private readonly NumericUpDown _maxBackups = new() { Minimum = 1, Maximum = 1000 };
    private readonly ScheduleEditor _schedule = new();
    private readonly CheckBox _trustCertificate = new() { Text = "اعتماد به گواهی بدون اعتبارسنجی", AutoSize = true };
    private readonly CheckBox _verify = new() { Text = "بررسی سلامت بکاپ", AutoSize = true };
    private readonly CheckBox _enabled = new() { Text = "فعال", AutoSize = true };

    public UpdateDatabaseRequest? DatabaseRequest { get; private set; }
    public UpdateBackupPolicyRequest? PolicyRequest { get; private set; }

    public EditDatabaseForm(DatabaseResponse database)
    {
        Text = $"ویرایش {database.Name}";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(620, 790);
        Font = new Font("Segoe UI", 10F);
        RightToLeft = RightToLeft.Yes;
        RightToLeftLayout = true;

        _clearPassword.Enabled = database.HasPassword;
        _clearPassword.CheckedChanged += (_, _) => _password.Enabled = !_clearPassword.Checked;
        _name.Text = database.Name;
        _host.Text = database.Host;
        _port.Value = Math.Clamp(database.Port ?? 0, 0, 65535);
        _database.Text = database.DatabaseName;
        _username.Text = database.Username;
        _trustCertificate.Checked = database.TrustServerCertificate;
        _enabled.Checked = database.IsEnabled;

        if (database.Policy is not null)
        {
            _backupDirectory.Text = database.Policy.BackupDirectory;
            _maxBackups.Value = Math.Clamp(database.Policy.MaxLocalBackups, 1, 1000);
            _verify.Checked = database.Policy.VerifyAfterBackup;
            _schedule.ScheduleCron = database.Policy.ScheduleCron;
        }
        else
        {
            _backupDirectory.Text = SetupWizard.LocalFolder;
            _maxBackups.Value = 7;
            _verify.Checked = true;
        }

        BuildUi(database.HasPassword);
    
        UiLayout.Apply(this);
    }

    private void BuildUi(bool hasPassword)
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(18),
            ColumnCount = 2,
            RowCount = 14
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 180));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        AddField(panel, 0, "نام نمایشی", _name);
        AddField(panel, 1, "SQL Server", _host);
        AddField(panel, 2, "پورت (۰ خودکار)", _port);
        AddField(panel, 3, "نام دیتابیس", _database);
        AddField(panel, 4, "کاربر SQL (اختیاری)", _username);
        AddField(panel, 5, hasPassword ? "رمز (خالی بماند تا تغییر نکند)" : "رمز SQL", _password);
        AddField(panel, 6, "پوشه اصلی بکاپ‌ها", UiLayout.FolderInput(_backupDirectory));
        AddField(panel, 7, "تعداد نگهداری", _maxBackups);
        AddField(panel, 8, "زمان‌بندی", _schedule, 175);

        var checks = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true
        };
        checks.Controls.AddRange([_enabled, _verify]);
        UiLayout.AdvancedOptions(checks, _trustCertificate, _clearPassword);
        panel.Controls.Add(checks, 0, 9);
        panel.SetColumnSpan(checks, 2);

        var note = new Label
        {
            Text = "زمان‌بندی را ساده انتخاب کنید. برای الگوهای خاص می‌توانید حالت «پیشرفته (Cron)» را انتخاب کنید.",
            AutoSize = true,
            MaximumSize = new Size(560, 0),
            ForeColor = SystemColors.GrayText
        };
        panel.Controls.Add(note, 0, 10);
        panel.SetColumnSpan(note, 2);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            AutoSize = true
        };
        var cancel = new Button { Text = "انصراف", DialogResult = DialogResult.Cancel, AutoSize = true };
        var save = new Button { Text = "ذخیره تغییرات", AutoSize = true };
        save.Click += SaveClicked;

        buttons.Controls.Add(cancel);
        buttons.Controls.Add(save);
        panel.Controls.Add(buttons, 0, 13);
        panel.SetColumnSpan(buttons, 2);

        AcceptButton = save;
        CancelButton = cancel;
        Controls.Add(panel);
    }

    private void SaveClicked(object? sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_name.Text) ||
            string.IsNullOrWhiteSpace(_host.Text) ||
            string.IsNullOrWhiteSpace(_database.Text) ||
            string.IsNullOrWhiteSpace(_backupDirectory.Text))
        {
            OdinDialog.Show(
                this,
                "نام، سرور، نام دیتابیس و مسیر بکاپ الزامی است.",
                "OdinVault",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        if (_clearPassword.Checked && !OdinDialog.Confirm(this,
            "رمز ذخیره‌شده حذف شود؟ اگر اتصال به این رمز نیاز داشته باشد، بکاپ بعدی انجام نمی‌شود."))
            return;

        DatabaseRequest = new UpdateDatabaseRequest(
            _name.Text.Trim(),
            _host.Text.Trim(),
            _port.Value == 0 ? null : (int)_port.Value,
            _database.Text.Trim(),
            NullIfWhiteSpace(_username.Text),
            _clearPassword.Checked || string.IsNullOrWhiteSpace(_password.Text) ? null : _password.Text,
            _clearPassword.Checked,
            _trustCertificate.Checked,
            _enabled.Checked);

        try
        {
            PolicyRequest = new UpdateBackupPolicyRequest(
                _backupDirectory.Text.Trim(),
                (int)_maxBackups.Value,
                _verify.Checked,
                _schedule.ScheduleCron,
                _enabled.Checked);
        }
        catch (InvalidOperationException ex)
        {
            OdinDialog.Show(this, ex.Message, "زمان‌بندی", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        DialogResult = DialogResult.OK;
        Close();
    }

    private static void AddField(TableLayoutPanel panel, int row, string label, Control control, float height = 43)
    {
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        var caption = new Label
        {
            Text = label,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            AutoSize = true
        };
        control.Dock = DockStyle.Fill;
        panel.Controls.Add(caption, 0, row);
        panel.Controls.Add(control, 1, row);
    }

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

internal sealed class AddDatabaseForm : Form
{
    private readonly TextBox _name = new();
    private readonly TextBox _host = new() { Text = "localhost" };
    private readonly NumericUpDown _port = new() { Minimum = 0, Maximum = 65535, Value = 1433 };
    private readonly TextBox _database = new();
    private readonly TextBox _username = new();
    private readonly TextBox _password = new() { UseSystemPasswordChar = true };
    private readonly TextBox _backupDirectory = new() { Text = SetupWizard.LocalFolder };
    private readonly NumericUpDown _maxBackups = new() { Minimum = 1, Maximum = 1000, Value = 7 };
    private readonly ScheduleEditor _schedule = new();
    private readonly CheckBox _trustCertificate = new() { Text = "اعتماد به گواهی بدون اعتبارسنجی", Checked = false, AutoSize = true };
    private readonly CheckBox _verify = new() { Text = "بررسی سلامت بکاپ", Checked = true, AutoSize = true };
    private readonly CheckBox _enabled = new() { Text = "فعال", Checked = true, AutoSize = true };

    public CreateDatabaseRequest? Request { get; private set; }

    public AddDatabaseForm()
    {
        Text = "افزودن دیتابیس";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(570, 740);
        Font = new Font("Segoe UI", 10F);
        RightToLeft = RightToLeft.Yes;
        RightToLeftLayout = true;

        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(18),
            ColumnCount = 2,
            RowCount = 13
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        AddField(panel, 0, "نام نمایشی", _name);
        AddField(panel, 1, "SQL Server", _host);
        AddField(panel, 2, "پورت (۰ خودکار)", _port);
        AddField(panel, 3, "نام دیتابیس", _database);
        AddField(panel, 4, "کاربر SQL (اختیاری)", _username);
        AddField(panel, 5, "رمز SQL", _password);
        AddField(panel, 6, "پوشه اصلی بکاپ‌ها", UiLayout.FolderInput(_backupDirectory));
        AddField(panel, 7, "تعداد فایل محلی", _maxBackups);
        AddField(panel, 8, "زمان‌بندی", _schedule, 175);

        var checks = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true
        };
        checks.Controls.AddRange([_enabled, _verify]);
        UiLayout.AdvancedOptions(checks, _trustCertificate);
        panel.Controls.Add(checks, 0, 9);
        panel.SetColumnSpan(checks, 2);

        var note = new Label
        {
            Text = "برای SQL روی رایانه دیگر، مسیر مشترک قابل دسترسی برای هر دو سرویس را وارد کنید.",
            AutoSize = true,
            MaximumSize = new Size(520, 0),
            ForeColor = SystemColors.GrayText
        };
        panel.Controls.Add(note, 0, 10);
        panel.SetColumnSpan(note, 2);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            AutoSize = true
        };

        var cancel = new Button { Text = "انصراف", DialogResult = DialogResult.Cancel, AutoSize = true };
        var save = new Button { Text = "ذخیره", AutoSize = true };
        save.Click += SaveClicked;

        buttons.Controls.Add(cancel);
        buttons.Controls.Add(save);
        panel.Controls.Add(buttons, 0, 12);
        panel.SetColumnSpan(buttons, 2);

        AcceptButton = save;
        CancelButton = cancel;
        Controls.Add(panel);
    
        UiLayout.Apply(this);
    }

    private static void AddField(TableLayoutPanel panel, int row, string label, Control control, float height = 43)
    {
        panel.RowStyles.Add(new RowStyle(SizeType.Absolute, height));

        var caption = new Label
        {
            Text = label,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            AutoSize = true
        };

        control.Dock = DockStyle.Fill;
        panel.Controls.Add(caption, 0, row);
        panel.Controls.Add(control, 1, row);
    }

    private void SaveClicked(object? sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_name.Text) ||
            string.IsNullOrWhiteSpace(_host.Text) ||
            string.IsNullOrWhiteSpace(_database.Text) ||
            string.IsNullOrWhiteSpace(_backupDirectory.Text))
        {
            OdinDialog.Show(this, "نام، سرور، نام دیتابیس و مسیر بکاپ الزامی است.", "OdinVault", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string? scheduleCron;
        try
        {
            scheduleCron = _schedule.ScheduleCron;
        }
        catch (InvalidOperationException ex)
        {
            OdinDialog.Show(this, ex.Message, "زمان‌بندی", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        Request = new CreateDatabaseRequest(
            _name.Text.Trim(),
            _host.Text.Trim(),
            _port.Value == 0 ? null : (int)_port.Value,
            _database.Text.Trim(),
            NullIfWhiteSpace(_username.Text),
            NullIfWhiteSpace(_password.Text),
            _trustCertificate.Checked,
            _backupDirectory.Text.Trim(),
            (int)_maxBackups.Value,
            _verify.Checked,
            scheduleCron,
            _enabled.Checked);

        DialogResult = DialogResult.OK;
        Close();
    }

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
