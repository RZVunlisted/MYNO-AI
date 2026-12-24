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
    private readonly NumericUpDown steps = new() { Minimum = 1, Maximum = 1000000, Value = 1000, Dock = DockStyle.Fill };
    private readonly CheckBox resume = new() { Text = "Vorhandenen Checkpoint weitertrainieren", Checked = true, AutoSize = true };
    private readonly TextBox log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };
    private readonly Button start = new() { Text = "Training starten", AutoSize = true };
    private Process? process;
    private readonly string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MYNO");

    public ModelTrainingDialog()
    {
        Text = "MYNO AI · Modelltraining";
        Width = 660; Height = 510;
        StartPosition = FormStartPosition.CenterParent;
        var training = Path.Combine(root, "training");
        Directory.CreateDirectory(training);
        string interpreterFile = Path.Combine(training, "python-path.txt");
        if (File.Exists(interpreterFile)) python.Text = File.ReadAllText(interpreterFile).Trim();
        foreach (var file in new[] { "train.py", "general.jsonl", "code.jsonl" })
        {
            using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("NovaDesktop." + file)
                ?? throw new InvalidOperationException("Trainingsdatei fehlt.");
            using var target = File.Create(Path.Combine(training, file));
            resource.CopyTo(target);
        }
        string generalData = Path.Combine(training, "general.jsonl");
        string codeData = Path.Combine(training, "code.jsonl");
        data.Text = generalData;
        name.Items.AddRange(["1.9", "1.6"]);
        name.Text = "1.9";
        mode.Items.AddRange(["Normal", "Code"]);
        mode.SelectedIndex = 0;
        name.SelectedIndexChanged += (_, _) =>
        {
            bool code = name.Text.Trim() == "1.6";
            mode.SelectedIndex = code ? 1 : 0;
            if (data.Text == generalData || data.Text == codeData) data.Text = code ? codeData : generalData;
        };
        mode.SelectedIndexChanged += (_, _) =>
        {
            if (data.Text == generalData || data.Text == codeData)
                data.Text = mode.SelectedIndex == 1 ? codeData : generalData;
        };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 3, RowCount = 9 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 115));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 95));
        void Row(int index, string title, Control field, Control? extra = null)
        {
            layout.Controls.Add(new Label { Text = title, AutoSize = true, Anchor = AnchorStyles.Left }, 0, index);
            layout.Controls.Add(field, 1, index);
            if (extra != null) layout.Controls.Add(extra, 2, index);
        }
        Button Browse(TextBox target, string filter)
        {
            var button = new Button { Text = "Wählen …", Dock = DockStyle.Fill };
            button.Click += (_, _) => { using var dialog = new OpenFileDialog { Filter = filter }; if (dialog.ShowDialog(this) == DialogResult.OK) target.Text = dialog.FileName; };
            return button;
        }
        Row(0, "Python", python, Browse(python, "Python|python.exe|Programme|*.exe"));
        Row(1, "Trainingsdaten", data, Browse(data, "JSONL|*.jsonl|Alle Dateien|*.*"));
        Row(2, "Modellname", name);
        Row(3, "Modus", mode);
        Row(4, "Schritte", steps);
        layout.Controls.Add(resume, 1, 5);
        var note = new Label { Text = "Experimentell: der Chat nutzt gespeicherte Prompt/Antwort-Beispiele. Die trainierten Checkpoint-Gewichte erzeugen derzeit keine freien Antworten.", AutoSize = true, MaximumSize = new Size(600, 0), ForeColor = Color.DimGray };
        layout.Controls.Add(note, 0, 6); layout.SetColumnSpan(note, 3);
        layout.Controls.Add(start, 1, 7);
        layout.Controls.Add(log, 0, 8); layout.SetColumnSpan(log, 3);
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        for (int i = 1; i < 8; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(layout);
        start.Click += async (_, _) => await TrainAsync(training);
        FormClosing += (_, e) => { if (process is { HasExited: false }) { e.Cancel = true; MessageBox.Show(this, "Bitte warte, bis das Training beendet ist."); } };
    }

    private async Task TrainAsync(string training)
    {
        string entered = name.Text.Trim();
        bool preset = entered is "1.9" or "1.6";
        if (!preset && !Regex.IsMatch(entered, "^[A-Za-z0-9][A-Za-z0-9_-]{0,30}$"))
        { log.Text = "Bitte einen Namen mit Buchstaben, Zahlen, Bindestrich oder Unterstrich eingeben."; return; }
        if (!File.Exists(data.Text)) { log.Text = "Bitte eine JSONL-Datei auswählen."; return; }
        string id = preset ? entered : "custom-" + (mode.SelectedIndex == 1 ? "code-" : "normal-") + entered;
        string folder = Path.Combine(root, "models");
        Directory.CreateDirectory(folder);
        string output = Path.Combine(folder, id);
        bool exists = File.Exists(output + ".pt");
        if (File.Exists(output + ".json") && (!resume.Checked || !exists) &&
            MessageBox.Show(this, "Das vorhandene Modell überschreiben?", "MYNO AI", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        var info = new ProcessStartInfo { FileName = python.Text.Trim(), UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { Path.Combine(training, "train.py"), "--data", data.Text, "--output", output, "--steps", steps.Value.ToString() })
            info.ArgumentList.Add(arg);
        if (entered == "1.6" || (!preset && mode.SelectedIndex == 1))
            foreach (var arg in new[] { "--width", "96", "--heads", "4" }) info.ArgumentList.Add(arg);
        if (resume.Checked && exists) { info.ArgumentList.Add("--resume"); info.ArgumentList.Add(output + ".pt"); }
        start.Enabled = false; log.Text = "Training wird gestartet …\r\n";
        try
        {
            using var p = new Process { StartInfo = info }; process = p;
            p.OutputDataReceived += (_, e) => { if (e.Data != null) BeginInvoke(() => log.AppendText(e.Data + Environment.NewLine)); };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) BeginInvoke(() => log.AppendText(e.Data + Environment.NewLine)); };
            p.Start(); p.BeginOutputReadLine(); p.BeginErrorReadLine();
            await p.WaitForExitAsync();
            if (p.ExitCode == 0) File.WriteAllText(Path.Combine(training, "python-path.txt"), python.Text.Trim());
            log.AppendText(p.ExitCode == 0 ? "Training abgeschlossen. Modelle in MYNO neu laden.\r\n" : "Training fehlgeschlagen. Prüfe Python und PyTorch.\r\n");
        }
        catch (Exception ex) { log.AppendText(ex.Message + Environment.NewLine); }
        finally { process = null; start.Enabled = true; }
    }
}
