using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;

namespace NovaDesktop;

internal sealed class ModelTrainingDialog : Form
{
    private readonly TextBox python = new() { Text = "python", Dock = DockStyle.Fill };
    private readonly TextBox data = new() { Dock = DockStyle.Fill };
    private readonly ComboBox name = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDown };
    private readonly ComboBox mode = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly NumericUpDown steps = new() { Minimum = 1, Maximum = 1000000, Value = 1000, Dock = DockStyle.Left, Width = 130, ThousandsSeparator = true };
    private readonly CheckBox resume = new() { Text = "Continue from the previous checkpoint", Checked = true, AutoSize = true };
    private readonly TextBox log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BackColor = Color.FromArgb(20, 26, 36), ForeColor = Color.FromArgb(220, 232, 246), BorderStyle = BorderStyle.FixedSingle, Font = new Font("Cascadia Mono", 9) };
    private readonly Label status = new() { Text = "Ready", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly ProgressBar progress = new() { Dock = DockStyle.Fill, Minimum = 0, Maximum = 1000, Style = ProgressBarStyle.Continuous };
    private readonly Button start = new() { Text = "Start training", AutoSize = true };
    private readonly Button stop = new() { Text = "Stop training", AutoSize = true, Enabled = false };
    private Process? process;
    private bool stopRequested;
    private readonly string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MYNO");

    public ModelTrainingDialog()
    {
        Text = "MYNO AI · Training";
        Width = 800; Height = 650; MinimumSize = new Size(680, 520);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(13, 19, 30); ForeColor = Color.FromArgb(232, 240, 250);
        var training = Path.Combine(root, "training");
        Directory.CreateDirectory(training);
        string interpreterFile = Path.Combine(training, "python-path.txt");
        if (File.Exists(interpreterFile)) python.Text = File.ReadAllText(interpreterFile).Trim();
        foreach (var file in new[] { "train.py", "general.jsonl", "code.jsonl" })
        {
            using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("NovaDesktop." + file)
                ?? throw new InvalidOperationException("A training resource is missing: " + file);
            using var target = File.Create(Path.Combine(training, file));
            resource.CopyTo(target);
        }
        string generalData = Path.Combine(training, "general.jsonl");
        string codeData = Path.Combine(training, "code.jsonl");
        data.Text = generalData;
        name.Items.AddRange(["1.9", "1.6"]); name.Text = "1.9";
        mode.Items.AddRange(["Normal", "Code"]); mode.SelectedIndex = 0;
        name.SelectedIndexChanged += (_, _) =>
        {
            bool code = name.Text.Trim() == "1.6";
            mode.SelectedIndex = code ? 1 : 0;
            if (data.Text == generalData || data.Text == codeData) data.Text = code ? codeData : generalData;
        };
        mode.SelectedIndexChanged += (_, _) =>
        {
            if (data.Text == generalData || data.Text == codeData) data.Text = mode.SelectedIndex == 1 ? codeData : generalData;
        };

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 3, RowCount = 10, BackColor = BackColor };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 145));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        for (int i = 1; i < 9; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        void Row(int index, string title, Control field, Control? extra = null)
        {
            layout.Controls.Add(new Label { Text = title, AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = ForeColor, Margin = new Padding(3, 8, 8, 8) }, 0, index);
            layout.Controls.Add(field, 1, index); field.Margin = new Padding(3, 4, 3, 4);
            if (extra != null) { layout.Controls.Add(extra, 2, index); extra.Margin = new Padding(4); }
        }
        Button Browse(TextBox target, string filter)
        {
            var button = new Button { Text = "Browse…", Dock = DockStyle.Fill };
            button.Click += (_, _) => { using var dialog = new OpenFileDialog { Filter = filter }; if (dialog.ShowDialog(this) == DialogResult.OK) target.Text = dialog.FileName; };
            return button;
        }
        Row(0, "Python", python, Browse(python, "Python|python.exe|Programs|*.exe"));
        Row(1, "Training data", data, Browse(data, "JSONL|*.jsonl|All files|*.*"));
        Row(2, "Model name", name);
        Row(3, "Mode", mode);
        Row(4, "Training steps", steps);
        layout.Controls.Add(resume, 1, 5); resume.Margin = new Padding(3, 10, 3, 10);
        layout.Controls.Add(new Label { Text = "Progress", AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = ForeColor }, 0, 6);
        layout.Controls.Add(progress, 1, 6); layout.SetColumnSpan(progress, 2); progress.Margin = new Padding(3, 8, 3, 8);
        layout.Controls.Add(status, 1, 7); layout.SetColumnSpan(status, 2); status.Margin = new Padding(3, 4, 3, 8);
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
        actions.Controls.Add(start); actions.Controls.Add(stop); layout.Controls.Add(actions, 1, 8); layout.SetColumnSpan(actions, 2);
        var note = new Label { Text = "Experimental: training checkpoints are local. MYNO chat currently uses saved prompt/answer examples; checkpoint weights do not power free-form replies.", AutoSize = true, MaximumSize = new Size(720, 0), ForeColor = Color.FromArgb(160, 180, 203), Margin = new Padding(3, 10, 3, 10) };
        layout.Controls.Add(note, 0, 9); layout.SetColumnSpan(note, 3);
        layout.Controls.Add(log, 0, 10); layout.SetColumnSpan(log, 3);
        layout.RowCount = 11; layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(layout);

        start.Click += async (_, _) => await TrainAsync(training);
        stop.Click += (_, _) => StopTraining();
        FormClosing += (_, e) =>
        {
            if (process is { HasExited: false })
            {
                e.Cancel = true;
                MessageBox.Show(this, "Use Stop training first. The current run will be stopped and the window can close after Python exits.", "Training is running", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        };
    }

    private void StopTraining()
    {
        if (process is not { HasExited: false } active) return;
        if (MessageBox.Show(this,
                "Stop the current run now? Progress since the last completed checkpoint may be lost.",
                "Stop training", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        try
        {
            stopRequested = true;
            status.Text = "Stopping training…";
            stop.Enabled = false;
            active.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception ex) { log.AppendText("Could not stop Python: " + ex.Message + Environment.NewLine); }
    }

    private async Task TrainAsync(string training)
    {
        string entered = name.Text.Trim();
        bool preset = entered is "1.9" or "1.6";
        if (!preset && !Regex.IsMatch(entered, "^[A-Za-z0-9][A-Za-z0-9_-]{0,30}$"))
        { status.Text = "Use letters, numbers, hyphens or underscores for the model name."; return; }
        if (!File.Exists(data.Text)) { status.Text = "Choose an existing JSONL training file."; return; }
        string id = preset ? entered : "custom-" + (mode.SelectedIndex == 1 ? "code-" : "normal-") + entered;
        string folder = Path.Combine(root, "models");
        Directory.CreateDirectory(folder);
        string output = Path.Combine(folder, id);
        bool exists = File.Exists(output + ".pt");
        if (File.Exists(output + ".json") && (!resume.Checked || !exists) &&
            MessageBox.Show(this, "Replace the existing model profile and checkpoint?", "MYNO AI", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        var info = new ProcessStartInfo { FileName = python.Text.Trim(), UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { Path.Combine(training, "train.py"), "--data", data.Text, "--output", output, "--steps", steps.Value.ToString() }) info.ArgumentList.Add(arg);
        if (entered == "1.6" || (!preset && mode.SelectedIndex == 1))
            foreach (var arg in new[] { "--width", "96", "--heads", "4" }) info.ArgumentList.Add(arg);
        if (resume.Checked && exists) { info.ArgumentList.Add("--resume"); info.ArgumentList.Add(output + ".pt"); }
        stopRequested = false; start.Enabled = false; stop.Enabled = false; progress.Value = 0; status.Text = "Starting training…"; log.Clear();
        try
        {
            using var p = new Process { StartInfo = info }; process = p;
            p.OutputDataReceived += (_, e) => { if (e.Data != null) BeginInvoke(() => AppendTrainingLine(e.Data)); };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) BeginInvoke(() => AppendTrainingLine(e.Data)); };
            p.Start(); process = p; stop.Enabled = true; p.BeginOutputReadLine(); p.BeginErrorReadLine();
            await p.WaitForExitAsync();
            if (p.ExitCode == 0) File.WriteAllText(Path.Combine(training, "python-path.txt"), python.Text.Trim());
            if (stopRequested) status.Text = "Training stopped. You can continue from the last saved checkpoint.";
            else if (p.ExitCode == 0) { status.Text = "Training complete. Reload MYNO models to see the profile."; progress.Value = progress.Maximum; }
            else status.Text = $"Training failed (exit code {p.ExitCode}). Check Python and PyTorch.";
        }
        catch (Exception ex) { status.Text = "Training could not start."; log.AppendText(ex.Message + Environment.NewLine); }
        finally { process = null; start.Enabled = true; stop.Enabled = false; }
    }

    private void AppendTrainingLine(string line)
    {
        if (IsDisposed) return;
        log.AppendText(line + Environment.NewLine);
        Match match = Regex.Match(line, @"(?<current>\d+)\s*/\s*(?<total>\d+)\s+loss=");
        if (match.Success && int.TryParse(match.Groups["current"].Value, out int current) && int.TryParse(match.Groups["total"].Value, out int total) && total > 0)
        {
            progress.Value = Math.Clamp((int)(current * 1000L / total), 0, progress.Maximum);
            status.Text = $"Training step {current:N0} of {total:N0} · {match.Value.Split("loss=")[1]}";
        }
    }
}
