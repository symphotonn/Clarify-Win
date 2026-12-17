using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net.Http;
using System.Windows;
using Clarify.Windows.Models;
using Clarify.Windows.Resources;
using Clarify.Windows.Services;
using Clarify.Windows.Theme;
using Clarify.Windows.Utilities;
using Clarify.Windows.ViewModels;
using Clarify.Windows.Views;
using H.NotifyIcon;

namespace Clarify.Windows;

public partial class App : Application
{
    // Per-session name; the GUID is the installer's AppId so it can't collide with another "Clarify".
    private const string InstanceMutexName = @"Local\Clarify-B7F4C2E1-9A3D-4E6B-8C12-5D7A0F3B19C4";

    /// <summary>Passed by <see cref="RestartApplication"/> so the new process waits for the old one to
    /// exit instead of treating it as a second instance.</summary>
    private const string RestartArgument = "--restarted";

    private Mutex? _instanceMutex;
    private TaskbarIcon? _trayIcon;
    private UpdateChecker? _updateChecker;
    private AvailableUpdate? _availableUpdate;
    private System.Windows.Controls.MenuItem? _updateMenuItem;
    private OnboardingWindow? _tutorialWindow;
    private System.Windows.Threading.DispatcherTimer? _updateTimer;
    private DateTime _lastUpdateCheckUtc = DateTime.MinValue;
    private string? _unavailableHotkey;
    private HotkeyManager? _hotkeyManager;
    private ClipboardWatcher? _clipboardWatcher;
    private SettingsManager? _settingsManager;
    private HttpClient? _httpClient;
    private OpenAIStreamingClient? _streamingClient;
    private HistoryStore? _historyStore;
    private OverlayPlacementResolver? _overlayPlacementResolver;
    private IScreenshotCaptureService? _screenshotCaptureService;
    private ISpeechService? _speechService;
    private AppViewModel? _viewModel;
    private OverlayWindow? _overlayWindow;
    private SettingsWindow? _settingsWindow;
    private HistoryWindow? _historyWindow;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            Logger.Error($"Unhandled UI exception: {args.Exception}");
            MessageBox.Show(args.Exception.ToString(), "Clarify Error", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            Logger.Error($"Fatal unhandled exception: {args.ExceptionObject}");
            MessageBox.Show(args.ExceptionObject.ToString(), "Clarify Fatal Error", MessageBoxButton.OK, MessageBoxImage.Error);
        };

        if (!TryAcquireSingleInstance(waitForPrevious: e.Args.Contains(RestartArgument)))
        {
            // A second copy would show a duplicate tray icon and fail to register the hotkeys.
            Logger.Info("Clarify is already running; exiting this instance");
            MessageBox.Show(Strings.NotifyAlreadyRunning, "Clarify", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(0);
            return;
        }

        try
        {
            Logger.Info("Clarify starting up");
            Logger.PruneLogs();

            _settingsManager = new SettingsManager();
            await _settingsManager.LoadAsync();

            if (_settingsManager.SettingsWereReset)
                Logger.Warn("Settings were corrupt and reset to defaults");

            // Apply the UI language before any window is created so all chrome loads localized.
            LocalizationManager.Apply(_settingsManager.DisplayLanguage);

            Logger.Info($"Settings loaded (theme: {_settingsManager.ThemeName})");
            ThemeManager.Apply(_settingsManager.ThemeName);

            // One pooled HttpClient (HTTP/2 + keep-alive) shared by the chat stream and cloud TTS so
            // the TLS connection stays hot between requests.
            var handler = new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(10),
                PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
                EnableMultipleHttp2Connections = true,
                KeepAlivePingDelay = TimeSpan.FromSeconds(30),
                KeepAlivePingTimeout = TimeSpan.FromSeconds(10)
            };
            _httpClient = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };

