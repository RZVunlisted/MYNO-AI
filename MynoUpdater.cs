using System.Diagnostics;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;

namespace NovaDesktop;

internal static class MynoUpdater
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };
    private static readonly SemaphoreSlim Gate = new(1, 1);
    internal static string DataFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MYNO");
    internal static string OwnerMarker => Path.Combine(DataFolder, "owner-preview.flag");

    static MynoUpdater()
    {
        Http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("MYNOAI", "1.0"));
    }

    internal static async Task<(bool Restarting, string Version)> InstallLatestAsync(string repository, CancellationToken token)
    {
        if (!await Gate.WaitAsync(0, token)) throw new InvalidOperationException("Ein Update läuft bereits.");
        try
        {
            using var release = await Http.GetAsync($"https://api.github.com/repos/{repository}/releases/latest", token);
            release.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await release.Content.ReadAsStringAsync(token));
            var root = json.RootElement;
            var tag = root.GetProperty("tag_name").GetString() ?? "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest))
                throw new InvalidOperationException("Die Release-Version ist unbekannt.");
            var current = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);
            if ((latest.Major, latest.Minor, Math.Max(0, latest.Build)).CompareTo(
                (current.Major, current.Minor, Math.Max(0, current.Build))) <= 0)
                return (false, tag);
            var asset = root.GetProperty("assets").EnumerateArray().FirstOrDefault(a =>
                a.GetProperty("name").GetString() == "MYNOAI.exe");
            if (asset.ValueKind == JsonValueKind.Undefined)
                throw new InvalidOperationException("Das Release enthält keine MYNOAI.exe.");
            var url = asset.GetProperty("browser_download_url").GetString() ?? "";
            if (!url.StartsWith($"https://github.com/{repository}/releases/download/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Der Download-Link ist ungültig.");
            var executable = Environment.ProcessPath ?? throw new InvalidOperationException("App-Pfad fehlt.");
            var folder = Path.Combine(DataFolder, "updates", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            var downloaded = Path.Combine(folder, "MYNOAI.exe");
            using (var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token))
            {
                response.EnsureSuccessStatusCode();
                await using var output = File.Create(downloaded);
                await response.Content.CopyToAsync(output, token);
            }
            using (var file = File.OpenRead(downloaded))
                if (file.ReadByte() != 'M' || file.ReadByte() != 'Z')
                    throw new InvalidOperationException("Der Download ist keine Windows-App.");
            var helper = Path.Combine(folder, "apply-update.exe");
            File.Copy(executable, helper);
            var start = new ProcessStartInfo(helper) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var arg in new[] { "--apply-update", Environment.ProcessId.ToString(), executable, downloaded })
                start.ArgumentList.Add(arg);
            _ = Process.Start(start) ?? throw new InvalidOperationException("Update-Helfer konnte nicht gestartet werden.");
            return (true, tag);
        }
        finally { Gate.Release(); }
    }

    internal static void Apply(string[] args)
    {
        string? staged = null;
        try
        {
            if (args.Length != 4 || !int.TryParse(args[1], out var pid))
                throw new InvalidOperationException("Ungültiger Update-Aufruf.");
            var target = args[2];
            var source = args[3];
            try
            {
                using var parent = Process.GetProcessById(pid);
                if (!parent.WaitForExit(60000)) throw new IOException("MYNO wurde nicht rechtzeitig geschlossen.");
            }
            catch (ArgumentException) { }
            var backups = Path.Combine(DataFolder, "backups");
            Directory.CreateDirectory(backups);
            File.Copy(target, Path.Combine(backups, $"MYNOAI-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.exe"));
            staged = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.Copy(source, staged);
            File.Move(staged, target, true);
            staged = null;
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            if (staged is not null) { try { File.Delete(staged); } catch { } }
            MessageBox.Show("Das Update konnte nicht abgeschlossen werden.\n" + ex.Message,
                "MYNO AI Update", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            if (args.Length == 4 && File.Exists(args[2]))
                try { Process.Start(new ProcessStartInfo(args[2]) { UseShellExecute = true }); } catch { }
        }
    }
}
