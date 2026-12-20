namespace OdinVault.Manager;

internal static class UiLayout
{
    private static string _currentLanguage = "fa";
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TableLayoutPanel, TableLayoutSnapshot> TableSnapshots = new();

    public static string CurrentLanguage => _currentLanguage;

    public static void SetLanguage(string? language)
    {
        _currentLanguage = UiText.IsPersian(language) ? "fa" : "en";
    }

    public static void Apply(Control root, string? language = null, bool translateText = true)
    {
        var effectiveLanguage = language ?? _currentLanguage;
        SetLanguage(effectiveLanguage);
        ApplyRecursive(root, UiText.IsPersian(effectiveLanguage), effectiveLanguage, translateText);
        if (root is AddDatabaseForm or EditDatabaseForm or DiscoverDatabasesForm or RestoreWizardForm
            or ReplicaSetupForm or ReplicaReceiverForm or StorageTargetEditForm)
        {
            var dialog = (Form)root;
            dialog.Load -= PrepareDialog;
            dialog.Load += PrepareDialog;
        }
    }

    private static void PrepareDialog(object? sender, EventArgs e)
    {
        if (sender is not Form form) return;
        if (form.Owner is MainForm { IsOdinDarkTheme: true }) MainForm.StyleDark(form);
        var area = Screen.FromControl(form.Owner ?? form).WorkingArea;
        if (form.Width <= area.Width && form.Height <= area.Height &&
            form.MinimumSize.Width <= area.Width && form.MinimumSize.Height <= area.Height) return;

        var content = form.Controls[0];
        var preferred = form.ClientSize;
        form.MinimumSize = new Size(Math.Min(area.Width, 480), Math.Min(area.Height, 350));
        form.AutoScroll = true;
        content.Dock = DockStyle.None;
        content.Anchor = AnchorStyles.Left | AnchorStyles.Top;
        content.Location = Point.Empty;
        void Fit() => content.Size = new Size(Math.Max(preferred.Width, form.ClientSize.Width),
            Math.Max(preferred.Height, form.ClientSize.Height));
        form.ClientSizeChanged += (_, _) => Fit();
        var width = Math.Min(form.Width, area.Width);
        var height = Math.Min(form.Height, area.Height);
        form.SetBounds(area.Left + (area.Width - width) / 2, area.Top + (area.Height - height) / 2, width, height);
        Fit();
    }

    internal static void AdvancedOptions(FlowLayoutPanel panel, params CheckBox[] options)
    {
        var toggle = new Button { AutoSize = true, Text = "گزینه‌های پیشرفته ▾" };
        panel.Controls.Add(toggle);
        panel.Controls.AddRange(options);
        panel.SetFlowBreak(toggle, true);
        panel.AutoScroll = true;
        void ShowOptions(bool expanded)
        {
            foreach (var option in options) option.Visible = expanded;
            toggle.Text = UiText.Current(expanded ? "بستن گزینه‌های پیشرفته ▴"
                : options.Any(x => x.Checked) ? "پیشرفته (گزینه فعال) ▾" : "گزینه‌های پیشرفته ▾");
        }
        // Existing certificate exceptions must remain visible on entry.
        var open = options.Any(x => x.Checked);
        ShowOptions(open);
        toggle.Click += (_, _) => ShowOptions(open = !open);
    }

    internal static Control FolderInput(TextBox path)
    {
        var panel = new Panel();
        path.Dock = DockStyle.Fill;
        path.RightToLeft = RightToLeft.No;
        var browse = new Button { Dock = DockStyle.Right, Text = "…", Width = 42, AccessibleName = "انتخاب پوشه بکاپ" };
        browse.Click += (_, _) =>
        {
            using var picker = new FolderBrowserDialog { Description = "پوشه قابل دسترسی برای سرویس بکاپ و SQL Server" };
            if (picker.ShowDialog(panel) == DialogResult.OK) path.Text = picker.SelectedPath;
        };
        panel.Controls.Add(path);
        panel.Controls.Add(browse);
        return panel;
    }