            var captureService = new TextCaptureService();
            _screenshotCaptureService = new ScreenshotCaptureService();
            _streamingClient = new OpenAIStreamingClient(_httpClient);
            _historyStore = new HistoryStore();
            _overlayPlacementResolver = new OverlayPlacementResolver();
            _speechService = new SpeechService(_settingsManager, _httpClient);
            _viewModel = new AppViewModel(captureService, _screenshotCaptureService, _streamingClient, _settingsManager, _historyStore, _speechService);

            _viewModel.OverlayShowRequested += OnOverlayShowRequested;
            _viewModel.OverlayDismissRequested += OnOverlayDismissRequested;

            _hotkeyManager = new HotkeyManager();
            _hotkeyManager.Initialize();
            _hotkeyManager.HotkeyPressed += OnHotkeyPressed;

            _clipboardWatcher = new ClipboardWatcher();
            _clipboardWatcher.Start();

            var hotkeyRegistered = TryRegisterHotkeys(_settingsManager.Hotkeys);
            Logger.Info($"Hotkeys registered: {hotkeyRegistered}");

            SetupTrayIcon();

            // Show notifications for issues detected at startup
            if (_settingsManager.SettingsWereReset)
            {
                ShowTrayNotification(Strings.NotifySettingsReset);
            }

            if (!hotkeyRegistered)
            {
                ShowHotkeyConflict();
            }

            // First run: the short guide, where a key is pasted and the shortcut tried.
            if (string.IsNullOrWhiteSpace(_settingsManager.ApiKey))
                ShowTutorial();

            // Warm the API connection now so the first explanation skips the TLS handshake.
            _streamingClient.BaseUrl = _settingsManager.BaseUrl;
            _ = _streamingClient.WarmupAsync(_settingsManager.ApiKey);

            StartUpdateChecks();

