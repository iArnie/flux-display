using System.Drawing;
using System.Windows.Forms;

namespace FluxDisplay;

/// <summary>
/// Settings dialog (tray menu). Edits a clone of the config; on OK the caller
/// saves it for the next launch. The autostart checkbox controls Windows immediately.
/// Exists only while open, so it costs nothing at runtime.
/// </summary>
public sealed class SettingsDialog : Form
{
    private static readonly (string Id, string Label)[] MetricChoices =
    {
        ("cpu_temp",    "cpu_temp: (temp, °C)"),
        ("gpu_temp",    "gpu_temp: (edge temp, °C, whole ° NVDA)"),
        ("gpu_hotspot", "gpu_hotspot: (hot spot, °C, decimals)"),
        ("cpu_load",    "cpu_load: (load, %)"),
        ("gpu_load",    "gpu_load: (load, %)"),
        ("cpu_clock",   "cpu_clock: (clock, GHz)"),
        ("gpu_clock",   "gpu_clock: (clock, GHz)"),
        ("gpu_power",   "gpu_power: (power, ×10 W)"),
        ("ram_load",    "ram_load: (memory load, %, needs memory group)"),
        ("fan_rpm",     "fan_rpm: (fan speed, ×100 RPM, needs mobo group)"),
    };

    private readonly AppConfig _draft;
    private readonly ComboBox _f1Metric, _f2Metric;
    private readonly CheckBox _f1Enabled, _f2Enabled;
    private readonly TextBox _f1Scale, _f2Scale, _gpuMatch;
    private readonly NumericUpDown _poll;
    private readonly CheckBox _mobo, _mem, _autostart;
    private readonly bool _autostartInitial;