    private static void ApplyRecursive(
        Control control,
        bool rtl,
        string language,
        bool translateText)
    {
        if (translateText && control is not TextBoxBase and not ComboBox)
            control.Text = UiText.TranslateLiteral(control.Text, language);

        // Controls left at Inherit follow the selected language. Explicit LTR inputs
        // (URL, host, API key, paths, etc.) keep RightToLeft.No.
        if (control.RightToLeft != RightToLeft.No ||
            control is not TextBoxBase and not ComboBox)
        {
            control.RightToLeft = rtl ? RightToLeft.Yes : RightToLeft.No;
        }

        if (translateText && control is TextBox input)
            input.PlaceholderText = UiText.TranslateLiteral(input.PlaceholderText, language);
        if (control is Form form)
            form.RightToLeftLayout = rtl;

        if (control is TableLayoutPanel table && table.Tag as string != "shell")
            ApplyTableDirection(table, rtl);

        if (control is FlowLayoutPanel flow)
        {
            if (flow.FlowDirection is FlowDirection.LeftToRight or FlowDirection.RightToLeft)
            {
                flow.FlowDirection = rtl
                    ? FlowDirection.RightToLeft
                    : FlowDirection.LeftToRight;
            }
        }

        if (control is Label label)
            label.TextAlign = MirrorHorizontalAlignment(label.TextAlign, rtl);

        if (control is DataGridView grid)
        {
            if (translateText)
                foreach (DataGridViewColumn column in grid.Columns)
                    column.HeaderText = UiText.TranslateLiteral(column.HeaderText, language);
            grid.RightToLeft = rtl ? RightToLeft.Yes : RightToLeft.No;
            grid.ColumnHeadersDefaultCellStyle.Alignment = rtl
                ? DataGridViewContentAlignment.MiddleRight
                : DataGridViewContentAlignment.MiddleLeft;
        }

        foreach (Control child in control.Controls)
            ApplyRecursive(child, rtl, language, translateText);
    }

    private static void ApplyTableDirection(TableLayoutPanel table, bool rtl)
    {
        if (table.ColumnCount <= 1)
            return;

        if (!TableSnapshots.TryGetValue(table, out var snapshot))
        {
            snapshot = new TableLayoutSnapshot(
                table.ColumnCount,
                table.ColumnStyles
                    .Cast<ColumnStyle>()
                    .Select(x => new ColumnStyleSnapshot(x.SizeType, x.Width))
                    .ToArray(),
                table.Controls
                    .Cast<Control>()
                    .ToDictionary(
                        child => child,
                        child => new CellSnapshot(
                            table.GetColumn(child),
                            Math.Max(1, table.GetColumnSpan(child)))));

            TableSnapshots.Add(table, snapshot);
        }

        if (snapshot.ColumnCount != table.ColumnCount)
            return;

        var styleCount = Math.Min(table.ColumnStyles.Count, snapshot.ColumnStyles.Length);
        for (var target = 0; target < styleCount; target++)
        {
            var source = rtl ? styleCount - 1 - target : target;
            var original = snapshot.ColumnStyles[source];
            table.ColumnStyles[target].SizeType = original.SizeType;
            table.ColumnStyles[target].Width = original.Width;
        }

        foreach (var pair in snapshot.Cells)
        {
            var child = pair.Key;
            if (!table.Controls.Contains(child))
                continue;

            var original = pair.Value;
            var targetColumn = rtl
                ? table.ColumnCount - original.Column - original.ColumnSpan
                : original.Column;

            if (targetColumn < 0 || targetColumn >= table.ColumnCount)
                continue;

            table.SetColumn(child, targetColumn);
            table.SetColumnSpan(child, original.ColumnSpan);
        }
    }

    private static ContentAlignment MirrorHorizontalAlignment(ContentAlignment alignment, bool rtl)
    {
        if (rtl)
        {
            return alignment switch
            {
                ContentAlignment.TopLeft => ContentAlignment.TopRight,
                ContentAlignment.MiddleLeft => ContentAlignment.MiddleRight,
                ContentAlignment.BottomLeft => ContentAlignment.BottomRight,
                _ => alignment
            };
        }

        return alignment switch
        {
            ContentAlignment.TopRight => ContentAlignment.TopLeft,
            ContentAlignment.MiddleRight => ContentAlignment.MiddleLeft,
            ContentAlignment.BottomRight => ContentAlignment.BottomLeft,
            _ => alignment
        };
    }

    private sealed record TableLayoutSnapshot(
        int ColumnCount,
        ColumnStyleSnapshot[] ColumnStyles,
        Dictionary<Control, CellSnapshot> Cells);

    private sealed record ColumnStyleSnapshot(SizeType SizeType, float Width);

    private sealed record CellSnapshot(int Column, int ColumnSpan);
}
