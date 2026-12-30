using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace NovaDesktop;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args.Length > 0 && args[0] == "--apply-update")
        {
            MynoUpdater.Apply(args);
            return;
        }
        if (CompiledOwnerPreview)
        {
            Directory.CreateDirectory(MynoUpdater.DataFolder);
            if (!File.Exists(MynoUpdater.OwnerMarker)) File.WriteAllText(MynoUpdater.OwnerMarker, "enabled");
        }
        using var singleInstance = new Mutex(true, @"Local\Nova_EigeneKI_SingleInstance", out var isFirstInstance);
        if (!isFirstInstance)
        {
            MessageBox.Show(
                "MYNO AI ist bereits geöffnet. Verwende das vorhandene Fenster in der Taskleiste.",
                "MYNO AI läuft bereits",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }
        Application.Run(new NovaWindow());
    }

    internal static bool CompiledOwnerPreview => Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
        .Any(a => a.Key == "MynoOwnerPreview" && a.Value == "true");
}

internal sealed class NovaWindow : Form
{
    private const int NovaPort = 43167;
    private const string GitHubRepository = "RZVunlisted/MYNO-AI";
    private readonly WebView2 browser = new() { Dock = DockStyle.Fill };
    private readonly HttpClient ollamaHttp = new() { Timeout = TimeSpan.FromSeconds(2) };
    private static readonly HttpClient imageGeneratorHttp = new() { Timeout = TimeSpan.FromMinutes(8) };
    private static readonly HttpClient webSearchHttp = new() { Timeout = TimeSpan.FromSeconds(12) };
    private static readonly HttpClient timeHttp = new() { Timeout = TimeSpan.FromSeconds(5) };
    private static bool OwnerPreview => Program.CompiledOwnerPreview || File.Exists(MynoUpdater.OwnerMarker);
    private static string ModelFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MYNO", "models");
    private readonly CancellationTokenSource serverStop = new();
    private TcpListener? contentServer;
    private string workspaceRoot = string.Empty;
    private string workspaceConfigPath = string.Empty;
    private bool starting;

    public NovaWindow()
    {
        Text = "MYNO AI";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(720, 560);
        Size = new Size(1260, 850);
        BackColor = Color.FromArgb(12, 14, 18);
        using (var iconStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("NovaDesktop.nova.ico"))
            if (iconStream is not null) Icon = new Icon(iconStream);
        Controls.Add(browser);
        Shown += async (_, _) => await StartNovaAsync();
        FormClosed += (_, _) => { serverStop.Cancel(); contentServer?.Stop(); ollamaHttp.Dispose(); };
    }

    private async Task StartNovaAsync()
    {
        if (starting) return;
        starting = true;
        try
        {
            var appFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nova");
            var profileFolder = Path.Combine(appFolder, "WebView2");
            var htmlPath = Path.Combine(appFolder, "nova-chat.html");
            var helperPath = Path.Combine(appFolder, "supertonic-helper.js");
            var holidaySongPath = Path.Combine(appFolder, "cozy-winter-wonderland.mp3");
            var ttsAssetsFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MYNO", "supertonic-3");
            Directory.CreateDirectory(appFolder);
            workspaceConfigPath = Path.Combine(appFolder, "workspace.txt");
            workspaceRoot = ResolveInitialWorkspace();
            Directory.CreateDirectory(workspaceRoot);

            using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("NovaDesktop.nova-chat.html"))
            {
                if (resource is null) throw new InvalidOperationException("MYNO AI-Oberfläche fehlt in der App.");
                using var reader = new StreamReader(resource);
                var html = await reader.ReadToEndAsync();
                html = html.Replace("/*MYNO_OWNER_PREVIEW*/false", OwnerPreview ? "true" : "false");
                await File.WriteAllTextAsync(htmlPath, html, Encoding.UTF8);
            }

            using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("NovaDesktop.supertonic-helper.js"))
            {
                if (resource is null) throw new InvalidOperationException("MYNO AI-Sprachmodul fehlt in der App.");
                using var output = File.Create(helperPath);
                await resource.CopyToAsync(output);
            }