            Logger.Info("Clarify started successfully");
        }
        catch (Exception ex)
        {
            Logger.Error($"Startup failed: {ex}");
            MessageBox.Show(ex.ToString(), "Clarify Startup Error", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void SetupTrayIcon()
    {
        // Generate a .ico file in temp, then load as Icon
        var icoPath = CreateTrayIconFile();

        _trayIcon = new TaskbarIcon
        {
            Icon = new Icon(icoPath),
            ToolTipText = DefaultTrayTooltip(),
            ContextMenu = CreateTrayContextMenu(),
        };
        _trayIcon.ForceCreate();
        _trayIcon.TrayMouseDoubleClick += (_, _) => OpenSettings();
        _trayIcon.TrayBalloonTipClicked += (_, _) => OpenUpdatePage();
    }

    /// <summary>Checks for a newer release 20 s after startup (not to slow it down), then once a
    /// day while Clarify runs, if the setting is on.</summary>
    private void StartUpdateChecks()
    {
        _updateChecker = new UpdateChecker(new HttpClient { Timeout = TimeSpan.FromSeconds(15) });
        _updateTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Interval = TimeSpan.FromHours(1);
            await CheckForUpdateAsync();
        };
        _updateTimer.Start();
    }

    private async Task CheckForUpdateAsync()
    {
        if (_updateChecker is null || _settingsManager is null || !_settingsManager.Settings.CheckForUpdates ||
            DateTime.UtcNow - _lastUpdateCheckUtc < TimeSpan.FromHours(23))
            return;
        _lastUpdateCheckUtc = DateTime.UtcNow;

        var update = await _updateChecker.CheckAsync(RunningVersion());
        if (update is null)
            return;

        _availableUpdate = update;
        if (_updateMenuItem is not null)
        {
            _updateMenuItem.Header = string.Format(Strings.TrayUpdateAvailable, update.Tag);
            _updateMenuItem.Visibility = Visibility.Visible;
        }

        // A notification once per release; the tray menu item stays until Clarify is updated.
        if (_settingsManager.Settings.LastNotifiedUpdate != update.Tag)
        {
            _trayIcon?.ShowNotification(string.Format(Strings.NotifyUpdateTitle, update.Tag), Strings.NotifyUpdateBody);
            await _settingsManager.UpdateAsync(s => s.LastNotifiedUpdate = update.Tag);
        }
    }

    /// <summary>The running version. CLARIFY_PRETEND_VERSION overrides it, to try the update notice.</summary>
    private static Version RunningVersion() =>
        Version.TryParse(Environment.GetEnvironmentVariable("CLARIFY_PRETEND_VERSION"), out var pretend)
            ? pretend
            : System.Reflection.Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);

    private void OpenUpdatePage()
    {
        var url = _availableUpdate?.Url ?? UpdateChecker.ReleasesPage;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not open {url}: {ex.Message}");
        }
    }

    private static string CreateTrayIconFile()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Clarify");
        Directory.CreateDirectory(dir);
        var icoPath = Path.Combine(dir, "tray.ico");

        using var bitmap = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(System.Drawing.Color.Transparent);

            using var bgBrush = new SolidBrush(System.Drawing.Color.FromArgb(255, 127, 90, 240));
            g.FillEllipse(bgBrush, 0, 0, 31, 31);

            using var font = new Font("Segoe UI", 14, System.Drawing.FontStyle.Bold);
            using var textBrush = new SolidBrush(System.Drawing.Color.White);
            var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("C", font, textBrush, new RectangleF(0, 0, 32, 32), sf);
        }

        // Save as .ico via PNG-in-ICO format
        using var pngStream = new MemoryStream();
        bitmap.Save(pngStream, System.Drawing.Imaging.ImageFormat.Png);
        var pngBytes = pngStream.ToArray();

        using var fs = new FileStream(icoPath, FileMode.Create);
        using var bw = new BinaryWriter(fs);
        // ICONDIR
        bw.Write((short)0);       // Reserved
        bw.Write((short)1);       // Type: icon
        bw.Write((short)1);       // Count
        // ICONDIRENTRY
        bw.Write((byte)32);       // Width
        bw.Write((byte)32);       // Height
        bw.Write((byte)0);        // Color count
        bw.Write((byte)0);        // Reserved
        bw.Write((short)1);       // Planes
        bw.Write((short)32);      // Bit count
        bw.Write(pngBytes.Length); // Size
        bw.Write(22);             // Offset (6 + 16)
        // PNG data
        bw.Write(pngBytes);

        return icoPath;
    }

    private System.Windows.Controls.ContextMenu CreateTrayContextMenu()
    {
        var itemStyle = (Style)Application.Current.FindResource("ThemedMenuItem");
        var menu = new System.Windows.Controls.ContextMenu
        {
            Style = (Style)Application.Current.FindResource("ThemedContextMenu")
        };

        System.Windows.Controls.MenuItem Item(string header, RoutedEventHandler onClick)
        {
            var item = new System.Windows.Controls.MenuItem { Header = header, Style = itemStyle };
            item.Click += onClick;
            menu.Items.Add(item);
            return item;
        }

        _updateMenuItem = Item(string.Empty, (_, _) => OpenUpdatePage());
        _updateMenuItem.FontWeight = FontWeights.SemiBold;
        _updateMenuItem.Visibility = _availableUpdate is null ? Visibility.Collapsed : Visibility.Visible;
        if (_availableUpdate is not null)
            _updateMenuItem.Header = string.Format(Strings.TrayUpdateAvailable, _availableUpdate.Tag);

        Item(Strings.TrayAbout, (_, _) => ShowAbout());
        Item(Strings.TrayHowTo, (_, _) => ShowTutorial());
        Item(Strings.TraySettings, (_, _) => OpenSettings());
        Item(Strings.TrayHistory, (_, _) => OpenHistory());
        Item(Strings.TrayQuickSearch, (_, _) => _ = _viewModel?.OpenQuickSearchAsync());
        Item(Strings.TrayExplainClipboard, (_, _) => _ = _viewModel?.ExplainClipboardAsync());
        Item(Strings.TrayScreenshotExplain, (_, _) => _ = _viewModel?.HandleScreenshotHotkeyAsync());
        Item(Strings.TrayResetOverlay, async (_, _) => await ResetOverlayPositionAsync());

        menu.Items.Add(new System.Windows.Controls.Separator
        {
            Style = (Style)Application.Current.FindResource("ThemedMenuSeparator")
        });

        Item(Strings.TrayQuit, (_, _) => QuitApplication());

        return menu;
    }

    private void OnHotkeyPressed(object? sender, HotkeyPressedEventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            if (_viewModel is null)
                return;

            // The main shortcut while the guide is in front: explain its sample sentence.
            if (e.Command == HotkeyCommand.TextExplain && _tutorialWindow is { IsActive: true, CanTrySample: true } guide)
            {
                var (sentence, start, length) = guide.SampleSelection;
                _ = _viewModel.ExplainGuideSampleAsync(sentence, start, length);
                return;
            }

            _ = e.Command switch
            {
                HotkeyCommand.ScreenshotExplain => _viewModel.HandleScreenshotHotkeyAsync(),
                HotkeyCommand.QuickSearch => _viewModel.OpenQuickSearchAsync(),
                HotkeyCommand.ClipboardExplain => _viewModel.ExplainClipboardAsync(),
                _ => _viewModel.HandleHotkeyAsync()
            };
        });
    }

    private void OnOverlayShowRequested(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            _overlayWindow ??= CreateOverlayWindow();

            var anchorX = _viewModel?.OverlayAnchorX;
            var anchorY = _viewModel?.OverlayAnchorY;
            NativeMethods.GetCursorPos(out var pt);

            if (_viewModel is { IsQuickSearch: true, Phase: OverlayPhase.Search } && _settingsManager!.QuickSearchAtTopCenter)
            {
                _overlayWindow.ShowAtPlacement(_overlayPlacementResolver!.ResolveTopCenter(
                    pt.X, pt.Y, _overlayWindow.PlacementWidth));
                return;
            }

            var placement = _overlayPlacementResolver!.ResolveForPoint(
                anchorX ?? pt.X,
                anchorY ?? pt.Y,
                _overlayWindow.PlacementWidth,
                _overlayWindow.PlacementHeight,
                _settingsManager!.OverlayPlacements);
            _overlayWindow.ShowAtPlacement(placement);
        });
    }

    private void OnOverlayDismissRequested(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(() => _overlayWindow?.Hide());
    }

    private OverlayWindow CreateOverlayWindow()
    {
        var window = new OverlayWindow();
        window.Bind(_viewModel!);
        window.ManualPlacementCommitted += OnOverlayManualPlacementCommitted;
        var settings = _settingsManager!.Settings;
        window.ApplySizePreferences(new OverlaySizePreferences(
            settings.OverlayWidth, settings.OverlayHeight, settings.OverlayTextScale));
        window.SizePreferencesChanged += OnOverlaySizePreferencesChanged;
        return window;
    }

    private async void OnOverlaySizePreferencesChanged(object? sender, OverlaySizePreferences preferences)
    {
        if (_settingsManager is null) return;

        try
        {
            await _settingsManager.UpdateAsync(settings =>
            {
                settings.OverlayWidth = Math.Round(preferences.Width);
                settings.OverlayHeight = Math.Round(preferences.Height);
                settings.OverlayTextScale = preferences.TextScale;
            });
        }
        catch (Exception ex)
        {
            Logger.Warn($"Could not save the overlay size: {ex.Message}");
        }
    }

    private async void OnOverlayManualPlacementCommitted(object? sender, EventArgs e)
    {
        if (_overlayWindow is null || _overlayPlacementResolver is null || _settingsManager is null)
            return;

        var monitor = _overlayPlacementResolver.GetMonitorWorkAreaForOverlay(
            _overlayWindow.Left,
            _overlayWindow.Top,
            _overlayWindow.PlacementWidth,
            _overlayWindow.PlacementHeight);

        await _settingsManager.SaveOverlayPlacementAsync(
            monitor.MonitorKey,
            _overlayWindow.Left,
            _overlayWindow.Top,
            isUserDefined: true);
    }

    private void OpenSettings()
    {
        if (_settingsWindow is not null && _settingsWindow.IsVisible)
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(_settingsManager!, new SettingsActions(
            TryRegisterHotkeys: hotkeys =>
            {
                TryRegisterHotkeys(hotkeys);
                return _hotkeyManager?.FailedBindings ?? [];
            },
            RestartApp: RestartApplication,
            OpenHistory: OpenHistory,
            ClearHistory: ClearHistoryAsync,
            ResetWindow: ResetOverlayAsync,
            ApplyTextScale: scale => _overlayWindow?.SetTextScale(scale),
            CheckForUpdates: CheckForUpdateNowAsync,
            ShowTutorial: ShowTutorial,
            Version: RunningVersion().ToString(3)));
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
    }

    /// <summary>Relaunches Clarify (used to apply a new display language). Releases global hotkeys and
    /// the tray icon first so the fresh instance can re-register them, then starts a new process.</summary>
    private void RestartApplication()
    {
        var exePath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exePath))
        {
            Logger.Warn("Cannot restart: process path unavailable");
            return;
        }

        Logger.Info("Restarting to apply display language");
        _hotkeyManager?.Dispose();
        _clipboardWatcher?.Dispose();
        _trayIcon?.Dispose();
        ReleaseSingleInstance();
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exePath)
            {
                UseShellExecute = true,
                Arguments = RestartArgument
            });
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed to relaunch Clarify: {ex.Message}");
        }
        Shutdown();
    }

    /// <summary>Claims the single-instance mutex. A restart waits briefly for the old process to let
    /// go; a normal launch gives up at once. A mutex abandoned by a crashed instance counts as ours.</summary>
    private bool TryAcquireSingleInstance(bool waitForPrevious)
    {
        var mutex = new Mutex(initiallyOwned: false, InstanceMutexName);
        bool acquired;
        try
        {
            acquired = mutex.WaitOne(waitForPrevious ? TimeSpan.FromSeconds(10) : TimeSpan.Zero);
        }
        catch (AbandonedMutexException)
        {
            acquired = true;
        }

        if (!acquired)
        {
            mutex.Dispose();
            return false;
        }

        _instanceMutex = mutex;
        return true;
    }

    private void ReleaseSingleInstance()
    {
        if (_instanceMutex is null)
            return;

        try
        {
            _instanceMutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Not owned by this thread; disposing the handle still lets it go when the process exits.
        }

        _instanceMutex.Dispose();
        _instanceMutex = null;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ReleaseSingleInstance();
        base.OnExit(e);
    }

    private bool TryRegisterHotkeys(HotkeySet hotkeys)
    {
        var registered = _hotkeyManager?.RegisterBindings(hotkeys) ?? false;

        // Until a working shortcut is saved, the tray tooltip says which one is unavailable.
        var failed = _hotkeyManager?.FailedBindings ?? [];
        _unavailableHotkey = registered ? null
            : failed.Count > 0 ? string.Join(", ", failed.Select(b => b.DisplayText))
            : hotkeys.Text.DisplayText;
        if (_trayIcon is not null)
            _trayIcon.ToolTipText = DefaultTrayTooltip();
        return registered;
    }

    private void ShowTrayNotification(string message)
    {
        if (_trayIcon is null) return;
        _trayIcon.ToolTipText = string.Format(Strings.TrayPrefix, message);
        // Restore default tooltip after a delay
        Dispatcher.InvokeAsync(async () =>
        {
            await Task.Delay(10000);
            if (_trayIcon is not null)
                _trayIcon.ToolTipText = DefaultTrayTooltip();
        });
    }

    /// <summary>Explains at startup that a shortcut couldn't be registered, naming the shortcut and,
    /// when another copy of Clarify holds it, that copy's location. Offers to open Settings.</summary>
    private void ShowHotkeyConflict()
    {
        var hotkey = _unavailableHotkey ?? _settingsManager?.Hotkey.DisplayText ?? string.Empty;

        // Two of Clarify's own shortcuts are the same (say, an old explain shortcut on the new quick
        // search default): no other app is to blame.
        var failed = _hotkeyManager?.FailedBindings ?? [];
        if (failed.Count > 0 && failed.Count == (_hotkeyManager?.DuplicateBindings.Count ?? 0))
        {
            Logger.Warn($"Two shortcuts are the same: {hotkey}");
            if (MessageBox.Show(string.Format(Strings.HotkeyConflictDuplicate, hotkey), "Clarify",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                OpenSettings();
            return;
        }

        var otherCopy = FindOtherRunningCopy();
        Logger.Warn(otherCopy is null
            ? $"Hotkey {hotkey} is in use by another app"
            : $"Hotkey {hotkey} is in use by another copy of Clarify: {otherCopy}");

        var message = otherCopy is null
            ? string.Format(Strings.HotkeyConflictOtherApp, hotkey)
            : string.Format(Strings.HotkeyConflictOtherCopy, hotkey, otherCopy);
        if (MessageBox.Show(message, "Clarify", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            OpenSettings();
    }

    /// <summary>Path of another running Clarify (for example an older copy from before the
    /// single-instance lock, started from a different folder), or null if there is none.</summary>
    private static string? FindOtherRunningCopy()
    {
        using var current = System.Diagnostics.Process.GetCurrentProcess();
        string? found = null;
        foreach (var process in System.Diagnostics.Process.GetProcessesByName(current.ProcessName))
        {
            using (process)
            {
                if (found is not null || process.Id == current.Id)
                    continue;
                try
                {
                    found = process.MainModule?.FileName;
                }
                catch
                {
                    // Access denied (e.g. elevated): we still know a copy is running.
                }
                found ??= process.ProcessName + ".exe";
            }
        }
        return found;
    }

    private string DefaultTrayTooltip()
    {
        if (_unavailableHotkey is not null)
            return string.Format(Strings.TrayTooltipHotkeyUnavailable, _unavailableHotkey);

        var hotkey = _settingsManager?.Hotkey.DisplayText;
        return string.IsNullOrWhiteSpace(hotkey)
            ? Strings.TrayTooltipDefault
            : string.Format(Strings.TrayTooltipWithHotkey, hotkey);
    }

    private void ShowAbout()
    {
        var about = new AboutWindow(_settingsManager?.Hotkey.DisplayText);
        about.ShowDialog();
    }

    /// <summary>"How to use Clarify": on first run, from the tray menu and from Settings → About.
    /// A key pasted in it is saved; "another service" or "Change" in it opens Settings on the AI
    /// page. Not modal, so the answer to the sample sentence can be used while it's open.</summary>
    private void ShowTutorial()
    {
        if (_settingsManager is null) return;
        if (_tutorialWindow is { IsVisible: true })
        {
            _tutorialWindow.Activate();
            return;
        }

        var connected = string.IsNullOrWhiteSpace(_settingsManager.ApiKey) ? null : _settingsManager.Provider;
        var window = new OnboardingWindow(_settingsManager.Hotkeys, connected, SaveGuideKeyAsync);
        _tutorialWindow = window;
        window.Closed += (_, _) =>
        {
            if (_tutorialWindow == window)
                _tutorialWindow = null;
            if (window.SetUpRequested)
            {
                OpenSettings();
                _settingsWindow?.ShowAiPage();
            }
        };
        window.Show();
        window.Activate();
    }

    /// <summary>Saves a key that worked in the guide, for its service. A key already saved for
    /// another service is kept for it (as switching in Settings does), and that service's model
    /// and address are cleared so the new one's defaults apply.</summary>
    private async Task SaveGuideKeyAsync(ApiProvider provider, string key)
    {
        if (_settingsManager is null) return;
        // Settings, if open, would save its own (older) key when it closes later: close it first,
        // so that save comes before this one.
        _settingsWindow?.Close();
        await _settingsManager.UpdateAsync(s =>
        {
            var current = s.EffectiveProvider;
            if (current.Id != provider.Id)
            {
                if (!string.IsNullOrWhiteSpace(s.ApiKey))
                    s.OtherProviderKeys[current.Id] = s.ApiKey;
                s.ModelName = string.Empty;
                s.BaseUrl = string.Empty;
            }
            s.OtherProviderKeys.Remove(provider.Id);
            s.Provider = provider.Id;
            s.ApiKey = key;
        });
        Logger.Info($"Key saved from the guide for {provider.Id}");
        if (_streamingClient is not null)
        {
            _streamingClient.BaseUrl = _settingsManager.BaseUrl;
            _ = _streamingClient.WarmupAsync(_settingsManager.ApiKey);
        }
    }

    private async Task ClearHistoryAsync()
    {
        if (_historyStore is null) return;
        await _historyStore.ClearAsync();
        if (_historyWindow is not null)
            await _historyWindow.RefreshAsync();
    }

    /// <summary>"Reset window size and position" in Settings: the default size, and opening next to
    /// the selection again (not where it was last dragged).</summary>
    private async Task ResetOverlayAsync()
    {
        if (_settingsManager is null) return;
        await _settingsManager.ResetOverlayPlacementsAsync();
        await _settingsManager.UpdateAsync(s =>
        {
            s.OverlayWidth = 0;
            s.OverlayHeight = 0;
        });
        _overlayWindow?.Hide();
        _overlayWindow?.ApplySizePreferences(new OverlaySizePreferences(0, 0, _settingsManager.Settings.OverlayTextScale));
    }

    /// <summary>"Check for updates" in Settings: asks GitHub now, and shows a newer release in the
    /// tray menu as the daily check does.</summary>
    private async Task<UpdateCheckResult> CheckForUpdateNowAsync()
    {
        if (_updateChecker is null)
            return new UpdateCheckResult(false, null);
        var result = await _updateChecker.CheckWithResultAsync(RunningVersion());
        if (result.Update is { } update)
        {
            _availableUpdate = update;
            if (_updateMenuItem is not null)
            {
                _updateMenuItem.Header = string.Format(Strings.TrayUpdateAvailable, update.Tag);
                _updateMenuItem.Visibility = Visibility.Visible;
            }
        }
        return result;
    }

    private async Task ResetOverlayPositionAsync()
    {
        if (_settingsManager is null) return;

        await _settingsManager.ResetOverlayPlacementsAsync();
        ShowTrayNotification(Strings.NotifyOverlayReset);
        _overlayWindow?.Hide();
    }

    private void OpenHistory()
    {
        if (_historyWindow is not null && _historyWindow.IsVisible)
        {
            _historyWindow.Activate();
            _ = _historyWindow.RefreshAsync();
            return;
        }

        _historyWindow = new HistoryWindow(_historyStore!, _viewModel!, _settingsManager!);
        _historyWindow.Closed += (_, _) => _historyWindow = null;
        _historyWindow.Show();
    }

    private void QuitApplication()
    {
        _hotkeyManager?.Dispose();
        _clipboardWatcher?.Dispose();
        _streamingClient?.Dispose();
        _speechService?.Dispose();
        _httpClient?.Dispose();
        _trayIcon?.Dispose();
        _overlayWindow?.Close();
        _settingsWindow?.Close();
        _historyWindow?.Close();
        Shutdown();
    }
}
