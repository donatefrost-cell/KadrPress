using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using KadrPress.App.Services;
using KadrPress.Core.Models;
using KadrPress.Core.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace KadrPress.App;

public sealed class MainForm : Form
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly LaunchPayload _initialLaunch;
    private readonly WebView2 _webView;
    private readonly LocalMediaServer _mediaServer = new();
    private readonly PresetCatalog _presetCatalog = new();
    private readonly FfprobeService _ffprobe = new();
    private readonly SafeFileFinalizer _finalizer;
    private readonly CompressionRunner _runner;
    private readonly WindowsIntegrationService _integration = new();
    private readonly System.Windows.Forms.Timer _configSaveTimer;
    private readonly System.Windows.Forms.Timer _revealFailsafeTimer;

    private readonly List<QueueItemState> _queue = new();
    private AppUserConfig _userConfig;
    private FfmpegLocations _locations;
    private HardwareCapabilities _caps = new();
    private Task? _preloadTask;
    private CancellationTokenSource? _encodeCts;
    private bool _webReady;
    private bool _isEncoding;
    private bool _integrationBusy;
    private bool _configDirty;
    private bool _revealed;

    public MainForm(LaunchPayload initialLaunch)
    {
        _initialLaunch = initialLaunch;
        try { Directory.CreateDirectory(FfmpegCommandBuilder.GetDefaultDedicatedFolder()); } catch { }
        _finalizer = new SafeFileFinalizer(_ffprobe);
        _runner = new CompressionRunner(_ffprobe, _finalizer);
        _userConfig = _presetCatalog.LoadUserConfig();
        _locations = FfmpegLocator.Locate(_userConfig.CustomFfmpegPath, _userConfig.CustomFfprobePath);
        _mediaServer.SetFfmpegPath(_locations.FfmpegPath);

        Text = "КадрПресс";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        BackColor = Color.FromArgb(22, 25, 32);
        DoubleBuffered = true;
        Opacity = 0;

        ApplyDpiAwareInitialBounds();

        _configSaveTimer = new System.Windows.Forms.Timer { Interval = 500 };
        _configSaveTimer.Tick += (_, _) => FlushPendingConfigSave();

        _revealFailsafeTimer = new System.Windows.Forms.Timer { Interval = 950 };
        _revealFailsafeTimer.Tick += (_, _) => RevealWindowOnce();

        var icoPath = Path.Combine(AppContext.BaseDirectory, "KadrPress.ico");
        if (File.Exists(icoPath))
            Icon = new Icon(icoPath);
        else
        {
            var exeIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            if (exeIcon != null) Icon = exeIcon;
        }

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = _userConfig.ThemeMode == "light"
                ? Color.FromArgb(247, 249, 252)
                : Color.FromArgb(19, 19, 24)
        };
        BackColor = _webView.DefaultBackgroundColor;
        Controls.Add(_webView);

        ApplyDwmChrome(_userConfig.ThemeMode != "light");
        Load += MainForm_Load;
        FormClosing += MainForm_FormClosing;
    }

    private async void MainForm_Load(object? sender, EventArgs e)
    {
        try
        {
            _revealFailsafeTimer.Start();

            // Preload GPU caps + initial file probe in parallel with WebView2 initialization
            _preloadTask = Task.Run(async () =>
            {
                var capsTask = _locations.IsValid
                    ? HardwareCapabilities.DetectAsync(_locations.FfmpegPath!)
                    : Task.FromResult(new HardwareCapabilities { GpuDisplayName = "FFmpeg не найден" });
                var filesTask = _initialLaunch.Files.Count > 0
                    ? ProbeFilesOnlyAsync(_initialLaunch.Files)
                    : Task.CompletedTask;
                await Task.WhenAll(capsTask, filesTask);
                _caps = capsTask.Result;
            });

            var udf = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "KadrPress", "WebView2Data");
            Directory.CreateDirectory(udf);

            var env = await CoreWebView2Environment.CreateAsync(null, udf);
            await _webView.EnsureCoreWebView2Async(env);

            var core = _webView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = true;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;

            var wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            core.SetVirtualHostNameToFolderMapping(
                "kadrpress.local",
                wwwroot,
                CoreWebView2HostResourceAccessKind.Allow);

            core.WebMessageReceived += Core_WebMessageReceived;
            core.NavigationCompleted += async (_, args) =>
            {
                if (args.IsSuccess)
                {
                    _webReady = true;
                    await InitializeAppAsync();
                }
            };

            var accent = WindowsIntegrationService.GetWindowsAccentColorHex().TrimStart('#');
            var hasFiles = _initialLaunch.Files.Count > 0 ? "1" : "0";
            var initialUrl = $"https://kadrpress.local/index.html?hasFiles={hasFiles}&theme={Uri.EscapeDataString(_userConfig.ThemeMode)}&seed={Uri.EscapeDataString(_userConfig.ThemeSeed)}&accent={Uri.EscapeDataString(accent)}";
            core.Navigate(initialUrl);
        }
        catch (Exception ex)
        {
            RevealWindowOnce();
            MessageBox.Show(
                $"Не удалось инициализировать интерфейс WebView2:\n{ex.Message}",
                "КадрПресс — Ошибка запуска",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private async Task ProbeFilesOnlyAsync(IEnumerable<string> rawPaths)
    {
        var items = new List<QueueItemState>();
        foreach (var raw in rawPaths)
        {
            if (string.IsNullOrWhiteSpace(raw) || !File.Exists(raw)) continue;
            var full = Path.GetFullPath(raw);
            if (items.Any(q => string.Equals(q.FilePath, full, StringComparison.OrdinalIgnoreCase)))
                continue;
            var id = Guid.NewGuid().ToString("N")[..12];
            var item = new QueueItemState
            {
                Id = id,
                FilePath = full,
                FileName = Path.GetFileName(full),
                Status = "probing"
            };
            _mediaServer.RegisterFile(id, full);
            items.Add(item);
        }

        await Task.WhenAll(items.Select(async item =>
        {
            try
            {
                item.Probe = _locations.IsValid
                    ? await _ffprobe.ProbeAsync(_locations.FfprobePath!, item.FilePath)
                    : FallbackProbe(item.FilePath);
                item.Status = "ready";
            }
            catch (Exception ex)
            {
                item.Status = "error";
                item.ErrorMessage = ex.Message;
            }
        }));

        lock (_queue)
        {
            _queue.AddRange(items);
        }
    }

    private void RevealWindowOnce()
    {
        if (_revealed || IsDisposed) return;
        _revealed = true;
        _revealFailsafeTimer.Stop();
        Opacity = 1;
    }

    private void ScheduleConfigSave()
    {
        _configDirty = true;
        _configSaveTimer.Stop();
        _configSaveTimer.Start();
    }

    private void FlushPendingConfigSave()
    {
        _configSaveTimer.Stop();
        if (!_configDirty) return;
        _configDirty = false;
        _presetCatalog.SaveUserConfig(_userConfig);
    }

    private async Task InitializeAppAsync()
    {
        var defaultDedicatedFolder = FfmpegCommandBuilder.GetDefaultDedicatedFolder();
        if (_preloadTask != null)
            await _preloadTask;

        var integrationStatus = await _integration.GetIntegrationStatusAsync();

        List<object> queueSnapshot;
        bool hasQueue;
        lock (_queue)
        {
            queueSnapshot = _queue.Select(ToQueueDto).ToList();
            hasQueue = _queue.Count > 0;
        }

        await SendEventAsync("app:state", new
        {
            capabilities = _caps,
            ffmpeg = new
            {
                isValid = _locations.IsValid,
                ffmpegPath = _locations.FfmpegPath,
                ffprobePath = _locations.FfprobePath
            },
            integration = integrationStatus,
            presets = _presetCatalog.GetAllPresets(),
            lastSettings = _userConfig.LastUsedSettings,
            defaultOutputFolder = defaultDedicatedFolder,
            windowsAccentHex = WindowsIntegrationService.GetWindowsAccentColorHex(),
            themeSeed = _userConfig.ThemeSeed,
            themeMode = _userConfig.ThemeMode,
            queue = queueSnapshot,
            quickPreset = _initialLaunch.QuickPreset
        });

        if (!string.IsNullOrWhiteSpace(_initialLaunch.QuickPreset) && hasQueue)
        {
            var preset = PresetCatalog.FindBuiltIn(_initialLaunch.QuickPreset)
                         ?? _presetCatalog.GetAllPresets().FirstOrDefault(p => p.Id == _initialLaunch.QuickPreset);
            if (preset != null)
            {
                var quickSettings = BuildQuickPresetSettings(preset.Settings);
                await StartCompressionQueueAsync(_queue.Select(q => q.Id).ToList(), quickSettings);
            }
        }
    }

    private CompressionSettings BuildQuickPresetSettings(CompressionSettings presetSettings)
    {
        var qs = presetSettings.Clone();
        var saved = _userConfig.LastUsedSettings;
        qs.OutputAction = OutputAction.SaveCopy;
        qs.OutputFolderMode = saved.OutputFolderMode;
        qs.CustomOutputFolder = saved.CustomOutputFolder;
        qs.CopySuffix = saved.CopySuffix;
        qs.RecycleOriginalOnReplace = saved.RecycleOriginalOnReplace;
        qs.AutoCopyToClipboard = saved.AutoCopyToClipboard;
        return qs;
    }

    public void ReceiveIncomingLaunch(List<string> files, string? quickPreset)
    {
        if (IsDisposed) return;
        BeginInvoke(async () =>
        {
            if (WindowState == FormWindowState.Minimized)
                WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();

            if (files.Count > 0)
                await AddFilesInternalAsync(files, notifyUi: true);

            if (!string.IsNullOrWhiteSpace(quickPreset) && !_isEncoding)
            {
                var preset = PresetCatalog.FindBuiltIn(quickPreset)
                             ?? _presetCatalog.GetAllPresets().FirstOrDefault(p => p.Id == quickPreset);
                if (preset != null)
                {
                    await SendEventAsync("app:apply-preset", new { presetId = preset.Id, autoStart = true });
                    var targetIds = _queue.Where(q => q.Status == "ready").Select(q => q.Id).ToList();
                    if (targetIds.Count > 0)
                    {
                        var qs = BuildQuickPresetSettings(preset.Settings);
                        await StartCompressionQueueAsync(targetIds, qs);
                    }
                }
            }
        });
    }

    private async void Core_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            var type = root.TryGetProperty("type", out var tProp) ? tProp.GetString() : null;
            if (string.IsNullOrWhiteSpace(type)) return;

            switch (type)
            {
                case "window:drag":
                    ReleaseCapture();
                    SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
                    break;

                case "window:minimize":
                    WindowState = FormWindowState.Minimized;
                    break;

                case "window:maximize":
                    WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
                    await SendEventAsync("window:state", new { maximized = WindowState == FormWindowState.Maximized });
                    break;

                case "window:close":
                    Close();
                    break;

                case "files:pick":
                    PickFilesDialog();
                    break;

                case "files:dropped":
                {
                    var droppedPaths = new List<string>();
                    if (e.AdditionalObjects != null)
                    {
                        foreach (var obj in e.AdditionalObjects)
                        {
                            if (obj is CoreWebView2File file && !string.IsNullOrWhiteSpace(file.Path) && File.Exists(file.Path))
                                droppedPaths.Add(file.Path);
                        }
                    }
                    if (root.TryGetProperty("paths", out var pArr) && pArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in pArr.EnumerateArray())
                        {
                            var p = el.GetString();
                            if (!string.IsNullOrWhiteSpace(p) && File.Exists(p))
                                droppedPaths.Add(p);
                        }
                    }
                    if (droppedPaths.Count > 0)
                        await AddFilesInternalAsync(droppedPaths, notifyUi: true);
                    break;
                }

                case "files:remove":
                {
                    var id = root.GetProperty("id").GetString();
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        _queue.RemoveAll(q => q.Id == id);
                        _mediaServer.UnregisterFile(id);
                        await SendEventAsync("queue:updated", new { queue = _queue.Select(ToQueueDto).ToList() });
                    }
                    break;
                }

                case "files:clear":
                    if (!_isEncoding)
                    {
                        foreach (var q in _queue) _mediaServer.UnregisterFile(q.Id);
                        _queue.Clear();
                        await SendEventAsync("queue:updated", new { queue = Array.Empty<object>() });
                    }
                    break;

                case "ui:rendered":
                    RevealWindowOnce();
                    break;

                case "folder:pick":
                {
                    var currentPath = root.TryGetProperty("currentPath", out var cp) ? cp.GetString() : null;
                    using var dlg = new FolderBrowserDialog { Description = "Выберите папку для сохранения сжатых видео" };
                    if (!string.IsNullOrWhiteSpace(currentPath) && Directory.Exists(currentPath))
                        dlg.InitialDirectory = currentPath;
                    else
                    {
                        var defDir = FfmpegCommandBuilder.GetDefaultDedicatedFolder();
                        if (Directory.Exists(defDir)) dlg.InitialDirectory = defDir;
                    }
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        _userConfig.LastUsedSettings.OutputAction = OutputAction.SaveCopy;
                        _userConfig.LastUsedSettings.OutputFolderMode = OutputFolderMode.CustomFolder;
                        _userConfig.LastUsedSettings.CustomOutputFolder = dlg.SelectedPath;
                        _configDirty = false;
                        _presetCatalog.SaveUserConfig(_userConfig);
                        await SendEventAsync("folder:picked", new { path = dlg.SelectedPath });
                    }
                    break;
                }

                case "folder:reset-default":
                {
                    var defDir = FfmpegCommandBuilder.GetDefaultDedicatedFolder();
                    try { Directory.CreateDirectory(defDir); } catch { }
                    _userConfig.LastUsedSettings.OutputFolderMode = OutputFolderMode.DedicatedFolder;
                    _userConfig.LastUsedSettings.CustomOutputFolder = "";
                    _configDirty = false;
                    _presetCatalog.SaveUserConfig(_userConfig);
                    await SendEventAsync("folder:reset", new { path = defDir });
                    break;
                }

                case "folder:set-mode":
                {
                    var modeStr = root.TryGetProperty("mode", out var mProp) ? mProp.GetString() : null;
                    if (Enum.TryParse<OutputFolderMode>(modeStr, ignoreCase: true, out var parsedMode))
                    {
                        _userConfig.LastUsedSettings.OutputFolderMode = parsedMode;
                        _configDirty = false;
                        _presetCatalog.SaveUserConfig(_userConfig);
                    }
                    break;
                }

                case "theme:update":
                {
                    if (root.TryGetProperty("themeSeed", out var tsProp) && tsProp.GetString() is { Length: > 0 } ts)
                        _userConfig.ThemeSeed = ts;
                    if (root.TryGetProperty("themeMode", out var tmProp) && tmProp.GetString() is { Length: > 0 } tm)
                        _userConfig.ThemeMode = tm;
                    _configDirty = false;
                    _presetCatalog.SaveUserConfig(_userConfig);

                    bool isDark = _userConfig.ThemeMode != "light";
                    ApplyDwmChrome(isDark);
                    if (root.TryGetProperty("surfaceHex", out var shProp) && shProp.GetString() is { Length: 7 } hex)
                    {
                        try
                        {
                            var col = ColorTranslator.FromHtml(hex);
                            BackColor = col;
                            _webView.DefaultBackgroundColor = col;
                        }
                        catch { }
                    }
                    break;
                }

                case "estimate:calc":
                {
                    var itemId = root.TryGetProperty("itemId", out var idProp) ? idProp.GetString() : null;
                    var settings = DeserializeSettings(root.GetProperty("settings"));
                    var savedCopy = settings.Clone();
                    savedCopy.TrimStartSeconds = null;
                    savedCopy.TrimEndSeconds = null;
                    _userConfig.LastUsedSettings = savedCopy;
                    ScheduleConfigSave();

                    var item = _queue.FirstOrDefault(q => q.Id == itemId) ?? _queue.FirstOrDefault();
                    if (item?.Probe != null)
                    {
                        var plan = FfmpegCommandBuilder.Build(item.Probe, settings, _caps);
                        await SendEventAsync("estimate:result", new
                        {
                            itemId = item.Id,
                            estimate = plan.Estimate,
                            encoder = plan.Compatibility.Encoder,
                            notices = plan.Compatibility.Notices,
                            normalizedSettings = plan.Compatibility.NormalizedSettings,
                            displayCommand = plan.DisplayCommand,
                            finalDesiredPath = plan.FinalDesiredPath
                        });
                    }
                    break;
                }

                case "compress:start":
                {
                    if (_isEncoding) break;
                    var settings = DeserializeSettings(root.GetProperty("settings"));
                    var targetIds = new List<string>();
                    if (root.TryGetProperty("itemIds", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var el in arr.EnumerateArray())
                        {
                            var s = el.GetString();
                            if (!string.IsNullOrWhiteSpace(s)) targetIds.Add(s);
                        }
                    }
                    if (targetIds.Count == 0)
                        targetIds = _queue.Select(q => q.Id).ToList();

                    Dictionary<string, (double? Start, double? End)>? itemTrims = null;
                    if (root.TryGetProperty("itemTrims", out var trimsEl) && trimsEl.ValueKind == JsonValueKind.Object)
                    {
                        itemTrims = new Dictionary<string, (double? Start, double? End)>(StringComparer.Ordinal);
                        foreach (var prop in trimsEl.EnumerateObject())
                        {
                            double? start = prop.Value.TryGetProperty("start", out var stEl) && stEl.ValueKind == JsonValueKind.Number
                                ? stEl.GetDouble() : null;
                            double? end = prop.Value.TryGetProperty("end", out var enEl) && enEl.ValueKind == JsonValueKind.Number
                                ? enEl.GetDouble() : null;
                            itemTrims[prop.Name] = (start, end);
                        }
                    }

                    await StartCompressionQueueAsync(targetIds, settings, itemTrims);
                    break;
                }

                case "compress:cancel":
                    _encodeCts?.Cancel();
                    break;

                case "compress:replace-from-copy":
                {
                    var itemId = root.GetProperty("itemId").GetString();
                    var recycle = !root.TryGetProperty("recycleOriginal", out var rProp) || rProp.GetBoolean();
                    var item = _queue.FirstOrDefault(q => q.Id == itemId);
                    if (item != null && !string.IsNullOrWhiteSpace(item.OutputPath) && File.Exists(item.OutputPath))
                    {
                        var res = _finalizer.ReplaceOriginalWithExistingCopy(item.FilePath, item.OutputPath, recycle);
                        item.OutputPath = res.FinalPath;
                        item.WasReplaced = res.WasReplaced;
                        item.ResultMessage = res.Message;
                        item.FilePath = res.FinalPath;
                        item.FileName = Path.GetFileName(res.FinalPath);
                        _mediaServer.RegisterFile(item.Id, res.FinalPath);
                        await SendEventAsync("queue:item-updated", ToQueueDto(item));
                    }
                    break;
                }

                case "presets:save":
                {
                    var name = root.GetProperty("name").GetString() ?? "Мой пресет";
                    var desc = root.TryGetProperty("description", out var dProp) ? (dProp.GetString() ?? "") : "";
                    var settings = DeserializeSettings(root.GetProperty("settings"));
                    var created = _presetCatalog.SaveCustomPreset(name, desc, settings);
                    await SendEventAsync("presets:updated", new { presets = _presetCatalog.GetAllPresets(), selectedId = created.Id });
                    break;
                }

                case "presets:delete":
                {
                    var id = root.GetProperty("id").GetString() ?? "";
                    _presetCatalog.DeleteCustomPreset(id);
                    await SendEventAsync("presets:updated", new { presets = _presetCatalog.GetAllPresets() });
                    break;
                }

                case "system:copy-file":
                {
                    var path = root.GetProperty("path").GetString() ?? "";
                    WindowsIntegrationService.CopyFileToClipboard(path);
                    await SendEventAsync("toast", new { kind = "success", message = "Файл скопирован в буфер — можно вставлять через Ctrl+V" });
                    break;
                }

                case "system:copy-text":
                {
                    var text = root.GetProperty("text").GetString() ?? "";
                    WindowsIntegrationService.CopyTextToClipboard(text);
                    await SendEventAsync("toast", new { kind = "success", message = "Команда скопирована в буфер обмена" });
                    break;
                }

                case "system:reveal-file":
                    WindowsIntegrationService.RevealInExplorer(root.GetProperty("path").GetString() ?? "");
                    break;

                case "system:open-file":
                    WindowsIntegrationService.OpenWithDefaultApp(root.GetProperty("path").GetString() ?? "");
                    break;

                case "system:open-folder":
                    WindowsIntegrationService.OpenFolderInExplorer(root.GetProperty("path").GetString() ?? "");
                    break;

                case "system:reinstall-menu":
                case "system:uninstall-menu":
                {
                    if (_integrationBusy) break;
                    _integrationBusy = true;
                    try
                    {
                        bool uninstall = type == "system:uninstall-menu";
                        var (ok, outMsg) = await _integration.RunInstallerScriptAsync(uninstall);
                        var status = await _integration.GetIntegrationStatusAsync();
                        await SendEventAsync("integration:updated", new { status, ok, output = outMsg });
                    }
                    finally
                    {
                        _integrationBusy = false;
                    }
                    break;
                }

                case "system:pick-ffmpeg":
                {
                    using var dlg = new OpenFileDialog
                    {
                        Title = "Укажите ffmpeg.exe",
                        Filter = "FFmpeg (ffmpeg.exe)|ffmpeg.exe|Все исполняемые (*.exe)|*.exe"
                    };
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        _userConfig.CustomFfmpegPath = dlg.FileName;
                        _userConfig.CustomFfprobePath = Path.Combine(Path.GetDirectoryName(dlg.FileName) ?? "", "ffprobe.exe");
                        _presetCatalog.SaveUserConfig(_userConfig);
                        _locations = FfmpegLocator.Locate(_userConfig.CustomFfmpegPath, _userConfig.CustomFfprobePath);
                        _mediaServer.SetFfmpegPath(_locations.FfmpegPath);
                        if (_locations.IsValid)
                            _caps = await HardwareCapabilities.DetectAsync(_locations.FfmpegPath!);
                        await SendEventAsync("ffmpeg:updated", new
                        {
                            ffmpeg = new { isValid = _locations.IsValid, ffmpegPath = _locations.FfmpegPath, ffprobePath = _locations.FfprobePath },
                            capabilities = _caps
                        });
                    }
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            await SendEventAsync("toast", new { kind = "error", message = ex.Message });
        }
    }

    private async void PickFilesDialog()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Выберите видеофайлы для сжатия",
            Multiselect = true,
            Filter = "Видеофайлы|*.mp4;*.mkv;*.mov;*.avi;*.webm;*.wmv;*.flv;*.m4v;*.ts;*.mts;*.m2ts;*.3gp;*.ogv;*.mpeg;*.mpg|Все файлы|*.*"
        };
        if (dlg.ShowDialog(this) == DialogResult.OK && dlg.FileNames.Length > 0)
        {
            await AddFilesInternalAsync(dlg.FileNames, notifyUi: true);
        }
    }

    private async Task AddFilesInternalAsync(IEnumerable<string> rawPaths, bool notifyUi)
    {
        var added = new List<QueueItemState>();
        foreach (var raw in rawPaths)
        {
            if (string.IsNullOrWhiteSpace(raw) || !File.Exists(raw)) continue;
            var full = Path.GetFullPath(raw);
            if (_queue.Any(q => string.Equals(q.FilePath, full, StringComparison.OrdinalIgnoreCase)))
                continue;

            var id = Guid.NewGuid().ToString("N")[..12];
            var item = new QueueItemState
            {
                Id = id,
                FilePath = full,
                FileName = Path.GetFileName(full),
                Status = "probing"
            };
            _mediaServer.RegisterFile(id, full);
            _queue.Add(item);
            added.Add(item);
        }

        if (added.Count == 0) return;

        using var gate = new SemaphoreSlim(4);
        await Task.WhenAll(added.Select(async item =>
        {
            await gate.WaitAsync();
            try
            {
                if (_locations.IsValid)
                    item.Probe = await _ffprobe.ProbeAsync(_locations.FfprobePath!, item.FilePath);
                else
                    item.Probe = FallbackProbe(item.FilePath);
                item.Status = "ready";
            }
            catch (Exception ex)
            {
                item.Status = "error";
                item.ErrorMessage = ex.Message;
            }
            finally
            {
                gate.Release();
            }
        }));

        if (notifyUi)
        {
            await SendEventAsync("queue:updated", new
            {
                queue = _queue.Select(ToQueueDto).ToList(),
                selectId = added[0].Id
            });
        }
    }

    private async Task StartCompressionQueueAsync(
        List<string> itemIds,
        CompressionSettings settings,
        Dictionary<string, (double? Start, double? End)>? itemTrims = null)
    {
        if (!_locations.IsValid)
        {
            await SendEventAsync("toast", new { kind = "error", message = "Не найден ffmpeg.exe — укажите путь в настройках." });
            return;
        }

        _isEncoding = true;
        _encodeCts = new CancellationTokenSource();
        var ct = _encodeCts.Token;

        var savedCopy = settings.Clone();
        savedCopy.TrimStartSeconds = null;
        savedCopy.TrimEndSeconds = null;
        _userConfig.LastUsedSettings = savedCopy;
        _configDirty = false;
        _configSaveTimer.Stop();
        _presetCatalog.SaveUserConfig(_userConfig);

        await SendEventAsync("compress:queue-started", new { itemIds });

        try
        {
            foreach (var id in itemIds)
            {
                if (ct.IsCancellationRequested) break;
                var item = _queue.FirstOrDefault(q => q.Id == id);
                if (item?.Probe == null) continue;

                var itemSettings = settings.Clone();
                if (itemTrims != null && itemTrims.TryGetValue(item.Id, out var trim))
                {
                    itemSettings.TrimStartSeconds = trim.Start;
                    itemSettings.TrimEndSeconds = trim.End;
                }
                else if (itemIds.Count > 1)
                {
                    itemSettings.TrimStartSeconds = null;
                    itemSettings.TrimEndSeconds = null;
                }

                item.Status = "encoding";
                item.ErrorMessage = null;
                item.ResultMessage = null;
                item.ProgressPercent = 0;
                await SendEventAsync("queue:item-updated", ToQueueDto(item));

                var lastSentAt = DateTime.MinValue;
                var progress = new Progress<EncodingProgress>(p =>
                {
                    item.ProgressPercent = p.Percent;
                    var now = DateTime.UtcNow;
                    if ((now - lastSentAt).TotalMilliseconds >= 80 || p.Percent >= 99.9)
                    {
                        lastSentAt = now;
                        _ = SendEventAsync("compress:progress", new { itemId = item.Id, progress = p });
                    }
                });

                var result = await _runner.RunAsync(
                    item.Probe,
                    itemSettings,
                    _caps,
                    _locations,
                    progress,
                    statusMsg => _ = SendEventAsync("toast", new { kind = "info", message = statusMsg }),
                    ct);

                if (result.Cancelled)
                {
                    item.Status = "ready";
                    item.ProgressPercent = 0;
                    await SendEventAsync("queue:item-updated", ToQueueDto(item));
                    await SendEventAsync("toast", new { kind = "info", message = "Сжатие отменено" });
                    break;
                }

                if (!result.Succeeded || result.FinalizeResult == null)
                {
                    item.Status = "error";
                    item.ErrorMessage = result.ErrorMessage ?? "Ошибка сжатия";
                    await SendEventAsync("queue:item-updated", ToQueueDto(item));
                    continue;
                }

                var fin = result.FinalizeResult;
                item.Status = fin.Status == FinalizeStatus.LargerThanOriginalWarning ? "warning" : "done";
                item.ProgressPercent = 100;
                item.OutputPath = fin.FinalPath;
                item.OutputBytes = fin.OutputBytes;
                item.WasReplaced = fin.WasReplaced;
                item.ResultMessage = fin.Message;
                item.FallbackUsed = result.FallbackToCpuUsed;

                if (settings.AutoCopyToClipboard && File.Exists(fin.FinalPath))
                {
                    try { WindowsIntegrationService.CopyFileToClipboard(fin.FinalPath); } catch { }
                }

                await SendEventAsync("queue:item-updated", ToQueueDto(item));
            }
        }
        finally
        {
            _isEncoding = false;
            _encodeCts?.Dispose();
            _encodeCts = null;
            await SendEventAsync("compress:queue-finished", new { });
        }
    }

    private object ToQueueDto(QueueItemState q) => new
    {
        id = q.Id,
        filePath = q.FilePath,
        fileName = q.FileName,
        status = q.Status,
        progressPercent = q.ProgressPercent,
        probe = q.Probe,
        mediaUrl = _mediaServer.GetMediaUrl(q.Id),
        thumbUrl = _mediaServer.GetThumbUrl(q.Id, q.Probe != null ? Math.Min(2.0, q.Probe.DurationSeconds * 0.15) : 0.0),
        thumbBaseUrl = $"{_mediaServer.BaseUrl}/thumb?id={Uri.EscapeDataString(q.Id)}&token={_mediaServer.Token}",
        outputPath = q.OutputPath,
        outputBytes = q.OutputBytes,
        wasReplaced = q.WasReplaced,
        resultMessage = q.ResultMessage,
        errorMessage = q.ErrorMessage,
        fallbackUsed = q.FallbackUsed
    };

    private static CompressionSettings DeserializeSettings(JsonElement el) =>
        JsonSerializer.Deserialize<CompressionSettings>(el.GetRawText(), JsonOptions) ?? new CompressionSettings();

    private static VideoProbeInfo FallbackProbe(string path) => new(
        path, Path.GetFileName(path), new FileInfo(path).Length, 10.0, 1920, 1080, 30, "unknown", 0, "yuv420p", false, "mp4",
        Array.Empty<AudioStreamInfo>(), 0);

    private async Task SendEventAsync(string type, object payload)
    {
        if (!_webReady || _webView.CoreWebView2 == null) return;
        var envelope = JsonSerializer.Serialize(new { type, payload }, JsonOptions);
        if (InvokeRequired)
            BeginInvoke(() => _webView.CoreWebView2?.PostWebMessageAsJson(envelope));
        else
            _webView.CoreWebView2.PostWebMessageAsJson(envelope);
        await Task.CompletedTask;
    }

    private void MainForm_FormClosing(object? sender, FormClosingEventArgs e)
    {
        FlushPendingConfigSave();
        _configSaveTimer.Dispose();
        _revealFailsafeTimer.Dispose();
        _encodeCts?.Cancel();
        _mediaServer.Dispose();
    }

    private void ApplyDpiAwareInitialBounds()
    {
        double scale = Math.Max(1.0, DeviceDpi / 96.0);
        var work = Screen.FromPoint(Cursor.Position).WorkingArea;

        int targetW = Math.Min((int)Math.Round(work.Width * 0.92), (int)Math.Round(1320 * scale));
        int targetH = Math.Min((int)Math.Round(work.Height * 0.92), (int)Math.Round(850 * scale));

        int minW = Math.Min(work.Width, (int)Math.Round(960 * scale));
        int minH = Math.Min(work.Height, (int)Math.Round(640 * scale));

        MinimumSize = new Size(minW, minH);
        Size = new Size(Math.Max(minW, targetW), Math.Max(minH, targetH));
        StartPosition = FormStartPosition.Manual;
        Location = new Point(
            work.Left + Math.Max(0, (work.Width - Width) / 2),
            work.Top + Math.Max(0, (work.Height - Height) / 2));
    }

    private void ApplyDwmChrome(bool isDark = true)
    {
        int dark = isDark ? 1 : 0;
        _ = DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        int corner = DWMWCP_ROUND;
        _ = DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_NCHITTEST && WindowState == FormWindowState.Normal)
        {
            var pt = PointToClient(new Point(m.LParam.ToInt32() & 0xFFFF, (m.LParam.ToInt32() >> 16) & 0xFFFF));
            const int grip = 6;
            bool left = pt.X <= grip;
            bool right = pt.X >= ClientSize.Width - grip;
            bool top = pt.Y <= grip;
            bool bottom = pt.Y >= ClientSize.Height - grip;

            if (top && left) { m.Result = (IntPtr)HTTOPLEFT; return; }
            if (top && right) { m.Result = (IntPtr)HTTOPRIGHT; return; }
            if (bottom && left) { m.Result = (IntPtr)HTBOTTOMLEFT; return; }
            if (bottom && right) { m.Result = (IntPtr)HTBOTTOMRIGHT; return; }
            if (left) { m.Result = (IntPtr)HTLEFT; return; }
            if (right) { m.Result = (IntPtr)HTRIGHT; return; }
            if (top) { m.Result = (IntPtr)HTTOP; return; }
            if (bottom) { m.Result = (IntPtr)HTBOTTOM; return; }
        }
        base.WndProc(ref m);
    }

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;

    private const int WM_NCHITTEST = 0x0084;
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int HTCAPTION = 2;
    private const int HTLEFT = 10;
    private const int HTRIGHT = 11;
    private const int HTTOP = 12;
    private const int HTTOPLEFT = 13;
    private const int HTTOPRIGHT = 14;
    private const int HTBOTTOM = 15;
    private const int HTBOTTOMLEFT = 16;
    private const int HTBOTTOMRIGHT = 17;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

    private sealed class QueueItemState
    {
        public string Id { get; set; } = "";
        public string FilePath { get; set; } = "";
        public string FileName { get; set; } = "";
        public string Status { get; set; } = "ready";
        public double ProgressPercent { get; set; }
        public VideoProbeInfo? Probe { get; set; }
        public string? OutputPath { get; set; }
        public long OutputBytes { get; set; }
        public bool WasReplaced { get; set; }
        public string? ResultMessage { get; set; }
        public string? ErrorMessage { get; set; }
        public bool FallbackUsed { get; set; }
    }
}
