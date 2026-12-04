using System.Windows;
using System.Windows.Threading;
using NGCTelemetryAgent.Models;
using NGCTelemetryAgent.Services;
using NGCTelemetryAgent.ViewModels;
using NGCTelemetryAgent.Views;

namespace NGCTelemetryAgent;

public partial class App : System.Windows.Application
{
    private const string MutexName = @"Global\NGCTelemetryAgent_SingleInstance";
    private const string ShowEventName = @"Global\NGCTelemetryAgent_ShowWindow";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showWindowEvent;
    private CancellationTokenSource? _ipcCts;

    private LogService? _logService;
    private HardwareSensorService? _sensorService;
    private TelemetryDispatcherService? _dispatcherService;
    private DailyBackupService? _backupService;
    private AgentUpdateService? _updateService;
    private TrayIconService? _trayIconService;
    private MainViewModel? _mainViewModel;
    private MainWindow? _mainWindow;
    private DispatcherTimer? _backupScheduleTimer;
    private DateTime _lastBackupDay = DateTime.MinValue;
    private bool _isShuttingDown;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            // Signal the running instance to focus its window and exit
            try
            {
                using var evt = EventWaitHandle.OpenExisting(ShowEventName);
                evt.Set();
            }
            catch { }

            Shutdown();
            return;
        }

        _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        StartShowWindowListener();

        bool startMinimizedArg = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));

        _logService = new LogService();
        _logService.Log($"=================================================");
        _logService.Log($"Starting NGC Telemetry Agent v{AgentInfo.CurrentAssemblyVersion} (WPF)...");

        var configService = new ConfigService();
        var config = configService.LoadOrCreate();

        TaskSchedulerManager.RetireLegacyTasks(msg => _logService.Log(msg));

        _sensorService = new HardwareSensorService(msg => _logService.Log(msg));
        var collector = new TelemetryCollectorService(config, _sensorService);
        _backupService = new DailyBackupService(config, msg => _logService.Log(msg));
        _dispatcherService = new TelemetryDispatcherService(config, collector, _backupService, msg => _logService.Log(msg));
        _updateService = new AgentUpdateService(config, _backupService, startMinimizedArg, msg => _logService.Log(msg));

        _updateService.CleanupAfterUpdate();
        _updateService.RequestShutdownForUpdateAsync = ShutdownForUpdateAsync;

        _mainViewModel = new MainViewModel(
            config,
            configService,
            _logService,
            _sensorService,
            collector,
            _dispatcherService,
            _backupService,
            _updateService);

        _mainWindow = new MainWindow(_mainViewModel);

        _trayIconService = new TrayIconService(config);
        _trayIconService.OpenConsoleRequested += () => Dispatcher.BeginInvoke(ShowAndFocusMainWindow);
        _trayIconService.ForcePushRequested += () => _ = _mainViewModel.PushNowAsync();
        _trayIconService.RunBackupRequested += () => _ = _mainViewModel.RunBackupNowAsync();
        _trayIconService.CheckUpdatesRequested += () =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                ShowAndFocusMainWindow();
                _mainWindow.SelectSettingsTab();
            });
            _ = _mainViewModel.CheckForUpdatesAsync();
        };
        _trayIconService.ExitRequested += () => Dispatcher.BeginInvoke(ConfirmAndExit);

        _dispatcherService.TelemetryPushed += () =>
        {
            var last = _dispatcherService.LastSuccessfulPush;
            var err = _dispatcherService.LastPushError;
            if (last.HasValue)
                _trayIconService.UpdateTelemetryStatus($"Telemetry: Connected ({last.Value:HH:mm})");
            else if (!string.IsNullOrEmpty(err))
                _trayIconService.UpdateTelemetryStatus("Telemetry: Push Warning");
        };

        // Scheduled Daily Backup Check (every 60s)
        _backupScheduleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _backupScheduleTimer.Tick += async (_, _) =>
        {
            if (TimeSpan.TryParse(config.BackupScheduleTime, out var targetTime))
            {
                var now = DateTime.Now;
                if (now.TimeOfDay >= targetTime &&
                    now.TimeOfDay < targetTime.Add(TimeSpan.FromMinutes(2)) &&
                    _lastBackupDay.Date != now.Date)
                {
                    _lastBackupDay = now.Date;
                    _trayIconService?.UpdateBackupStatus("Backup: Running...");
                    var ok = await _backupService.RunBackupAsync(isManual: false);
                    _trayIconService?.UpdateBackupStatus(ok ? $"Backup: Success ({DateTime.Now:HH:mm})" : "Backup: Failed");
                }
            }
        };
        _backupScheduleTimer.Start();

        _dispatcherService.Start();

        if (!startMinimizedArg && !config.StartMinimized)
        {
            ShowAndFocusMainWindow();
        }
        else
        {
            _logService.Log("Agent started minimized in system tray.");
        }
    }

    private void StartShowWindowListener()
    {
        _ipcCts = new CancellationTokenSource();
        var token = _ipcCts.Token;
        Task.Run(() =>
        {
            while (!token.IsCancellationRequested && _showWindowEvent != null)
            {
                try
                {
                    if (_showWindowEvent.WaitOne(500))
                    {
                        Dispatcher.BeginInvoke(ShowAndFocusMainWindow);
                    }
                }
                catch { break; }
            }
        }, token);
    }

    private void ShowAndFocusMainWindow()
    {
        if (_mainWindow == null || _isShuttingDown) return;

        if (!_mainWindow.IsVisible)
            _mainWindow.Show();

        if (_mainWindow.WindowState == WindowState.Minimized)
            _mainWindow.WindowState = WindowState.Normal;

        _mainWindow.Activate();
        _mainWindow.Topmost = true;
        _mainWindow.Topmost = false;
        _mainWindow.Focus();

        // Refresh Vision & Versions only when user opens Monitoring Console
        _mainViewModel?.RefreshVisionAuditing();
    }

    private void ConfirmAndExit()
    {
        var result = System.Windows.MessageBox.Show(
            "Stop NGC Telemetry Agent?\nContinuous hardware monitoring and scheduled backups will be paused.",
            "Confirm Exit",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result == MessageBoxResult.Yes)
        {
            PerformCleanShutdown();
        }
    }

    private Task ShutdownForUpdateAsync()
    {
        Dispatcher.Invoke(PerformCleanShutdown);
        return Task.CompletedTask;
    }

    private void PerformCleanShutdown()
    {
        if (_isShuttingDown) return;
        _isShuttingDown = true;

        try { _backupScheduleTimer?.Stop(); } catch { }
        try { _ipcCts?.Cancel(); } catch { }
        try { _dispatcherService?.Stop(); } catch { }
        try { _mainViewModel?.Dispose(); } catch { }
        try { _sensorService?.Dispose(); } catch { }
        try { _trayIconService?.Dispose(); } catch { }
        try { _mainWindow?.ForceClose(); } catch { }
        try { _singleInstanceMutex?.ReleaseMutex(); } catch { }
        try { _singleInstanceMutex?.Dispose(); } catch { }
        try { _showWindowEvent?.Dispose(); } catch { }

        Shutdown();
    }
}