            using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("NovaDesktop.cozy-winter-wonderland.mp3"))
            {
                if (resource is null) throw new InvalidOperationException("MYNO AI-Weihnachtssong fehlt.");
                await using var output = File.Create(holidaySongPath);
                await resource.CopyToAsync(output);
            }

            StartLocalContentServer(htmlPath, helperPath, ttsAssetsFolder, holidaySongPath);

            var environment = await CoreWebView2Environment.CreateAsync(null, profileFolder);
            await browser.EnsureCoreWebView2Async(environment);
            browser.CoreWebView2.Settings.AreDevToolsEnabled = false;
            browser.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
            browser.CoreWebView2.PermissionRequested += (_, args) =>
            {
                if (args.PermissionKind == CoreWebView2PermissionKind.Microphone)
                {
                    var choice = MessageBox.Show(
                        this,
                        "MYNO AI möchte das Mikrofon für Spracheingabe und Sprachchat verwenden. Erlaube den Zugriff nur, wenn du ihn gerade nutzen möchtest.",
                        "Mikrofon für MYNO AI erlauben?",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question);
                    args.State = choice == DialogResult.Yes
                        ? CoreWebView2PermissionState.Allow
                        : CoreWebView2PermissionState.Deny;
                    args.SavesInProfile = choice == DialogResult.Yes;
                }
                else
                {
                    args.State = CoreWebView2PermissionState.Deny;
                }
            };
            browser.Source = new Uri($"http://127.0.0.1:{NovaPort}/nova-chat.html?v={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}");
        }
        catch (Exception ex)
        {
            var message = "MYNO AI konnte nicht gestartet werden.\n\n" + ex.Message;
            if (ex.Message.Contains("WebView2", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("runtime", StringComparison.OrdinalIgnoreCase))
                message += "\n\nMYNO AI benötigt die kostenlose Microsoft Edge WebView2 Runtime.";
            MessageBox.Show(this, message, "MYNO AI – Startproblem", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
        }
    }

    private async Task StartOllamaIfNeededAsync()
    {
        if (await OllamaIsReadyAsync()) return;
        var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Ollama", "ollama.exe");
        if (!File.Exists(exe)) return;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = "serve",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
        }
        catch { }
        for (var i = 0; i < 24; i++)
        {
            if (await OllamaIsReadyAsync()) return;
            await Task.Delay(500);
        }
    }

    private static async Task StartComfyIfInstalledAsync()
    {
        try
        {
            using (var probe = new TcpClient())
            using (var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(500)))
            {
                try { await probe.ConnectAsync(IPAddress.Loopback, 8188, timeout.Token); return; }
                catch (Exception ex) when (ex is SocketException or OperationCanceledException) { }
            }
            var comfyRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MYNO", "ComfyUI", "ComfyUI_windows_portable");
            var pythonPath = Path.Combine(comfyRoot, "python_embeded", "python.exe");
            var mainPath = Path.Combine(comfyRoot, "ComfyUI", "main.py");
            if (!File.Exists(pythonPath) || !File.Exists(mainPath)) return;

            var startInfo = new ProcessStartInfo
            {
                FileName = pythonPath,
                WorkingDirectory = comfyRoot,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            startInfo.ArgumentList.Add("-s");
            startInfo.ArgumentList.Add(mainPath);
            startInfo.ArgumentList.Add("--windows-standalone-build");
            startInfo.ArgumentList.Add("--listen");
            startInfo.ArgumentList.Add("127.0.0.1");
            startInfo.ArgumentList.Add("--port");
            startInfo.ArgumentList.Add("8188");
            Process.Start(startInfo);
        }
        catch { }
    }

    private async Task<bool> OllamaIsReadyAsync()
    {
        try
        {
            using var response = await ollamaHttp.GetAsync("http://127.0.0.1:11434/api/tags");
            return response.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    private void StartLocalContentServer(string htmlPath, string helperPath, string ttsAssetsFolder, string holidaySongPath)
    {
        contentServer = new TcpListener(IPAddress.Loopback, NovaPort);
        try
        {
            contentServer.Start();
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
        {
            throw new InvalidOperationException(
                "Der App-Port ist bereits belegt. MYNO AI ist vermutlich noch in einem anderen Fenster geöffnet. Schließe die andere Instanz und starte erneut.",
                ex);
        }
        _ = Task.Run(() => ServeContentAsync(htmlPath, helperPath, ttsAssetsFolder, holidaySongPath, serverStop.Token));
    }

    private async Task ServeContentAsync(string htmlPath, string helperPath, string ttsAssetsFolder, string holidaySongPath, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested && contentServer is not null)
            {
                var client = await contentServer.AcceptTcpClientAsync(token);
                _ = Task.Run(() => HandleRequestAsync(client, htmlPath, helperPath, ttsAssetsFolder, holidaySongPath, token), token);
            }
        }
        catch (OperationCanceledException) { }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
    }

    private async Task HandleRequestAsync(TcpClient client, string htmlPath, string helperPath, string ttsAssetsFolder, string holidaySongPath, CancellationToken token)
    {
        using (client)
        {
            var stream = client.GetStream();
            try
            {
                var headerBytes = new List<byte>(2048);
                var oneByte = new byte[1];
                while (headerBytes.Count < 32 * 1024)
                {
                    await stream.ReadExactlyAsync(oneByte, token);
                    headerBytes.Add(oneByte[0]);
                    var count = headerBytes.Count;
                    if (count >= 4 && headerBytes[count - 4] == 13 && headerBytes[count - 3] == 10 && headerBytes[count - 2] == 13 && headerBytes[count - 1] == 10) break;
                }
                var headerLines = Encoding.ASCII.GetString(headerBytes.ToArray()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                var requestLine = headerLines.FirstOrDefault() ?? string.Empty;
                var contentLength = 0;
                foreach (var headerLine in headerLines.Skip(1))
                {
                    if (headerLine.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                        int.TryParse(headerLine[15..].Trim(), out contentLength);
                }
                var parts = requestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2)
                {
                    var notFound = Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(notFound, token);
                    return;
                }
                var requestTarget = parts[1];
                var requestPath = Uri.UnescapeDataString(requestTarget.Split('?')[0]);
                var method = parts[0];
                if (requestPath == "/ollama/start" && method == "POST")
                {
                    try
                    {
                        await StartOllamaIfNeededAsync();
                        await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8",
                            Encoding.UTF8.GetBytes("{\"started\":true}"), token);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or TaskCanceledException)
                    {
                        await WriteHttpResponseAsync(stream, 503, "application/json; charset=utf-8",
                            JsonSerializer.SerializeToUtf8Bytes(new { error = ex.Message }), token);
                    }
                    return;
                }
                if (requestPath == "/models/local/status" && method == "GET")
                {
                    var names = OwnerPreview && Directory.Exists(ModelFolder)
                        ? Directory.GetFiles(ModelFolder, "*.json").Select(Path.GetFileNameWithoutExtension)
                            .Where(id => id is "1.9" or "1.6" || (id != null && id.StartsWith("custom-"))).ToArray()
                        : [];
                    await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(names), token);
                    return;
                }
                if (requestPath == "/dev/mode/on" && method == "POST")
                {
                    Directory.CreateDirectory(MynoUpdater.DataFolder);
                    if (!File.Exists(MynoUpdater.OwnerMarker)) File.WriteAllText(MynoUpdater.OwnerMarker, "enabled");
                    await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8",
                        Encoding.UTF8.GetBytes("{\"enabled\":true}"), token);
                    return;
                }
                if (requestPath == "/dev/mode/off" && method == "POST")
                {
                    if (!Program.CompiledOwnerPreview && File.Exists(MynoUpdater.OwnerMarker)) File.Delete(MynoUpdater.OwnerMarker);
                    await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8",
                        JsonSerializer.SerializeToUtf8Bytes(new { enabled = Program.CompiledOwnerPreview }), token);
                    return;
                }
                if (requestPath == "/dev/colab/open" && method == "POST" && OwnerPreview)
                {
                    const string notebook = "https://colab.research.google.com/github/RZVunlisted/MYNO-AI/blob/main/colab/MYNO-Colab-Server.ipynb";
                    Process.Start(new ProcessStartInfo(notebook) { UseShellExecute = true });
                    await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8",
                        Encoding.UTF8.GetBytes("{\"opened\":true}"), token);
                    return;
                }
                if (requestPath == "/models/local/chat" && method == "POST")
                {
                    if (!OwnerPreview || contentLength is < 1 or > 32768)
                    {
                        await WriteHttpResponseAsync(stream, 400, "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"error\":\"Invalid model request.\"}"), token);
                        return;
                    }
                    var body = new byte[contentLength];
                    await stream.ReadExactlyAsync(body, token);
                    using var request = JsonDocument.Parse(body);
                    var id = request.RootElement.GetProperty("model").GetString();
                    if (id is not ("1.9" or "1.6") &&
                        !(id != null && System.Text.RegularExpressions.Regex.IsMatch(id, "^custom-(normal|code)-[A-Za-z0-9][A-Za-z0-9_-]{0,30}$")))
                        throw new ArgumentException("Unknown MYNO model.");
                    var path = Path.Combine(ModelFolder, id + ".json");
                    if (!File.Exists(path)) throw new FileNotFoundException("MYNO model not found.");
                    var prompt = request.RootElement.GetProperty("prompt").GetString() ?? "";
                    bool normalMode = id == "1.9" || id!.StartsWith("custom-normal-");
                    var answer = MynoExampleResponder.Find(path, prompt, normalMode);
                    await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8",
                        JsonSerializer.SerializeToUtf8Bytes(new { text = answer, needsBase = answer is null }), token);
                    return;
                }
                if (requestPath == "/models/train-dialog" && method == "POST" && OwnerPreview)
                {
                    var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    void OpenTrainer()
                    {
                        try { using var dialog = new ModelTrainingDialog(); dialog.ShowDialog(this); completion.TrySetResult(true); }
                        catch (Exception ex) { completion.TrySetException(ex); }
                    }
                    if (InvokeRequired) BeginInvoke((Action)OpenTrainer); else OpenTrainer();
                    await completion.Task;
                    await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"closed\":true}"), token);
                    return;
                }
                if (requestPath == "/time/now" && method == "GET")
                {
                    try
                    {
                        using var request = new HttpRequestMessage(HttpMethod.Head, "https://www.google.com/?time=" + Guid.NewGuid().ToString("N"));
                        request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true, NoStore = true };
                        using var response = await timeHttp.SendAsync(request, token);
                        response.EnsureSuccessStatusCode();
                        if (response.Headers.Date is not DateTimeOffset serverTime || response.Headers.Age is { TotalSeconds: > 0 })
                            throw new HttpRequestException("Keine frische Serverzeit verfügbar.");
                        await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(new { utc = serverTime.ToUniversalTime().ToString("O") }), token);
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
                    {
                        await WriteHttpResponseAsync(stream, 503, "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"error\":\"Internetzeit nicht verfügbar.\"}"), token);
                    }
                    return;
                }
                if (requestPath == "/websearch" && method == "GET")
                {
                    var rawQuery = requestTarget.Contains('?') ? requestTarget[(requestTarget.IndexOf('?') + 1)..] : string.Empty;
                    var encodedQuery = rawQuery.Split('&', StringSplitOptions.RemoveEmptyEntries)
                        .FirstOrDefault(x => x.StartsWith("q=", StringComparison.OrdinalIgnoreCase))?[2..] ?? string.Empty;
                    var searchQuery = Uri.UnescapeDataString(encodedQuery.Replace('+', ' ')).Trim();
                    if (searchQuery.Length is < 2 or > 240)
                    {
                        await WriteHttpResponseAsync(stream, 400, "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"error\":\"Ungültige Suchanfrage.\"}"), token);
                        return;
                    }
                    try
                    {
                        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.mwmbl.org/api/v2/search/?q=" + Uri.EscapeDataString(searchQuery));
                        request.Headers.UserAgent.ParseAdd("MYNOAI/1.0");
                        using var response = await webSearchHttp.SendAsync(request, token);
                        response.EnsureSuccessStatusCode();
                        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
                        var results = json.RootElement.GetProperty("results").EnumerateArray().Take(5).Select(item => new
                        {
                            title = item.TryGetProperty("title", out var title) ? title.GetString() ?? "Suchergebnis" : "Suchergebnis",
                            url = item.TryGetProperty("url", out var url) ? url.GetString() ?? string.Empty : string.Empty,
                            content = item.TryGetProperty("content", out var content) ? (content.GetString() ?? string.Empty) : string.Empty
                        }).Where(item => Uri.TryCreate(item.url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)).ToArray();
                        await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(results), token);
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
                    {
                        await WriteHttpResponseAsync(stream, 503, "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"error\":\"Websuche ist gerade nicht erreichbar.\"}"), token);
                    }
                    return;
                }
                if (requestPath == "/updates/check" && method == "GET")
                {
                    var currentVersion = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
                    var releaseUrl = $"https://github.com/{GitHubRepository}/releases";
                    var payload = JsonSerializer.SerializeToUtf8Bytes(new { currentVersion, latestVersion = (string?)null, updateAvailable = true, releaseName = "MYNO releases", releaseNotes = "Privates Repository: Melde dich bei GitHub an, um Updates anzusehen und herunterzuladen.", releaseUrl });
                    await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8", payload, token);
                    return;
                }
                if (requestPath == "/updates/install" && method == "POST")
                {
                    try
                    {
                        var result = await MynoUpdater.InstallLatestAsync(GitHubRepository, token);
                        await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8",
                            JsonSerializer.SerializeToUtf8Bytes(new { restarting = result.Restarting, version = result.Version }), token);
                        if (result.Restarting) BeginInvoke((Action)Close);
                    }
                    catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or JsonException or System.ComponentModel.Win32Exception or TaskCanceledException)
                    {
                        await WriteHttpResponseAsync(stream, 503, "application/json; charset=utf-8",
                            JsonSerializer.SerializeToUtf8Bytes(new { error = ex.Message }), token);
                    }
                    return;
                }
                if (requestPath == "/workspace/status" && method == "GET")
                {
                    await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(new { path = workspaceRoot }), token);
                    return;
                }
                if (requestPath == "/workspace/select" && method == "POST")
                {
                    var selected = await SelectWorkspaceAsync();
                    if (selected is not null)
                    {
                        if (!IsSafeWorkspaceRoot(selected)) throw new InvalidOperationException("Wähle bitte einen normalen Projektordner innerhalb deines Benutzerordners. Laufwerks-, Windows-, Programm- und MYNO-App-Ordner sind gesperrt.");
                        workspaceRoot = Path.GetFullPath(selected);
                        Directory.CreateDirectory(workspaceRoot);
                        await File.WriteAllTextAsync(workspaceConfigPath, workspaceRoot, Encoding.UTF8, token);
                    }
                    await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(new { path = workspaceRoot, cancelled = selected is null }), token);
                    return;
                }
                if (requestPath == "/workspace/list" && method == "GET")
                {
                    var listing = ListWorkspaceFiles();
                    await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(new { path = workspaceRoot, files = listing }), token);
                    return;
                }
                if (requestPath == "/workspace/read" && method == "GET")
                {
                    var relativePath = ReadQueryParameter(requestTarget, "path");
                    var workspaceFilePath = ResolveWorkspaceFilePath(relativePath);
                    var info = new FileInfo(workspaceFilePath);
                    if (!info.Exists) throw new FileNotFoundException("Die angeforderte Projektdatei wurde nicht gefunden.");
                    if (info.Length > 1024 * 1024) throw new InvalidOperationException("Dateien über 1 MB werden nicht in den Chat geladen.");
                    var content = await File.ReadAllTextAsync(workspaceFilePath, Encoding.UTF8, token);
                    await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(new { path = relativePath, content }), token);
                    return;
                }
                if (requestPath == "/artifacts/save-html" && method == "POST")
                {
                    var originHeader = headerLines.FirstOrDefault(h => h.StartsWith("Origin:", StringComparison.OrdinalIgnoreCase));
                    if (originHeader is null || !string.Equals(originHeader[7..].Trim(), $"http://127.0.0.1:{NovaPort}", StringComparison.OrdinalIgnoreCase))
                    {
                        await WriteHttpResponseAsync(stream, 403, "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"error\":\"Ungültiger Ursprung.\"}"), token);
                        return;
                    }
                    if (contentLength < 1 || contentLength > 2 * 1024 * 1024)
                    {
                        await WriteHttpResponseAsync(stream, 413, "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"error\":\"HTML-Datei ist zu groß.\"}"), token);
                        return;
                    }
                    var body = new byte[contentLength];
                    await stream.ReadExactlyAsync(body, token);
                    using var document = JsonDocument.Parse(body);
                    var content = document.RootElement.GetProperty("content").GetString() ?? string.Empty;
                    var suggestedName = document.RootElement.GetProperty("filename").GetString() ?? "MYNO-App";
                    if (string.IsNullOrWhiteSpace(content))
                        throw new ArgumentException("Die HTML-Datei ist leer.");
                    var safeName = new string(suggestedName.Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_').Take(80).ToArray());
                    var destination = await SelectHtmlDestinationAsync((safeName.Length == 0 ? "MYNO-App" : safeName) + ".html");
                    if (destination is not null)
                        await File.WriteAllTextAsync(destination, content, new UTF8Encoding(false), token);
                    await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8",
                        JsonSerializer.SerializeToUtf8Bytes(new { saved = destination is not null }), token);
                    return;
                }
                if (requestPath == "/workspace/write" && method == "POST")
                {
                    if (contentLength < 1 || contentLength > 2 * 1024 * 1024)
                    {
                        await WriteHttpResponseAsync(stream, 413, "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"error\":\"Projektänderung ist zu groß.\"}"), token);
                        return;
                    }
                    var body = new byte[contentLength];
                    await stream.ReadExactlyAsync(body, token);
                    var files = ParseWorkspaceWrites(body);
                    var changes = files.Select(file => new WorkspaceWrite(file.Path, ResolveWorkspaceFilePath(file.Path), file.Content)).ToArray();
                    if (!await ConfirmWorkspaceWritesAsync(changes))
                    {
                        await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(new { approved = false, message = "Der Nutzer hat die Dateiänderungen abgelehnt." }), token);
                        return;
                    }
                    foreach (var changedFile in changes)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(changedFile.FullPath)!);
                        await File.WriteAllTextAsync(changedFile.FullPath, changedFile.Content, new UTF8Encoding(false), token);
                    }
                    await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(new { approved = true, files = changes.Select(x => x.RelativePath).ToArray() }), token);
                    return;
                }
                if (requestPath == "/workspace/build" && method == "POST")
                {
                    if (contentLength < 1 || contentLength > 16 * 1024)
                    {
                        await WriteHttpResponseAsync(stream, 413, "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"error\":\"Ungültige Build-Anfrage.\"}"), token);
                        return;
                    }
                    var body = new byte[contentLength];
                    await stream.ReadExactlyAsync(body, token);
                    using var document = JsonDocument.Parse(body);
                    var relativePath = document.RootElement.TryGetProperty("path", out var pathElement) ? pathElement.GetString() ?? string.Empty : string.Empty;
                    var projectFile = ResolveWorkspaceFilePath(relativePath);
                    if (!File.Exists(projectFile) || !new[] { ".sln", ".slnx", ".csproj" }.Contains(Path.GetExtension(projectFile), StringComparer.OrdinalIgnoreCase))
                        throw new InvalidOperationException("MYNO kann hier nur ein .sln-, .slnx- oder .csproj-Projekt bauen.");
                    if (!await ConfirmProjectBuildAsync(relativePath))
                    {
                        await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(new { approved = false, message = "Der Build wurde abgelehnt." }), token);
                        return;
                    }
                    var buildResult = await BuildDotnetProjectAsync(projectFile, token);
                    await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(buildResult), token);
                    return;
                }
                if (requestPath == "/imagegen/status" && method == "GET")
                {
                    try
                    {
                        using var modelResponse = await imageGeneratorHttp.GetAsync("http://127.0.0.1:8188/object_info/CheckpointLoaderSimple", token);
                        modelResponse.EnsureSuccessStatusCode();
                        using var json = JsonDocument.Parse(await modelResponse.Content.ReadAsStringAsync(token));
                        var checkpoints = new List<string>();
                        if (json.RootElement.TryGetProperty("CheckpointLoaderSimple", out var loader)
                            && loader.TryGetProperty("input", out var input)
                            && input.TryGetProperty("required", out var required)
                            && required.TryGetProperty("ckpt_name", out var ckpt)
                            && ckpt.ValueKind == JsonValueKind.Array
                            && ckpt[0].ValueKind == JsonValueKind.Array)
                            checkpoints.AddRange(ckpt[0].EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Where(x => !string.IsNullOrWhiteSpace(x)));
                        await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(checkpoints), token);
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
                    {
                        var payload = Encoding.UTF8.GetBytes("{\"error\":\"ComfyUI ist lokal nicht erreichbar.\"}");
                        await WriteHttpResponseAsync(stream, 503, "application/json; charset=utf-8", payload, token);
                    }
                    return;
                }
                if (method == "POST" && (requestPath is "/imagegen/txt2img" or "/imagegen/img2img"))
                {
                    if (contentLength < 1 || contentLength > 16 * 1024 * 1024)
                    {
                        await WriteHttpResponseAsync(stream, 413, "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"error\":\"Bildanfrage ist zu groß.\"}"), token);
                        return;
                    }
                    var body = new byte[contentLength];
                    await stream.ReadExactlyAsync(body, token);
                    try
                    {
                        var responseJson = await GenerateComfyImageAsync(body, requestPath.EndsWith("img2img", StringComparison.Ordinal), token);
                        await WriteHttpResponseAsync(stream, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(responseJson), token);
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException or KeyNotFoundException)
                    {
                        var safeMessage = JsonSerializer.Serialize(ex.Message);
                        var payload = Encoding.UTF8.GetBytes("{\"error\":" + safeMessage + "}");
                        await WriteHttpResponseAsync(stream, 502, "application/json; charset=utf-8", payload, token);
                    }
                    return;
                }
                if (method != "GET")
                {
                    var notFound = Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(notFound, token);
                    return;
                }
                var filePath = requestPath is "/" or "/nova-chat.html" ? htmlPath
                    : requestPath == "/supertonic-helper.js" ? helperPath
                    : requestPath == "/cozy-winter-wonderland.mp3" ? holidaySongPath
                    : null;
                if (filePath is null && requestPath.StartsWith("/supertonic/", StringComparison.Ordinal))
                {
                    var root = Path.GetFullPath(ttsAssetsFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    var relative = requestPath["/supertonic/".Length..].Replace('/', Path.DirectorySeparatorChar);
                    var candidate = Path.GetFullPath(Path.Combine(root, relative));
                    if (candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase)) filePath = candidate;
                }
                if (filePath is null || !File.Exists(filePath))
                {
                    var notFound = Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(notFound, token);
                    return;
                }
                var ext = Path.GetExtension(filePath).ToLowerInvariant();
                var contentType = ext switch
                {
                    ".html" => "text/html; charset=utf-8",
                    ".js" => "text/javascript; charset=utf-8",
                    ".json" => "application/json; charset=utf-8",
                    ".mp3" => "audio/mpeg",
                    ".onnx" => "application/octet-stream",
                    _ => "application/octet-stream"
                };
                var length = new FileInfo(filePath).Length;
                var header = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: {contentType}\r\nContent-Length: {length}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(header, token);
                await using var file = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 128, useAsync: true);
                await file.CopyToAsync(stream, 1024 * 128, token);
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex) when (ex is InvalidOperationException or FileNotFoundException or UnauthorizedAccessException or ArgumentException or JsonException or Win32Exception)
            {
                try { await WriteHttpResponseAsync(stream, ex is FileNotFoundException ? 404 : 400, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(new { error = ex.Message }), token); }
                catch { }
            }
            catch (Exception)
            {
                try { await WriteHttpResponseAsync(stream, 500, "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"error\":\"Die lokale MYNO-Aktion ist fehlgeschlagen.\"}"), token); }
                catch { }
            }
        }
    }


    private string ResolveInitialWorkspace()
    {
        try
        {
            if (File.Exists(workspaceConfigPath))
            {
                var saved = File.ReadAllText(workspaceConfigPath, Encoding.UTF8).Trim();
                if (Directory.Exists(saved) && IsSafeWorkspaceRoot(saved)) return Path.GetFullPath(saved);
            }
        }
        catch { }
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var baseFolder = Path.Combine(desktop, "eigne ki");
        return Path.GetFullPath(Path.Combine(baseFolder, "MYNO-Test"));
    }

    private static bool IsSafeWorkspaceRoot(string path)
    {
        string full;
        try { full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar); }
        catch { return false; }
        var driveRoot = Path.GetPathRoot(full)?.TrimEnd(Path.DirectorySeparatorChar) ?? string.Empty;
        if (full.Equals(driveRoot, StringComparison.OrdinalIgnoreCase)) return false;
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd(Path.DirectorySeparatorChar);
        if (full.Equals(profile, StringComparison.OrdinalIgnoreCase)) return false;
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd(Path.DirectorySeparatorChar);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles).TrimEnd(Path.DirectorySeparatorChar);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86).TrimEnd(Path.DirectorySeparatorChar);
        if (IsSameOrWithin(full, windows) || IsSameOrWithin(full, programFiles) || IsSameOrWithin(full, programFilesX86)) return false;
        if (IsSameOrWithin(windows, full) || IsSameOrWithin(programFiles, full) || IsSameOrWithin(programFilesX86, full) || IsSameOrWithin(profile, full)) return false;
        var appDirectory = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar);
        if (IsSameOrWithin(appDirectory, full)) return false;
        return true;
    }

    private static bool IsSameOrWithin(string path, string root)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(root)) return false;
        return path.Equals(root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static string ReadQueryParameter(string requestTarget, string name)
    {
        var question = requestTarget.IndexOf('?');
        if (question < 0) return string.Empty;
        foreach (var item in requestTarget[(question + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = item.Split('=', 2);
            if (parts.Length == 2 && Uri.UnescapeDataString(parts[0]).Equals(name, StringComparison.OrdinalIgnoreCase))
                return Uri.UnescapeDataString(parts[1].Replace('+', ' '));
        }
        return string.Empty;
    }

    private string[] ListWorkspaceFiles()
    {
        var files = new List<string>(200);
        var root = Path.GetFullPath(workspaceRoot);
        void Visit(string directory, int depth)
        {
            if (depth > 5 || files.Count >= 200) return;
            foreach (var child in Directory.EnumerateDirectories(directory))
            {
                if (files.Count >= 200) return;
                var info = new DirectoryInfo(child);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Name.StartsWith('.') ||
                    new[] { "bin", "obj", "node_modules", ".git", ".venv", "venv", "dist", "target" }.Contains(info.Name, StringComparer.OrdinalIgnoreCase)) continue;
                Visit(child, depth + 1);
            }
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                if (files.Count >= 200) return;
                var info = new FileInfo(file);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || !IsSafeProjectFile(info.Name)) continue;
                files.Add(Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/'));
            }
        }
        Visit(root, 0);
        return files.ToArray();
    }

    private string ResolveWorkspaceFilePath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) throw new InvalidOperationException("Gib einen relativen Projektpfad an.");
        var normalized = relativePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar).Trim();
        if (Path.IsPathRooted(normalized)) throw new InvalidOperationException("Absolute Pfade sind nicht erlaubt.");
        var segments = normalized.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(x => x is "." or ".." || x.StartsWith('.')))
            throw new InvalidOperationException("Versteckte Pfade und Pfade außerhalb des MYNO-Testordners sind gesperrt.");
        if (segments.Any(x => new[] { "bin", "obj", "node_modules", ".git", ".venv", "venv", "dist", "target" }.Contains(x, StringComparer.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Dieser generierte oder interne Ordner ist für MYNO-Dateiaktionen gesperrt.");
        if (!IsSafeProjectFile(segments[^1])) throw new InvalidOperationException("Dieser Dateityp ist im Projektmodus nicht freigegeben.");
        var root = Path.GetFullPath(workspaceRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, normalized));
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Der Pfad liegt außerhalb des ausgewählten Projektordners.");
        var current = root.TrimEnd(Path.DirectorySeparatorChar);
        foreach (var segment in segments)
        {
            current = Path.Combine(current, segment);
            if ((Directory.Exists(current) || File.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("MYNO darf keine Verknüpfungen oder Junctions verfolgen.");
        }
        return full;
    }

    private static bool IsSafeProjectFile(string fileName)
    {
        if (fileName.StartsWith('.') || fileName.Contains("password", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("secret", StringComparison.OrdinalIgnoreCase) || fileName.Contains("credential", StringComparison.OrdinalIgnoreCase) ||
            fileName.Contains("token", StringComparison.OrdinalIgnoreCase) || fileName.Equals("id_rsa", StringComparison.OrdinalIgnoreCase)) return false;
        var extension = Path.GetExtension(fileName);
        return new[] { ".html", ".htm", ".css", ".js", ".mjs", ".json", ".md", ".txt", ".cs", ".csproj", ".sln", ".slnx", ".xml", ".yml", ".yaml", ".py", ".ts", ".tsx", ".jsx", ".java", ".kt", ".swift", ".toml", ".ini", ".config", ".resx", ".xaml", ".razor", ".vue", ".sql", ".sh", ".ps1", ".svelte" }.Contains(extension, StringComparer.OrdinalIgnoreCase);
    }

    private static List<WorkspaceWrite> ParseWorkspaceWrites(byte[] body)
    {
        using var document = JsonDocument.Parse(body);
        if (!document.RootElement.TryGetProperty("files", out var array) || array.ValueKind != JsonValueKind.Array || array.GetArrayLength() is < 1 or > 12)
            throw new InvalidOperationException("MYNO kann pro Freigabe 1 bis 12 Projektdateien ändern.");
        var files = new List<WorkspaceWrite>();
        var totalBytes = 0;
        foreach (var entry in array.EnumerateArray())
        {
            var path = entry.TryGetProperty("path", out var pathElement) ? pathElement.GetString() ?? string.Empty : string.Empty;
            var content = entry.TryGetProperty("content", out var contentElement) ? contentElement.GetString() ?? string.Empty : string.Empty;
            if (path.Length > 180) throw new InvalidOperationException("Ein Projektpfad ist zu lang.");
            totalBytes += Encoding.UTF8.GetByteCount(content);
            files.Add(new WorkspaceWrite(path, string.Empty, content));
        }
        if (totalBytes > 2 * 1024 * 1024) throw new InvalidOperationException("Die Projektänderung überschreitet 2 MB.");
        if (files.Select(x => x.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Count)
            throw new InvalidOperationException("Dieselbe Datei wurde mehrfach in einer Änderung angegeben.");
        return files;
    }

    private Task<string?> SelectHtmlDestinationAsync(string filename)
    {
        var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        void ShowDialog()
        {
            try
            {
                using var dialog = new SaveFileDialog
                {
                    Title = "MYNO – HTML-Datei speichern",
                    FileName = filename,
                    Filter = "HTML-Datei (*.html)|*.html",
                    DefaultExt = "html",
                    AddExtension = true,
                    OverwritePrompt = true
                };
                completion.TrySetResult(dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null);
            }
            catch (Exception ex) { completion.TrySetException(ex); }
        }
        if (InvokeRequired) BeginInvoke((Action)ShowDialog); else ShowDialog();
        return completion.Task;
    }

    private Task<string?> SelectWorkspaceAsync()
    {
        var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        void ShowDialog()
        {
            try
            {
                using var dialog = new FolderBrowserDialog { Description = "Wähle MYNOs Projektordner. MYNO kann nur innerhalb dieses Ordners arbeiten.", SelectedPath = workspaceRoot, ShowNewFolderButton = true };
                completion.TrySetResult(dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedPath : null);
            }
            catch (Exception ex) { completion.TrySetException(ex); }
        }
        if (InvokeRequired) BeginInvoke((Action)ShowDialog); else ShowDialog();
        return completion.Task;
    }

    private Task<bool> ConfirmWorkspaceWritesAsync(WorkspaceWrite[] files)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void ShowDialog()
        {
            var lines = files.Take(8).Select(file => $"{file.RelativePath} {(File.Exists(file.FullPath) ? "(überschreiben)" : "(neu)")}").ToList();
            if (files.Length > lines.Count) lines.Add($"… und {files.Length - lines.Count} weitere Datei(en)");
            var message = "MYNO möchte diese Dateien im freigegebenen Projektordner ändern:\n\n" + string.Join("\n", lines) + "\n\nNur fortfahren, wenn du diese Projektänderung angefordert hast.";
            completion.TrySetResult(MessageBox.Show(this, message, "MYNO – Projektdateien freigeben?", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes);
        }
        if (InvokeRequired) BeginInvoke((Action)ShowDialog); else ShowDialog();
        return completion.Task;
    }

    private Task<bool> ConfirmProjectBuildAsync(string relativePath)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void ShowDialog()
        {
            var message = $"MYNO möchte '{relativePath}' mit dotnet build erstellen.\n\nDer Build kann im Projekt definierte Build-Schritte ausführen. Möchtest du fortfahren?";
            completion.TrySetResult(MessageBox.Show(this, message, "MYNO – Projekt bauen?", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes);
        }
        if (InvokeRequired) BeginInvoke((Action)ShowDialog); else ShowDialog();
        return completion.Task;
    }

    private static async Task<object> BuildDotnetProjectAsync(string projectFile, CancellationToken appToken)
    {
        var startInfo = new ProcessStartInfo { FileName = "dotnet", WorkingDirectory = Path.GetDirectoryName(projectFile)!, UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardOutput = true, RedirectStandardError = true };
        startInfo.ArgumentList.Add("build");
        startInfo.ArgumentList.Add(projectFile);
        startInfo.ArgumentList.Add("--nologo");
        using var process = new Process { StartInfo = startInfo };
        if (!process.Start()) throw new InvalidOperationException("dotnet build konnte nicht gestartet werden.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(appToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            return new { success = false, timedOut = !appToken.IsCancellationRequested, output = "Build nach spätestens 3 Minuten beendet." };
        }
        var output = (await stdout) + Environment.NewLine + (await stderr);
        return new { success = process.ExitCode == 0, exitCode = process.ExitCode, output = output.Length > 14000 ? output[^14000..] : output };
    }

    private sealed record WorkspaceWrite(string Path, string FullPath, string Content)
    {
        public string RelativePath => Path;
    }

    private static async Task WriteHttpResponseAsync(NetworkStream stream, int statusCode, string contentType, byte[] payload, CancellationToken token)
    {
        var reason = statusCode switch
        {
            200 => "OK",
            413 => "Payload Too Large",
            502 => "Bad Gateway",
            503 => "Service Unavailable",
            _ => "Error"
        };
        var header = Encoding.ASCII.GetBytes($"HTTP/1.1 {statusCode} {reason}\r\nContent-Type: {contentType}\r\nContent-Length: {payload.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(header, token);
        await stream.WriteAsync(payload, token);
    }

    private static async Task<string> GenerateComfyImageAsync(byte[] requestBody, bool imageToImage, CancellationToken token)
    {
        using var request = JsonDocument.Parse(requestBody);
        var root = request.RootElement;
        var model = root.TryGetProperty("ckpt_name", out var modelProperty) ? modelProperty.GetString() : null;
        if (string.IsNullOrWhiteSpace(model)) throw new InvalidOperationException("Bitte installiere ein Modell in ComfyUI und wähle es im Bildstudio aus.");
        var text = root.TryGetProperty("prompt", out var promptProperty) ? promptProperty.GetString() : null;
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("Bitte gib zuerst eine Bildbeschreibung ein.");

        string? uploadedImage = null;
        if (imageToImage)
        {
            if (!root.TryGetProperty("init_images", out var imageArray) || imageArray.GetArrayLength() == 0)
                throw new InvalidOperationException("Bitte wähle ein Bild als Vorlage aus.");
            var imageBytes = Convert.FromBase64String(imageArray[0].GetString() ?? string.Empty);
            using var multipart = new MultipartFormDataContent();
            using var imageContent = new ByteArrayContent(imageBytes);
            imageContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
            multipart.Add(imageContent, "image", "myno-input.jpg");
            using var uploadResponse = await imageGeneratorHttp.PostAsync("http://127.0.0.1:8188/upload/image", multipart, token);
            var uploadJson = await uploadResponse.Content.ReadAsStringAsync(token);
            uploadResponse.EnsureSuccessStatusCode();
            using var uploadDoc = JsonDocument.Parse(uploadJson);
            uploadedImage = uploadDoc.RootElement.GetProperty("name").GetString();
            if (string.IsNullOrWhiteSpace(uploadedImage)) throw new InvalidOperationException("ComfyUI konnte das Vorlagenbild nicht laden.");
        }

        var width = ReadInt(root, "width", 512);
        var height = ReadInt(root, "height", 512);
        var steps = ReadInt(root, "steps", 24);
        var strength = root.TryGetProperty("denoising_strength", out var denoise) && denoise.TryGetDouble(out var strengthValue) ? strengthValue : 1.0;
        var workflow = new Dictionary<string, object>
        {
            ["1"] = new { class_type = "CheckpointLoaderSimple", inputs = new { ckpt_name = model } },
            ["2"] = new { class_type = "CLIPTextEncode", inputs = new { text, clip = new object[] { "1", 1 } } },
            ["3"] = new { class_type = "CLIPTextEncode", inputs = new { text = ReadString(root, "negative_prompt"), clip = new object[] { "1", 1 } } },
            ["6"] = new { class_type = "KSampler", inputs = new { seed = Random.Shared.NextInt64(0, long.MaxValue), steps, cfg = 1.5, sampler_name = "lcm", scheduler = "normal", denoise = imageToImage ? strength : 1.0, model = new object[] { "1", 0 }, positive = new object[] { "2", 0 }, negative = new object[] { "3", 0 }, latent_image = new object[] { imageToImage ? "5" : "4", 0 } } },
            ["7"] = new { class_type = "VAEDecode", inputs = new { samples = new object[] { "6", 0 }, vae = new object[] { "1", 2 } } },
            ["8"] = new { class_type = "SaveImage", inputs = new { filename_prefix = "MYNO", images = new object[] { "7", 0 } } }
        };
        if (imageToImage)
        {
            workflow["4"] = new { class_type = "LoadImage", inputs = new { image = uploadedImage } };
            workflow["5"] = new { class_type = "VAEEncode", inputs = new { pixels = new object[] { "4", 0 }, vae = new object[] { "1", 2 } } };
        }
        else workflow["4"] = new { class_type = "EmptyLatentImage", inputs = new { width, height, batch_size = 1 } };

        var promptEnvelope = JsonSerializer.SerializeToUtf8Bytes(new { prompt = workflow, client_id = Guid.NewGuid().ToString("N") });
        using var promptContent = new ByteArrayContent(promptEnvelope);
        promptContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        using var queueResponse = await imageGeneratorHttp.PostAsync("http://127.0.0.1:8188/prompt", promptContent, token);
        var queueJson = await queueResponse.Content.ReadAsStringAsync(token);
        queueResponse.EnsureSuccessStatusCode();
        using var queueDoc = JsonDocument.Parse(queueJson);
        if (queueDoc.RootElement.TryGetProperty("error", out var queueError)) throw new InvalidOperationException(queueError.ToString());
        var promptId = queueDoc.RootElement.GetProperty("prompt_id").GetString();
        if (string.IsNullOrWhiteSpace(promptId)) throw new InvalidOperationException("ComfyUI hat keine Auftrags-ID zurückgegeben.");

        for (var attempt = 0; attempt < 240; attempt++)
        {
            token.ThrowIfCancellationRequested();
            await Task.Delay(TimeSpan.FromSeconds(1), token);
            using var historyResponse = await imageGeneratorHttp.GetAsync($"http://127.0.0.1:8188/history/{Uri.EscapeDataString(promptId)}", token);
            historyResponse.EnsureSuccessStatusCode();
            using var historyDoc = JsonDocument.Parse(await historyResponse.Content.ReadAsStringAsync(token));
            if (!historyDoc.RootElement.TryGetProperty(promptId, out var item)) continue;
            if (!item.TryGetProperty("outputs", out var outputs) || !outputs.TryGetProperty("8", out var saveOutput)
                || !saveOutput.TryGetProperty("images", out var images) || images.GetArrayLength() == 0) continue;
            var image = images[0];
            var filename = image.GetProperty("filename").GetString();
            var subfolder = image.TryGetProperty("subfolder", out var subfolderElement) ? subfolderElement.GetString() : string.Empty;
            var type = image.TryGetProperty("type", out var typeElement) ? typeElement.GetString() : "output";
            var viewUrl = "http://127.0.0.1:8188/view?filename=" + Uri.EscapeDataString(filename ?? string.Empty)
                + "&subfolder=" + Uri.EscapeDataString(subfolder ?? string.Empty) + "&type=" + Uri.EscapeDataString(type ?? "output");
            var imageData = await imageGeneratorHttp.GetByteArrayAsync(viewUrl, token);
            return JsonSerializer.Serialize(new { images = new[] { Convert.ToBase64String(imageData) } });
        }
        throw new TaskCanceledException("ComfyUI hat nach vier Minuten noch kein Bild erstellt.");
    }

    private static int ReadInt(JsonElement root, string property, int fallback) =>
        root.TryGetProperty(property, out var value) && value.TryGetInt32(out var result) ? result : fallback;

    private static string ReadString(JsonElement root, string property) =>
        root.TryGetProperty(property, out var value) ? value.GetString() ?? string.Empty : string.Empty;
}