    public SettingsDialog(AppConfig current)
    {
        _draft = current.Clone();

        Text = "flux-display settings";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(500, 332);
        Font = new Font("Segoe UI", 9f);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 10,
            Padding = new Padding(10),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 95));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 55));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 60));

        int row = 0;
        layout.Controls.Add(Header("Panel fields (XX.X each, 0.0–99.9)"), 0, row++);
        layout.SetColumnSpan(layout.Controls[layout.Controls.Count - 1], 4);

        (_f1Metric, _f1Enabled, _f1Scale) = AddFieldRow(layout, row++, "Field 1", _draft.Field1);
        (_f2Metric, _f2Enabled, _f2Scale) = AddFieldRow(layout, row++, "Field 2", _draft.Field2);

        layout.Controls.Add(Header("Polling && GPU"), 0, row++);
        layout.SetColumnSpan(layout.Controls[layout.Controls.Count - 1], 4);

        layout.Controls.Add(new Label { Text = "Poll interval (s)", AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
        _poll = new NumericUpDown { Minimum = 0.5m, Maximum = 60m, Increment = 0.5m, DecimalPlaces = 1, Value = (decimal)_draft.PollIntervalSeconds, Width = 60 };
        layout.Controls.Add(_poll, 1, row);
        row++;

        layout.Controls.Add(new Label { Text = "GpuMatch", AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
        _gpuMatch = new TextBox { Text = _draft.GpuMatch ?? "", PlaceholderText = "optional, e.g. RTX", Width = 140 };
        layout.Controls.Add(_gpuMatch, 1, row);
        layout.SetColumnSpan(_gpuMatch, 2);
        row++;

        _mobo = new CheckBox { Text = "Motherboard sensors (fan RPM; adds EC/SMBus cost)", AutoSize = true, Checked = _draft.EnableMotherboardSensors };
        layout.Controls.Add(_mobo, 0, row++);
        layout.SetColumnSpan(_mobo, 4);
        _mem = new CheckBox { Text = "Memory sensors (RAM load)", AutoSize = true, Checked = _draft.EnableMemorySensors };
        layout.Controls.Add(_mem, 0, row++);
        layout.SetColumnSpan(_mem, 4);

        _autostartInitial = Autostart.IsEnabled();
        _autostart = new CheckBox
        {
            Text = "Start at logon (elevated Scheduled Task; replaces install step 3)",
            AutoSize = true,
            Checked = _autostartInitial,
        };
        layout.Controls.Add(_autostart, 0, row++);
        layout.SetColumnSpan(_autostart, 4);

        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, Height = 36, Padding = new Padding(0, 0, 8, 0) };
        var ok = new Button { Text = "Save", DialogResult = DialogResult.OK, Width = 75 };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 75 };
        ok.Click += (_, _) => { if (Commit()) DialogResult = DialogResult.OK; else DialogResult = DialogResult.None; };
        buttons.Controls.Add(ok);
        buttons.Controls.Add(cancel);

        Controls.Add(layout);
        Controls.Add(buttons);
        AcceptButton = ok;
        CancelButton = cancel;
    }

    private (ComboBox metric, CheckBox enabled, TextBox scale) AddFieldRow(TableLayoutPanel layout, int row, string label, FieldConfig f)
    {
        layout.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Font = new Font(Font, FontStyle.Bold) }, 0, row);
        var metric = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280, DropDownWidth = 280 };
        foreach (var (id, text) in MetricChoices) metric.Items.Add(text);
        var idx = Array.FindIndex(MetricChoices, m => m.Id == f.Metric);
        metric.SelectedIndex = idx >= 0 ? idx : 0;
        layout.Controls.Add(metric, 1, row);
        var enabled = new CheckBox { Text = "On", Checked = f.Enabled, Anchor = AnchorStyles.Left };
        layout.Controls.Add(enabled, 2, row);
        var scale = new TextBox { Text = f.Scale?.ToString("R", System.Globalization.CultureInfo.InvariantCulture) ?? "", PlaceholderText = "scale", Width = 50 };
        layout.Controls.Add(scale, 3, row);
        return (metric, enabled, scale);
    }

    private Label Header(string text) =>
        new() { Text = text, AutoSize = true, Font = new Font(Font, FontStyle.Bold), Padding = new Padding(0, 6, 0, 2) };

    /// <summary>Validate and write form state into the draft. False = validation failed.</summary>
    private bool Commit()
    {
        if (!double.TryParse(_f1Scale.Text, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var s1) && _f1Scale.Text.Trim() != "")
            return Warn("Field 1 scale must be a number (or empty for default).");
        if (!double.TryParse(_f2Scale.Text, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var s2) && _f2Scale.Text.Trim() != "")
            return Warn("Field 2 scale must be a number (or empty for default).");

        if (!double.IsFinite(s1) || !double.IsFinite(s2))
            return Warn("Scales must be finite numbers.");

        _draft.Field1.Metric = MetricChoices[_f1Metric.SelectedIndex].Id;
        _draft.Field1.Enabled = _f1Enabled.Checked;
        _draft.Field1.Scale = _f1Scale.Text.Trim() == "" ? null : s1;
        _draft.Field2.Metric = MetricChoices[_f2Metric.SelectedIndex].Id;
        _draft.Field2.Enabled = _f2Enabled.Checked;
        _draft.Field2.Scale = _f2Scale.Text.Trim() == "" ? null : s2;
        _draft.PollIntervalSeconds = (double)_poll.Value;
        _draft.GpuMatch = string.IsNullOrWhiteSpace(_gpuMatch.Text) ? null : _gpuMatch.Text.Trim();
        _draft.EnableMotherboardSensors = _mobo.Checked;
        _draft.EnableMemorySensors = _mem.Checked;

        // Autostart is system state, not config: apply only on change, confirm both ways
        // (guards accidental mis-clicks per design), and repair-by-rewrite via schtasks /f.
        if (_autostart.Checked != _autostartInitial)
        {
            var enabling = _autostart.Checked;
            var verb = enabling ? "Enable" : "Disable";
            var detail = enabling
                ? "This creates an elevated Scheduled Task that starts flux-display at logon."
                : "This deletes the logon Scheduled Task. flux-display will no longer start automatically.";
            var answer = MessageBox.Show(this, $"{verb} autostart?\n\n{detail}", "flux-display",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (answer == DialogResult.Yes)
            {
                try
                {
                    if (enabling) Autostart.Enable(Application.ExecutablePath);
                    else Autostart.Disable();
                }
                catch (Exception ex)
                {
                    return Warn($"Could not {verb.ToLowerInvariant()} autostart:\n{ex.Message}");
                }
            }
            // "No" = leave system state untouched; checkbox re-reads actual state next open.
        }
        return true;

        static bool Warn(string msg) { MessageBox.Show(msg, "flux-display", MessageBoxButtons.OK, MessageBoxIcon.Warning); return false; }
    }

    /// <summary>The edited config (valid only after DialogResult.OK).</summary>
    public AppConfig Result => _draft;
}
