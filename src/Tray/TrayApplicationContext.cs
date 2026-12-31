using System.Diagnostics;
using UnityTimeTracker.Services;

namespace UnityTimeTracker.Tray;

public class TrayApplicationContext : ApplicationContext
{
    private readonly TrackingService _trackingService;
    private readonly DatabaseService _dbService;
    private readonly SupabaseSyncService _syncService;
    private readonly IHost _webHost;
    private readonly NotifyIcon _notifyIcon;
    private readonly System.Windows.Forms.Timer _statusTimer;

    private ToolStripMenuItem? _statusHeaderItem;
    private ToolStripMenuItem? _pauseSubMenu;
    private ToolStripMenuItem? _resumeMenuItem;
    private ToolStripMenuItem? _startWithWindowsItem;

    private bool _lastTrackingState;
    private bool _lastPausedState;

    public TrayApplicationContext(TrackingService trackingService, DatabaseService dbService, SupabaseSyncService syncService, IHost webHost)
    {
        _trackingService = trackingService;
        _dbService = dbService;
        _syncService = syncService;
        _webHost = webHost;

        _notifyIcon = new NotifyIcon
        {
            Visible = true,
            Text = "TickRate"
        };

        _notifyIcon.Icon = TrayIconGenerator.GenerateTrayIcon(isTracking: false, isPaused: false);
        _notifyIcon.DoubleClick += (s, e) => OpenDashboard();

        BuildContextMenu();

        _statusTimer = new System.Windows.Forms.Timer
        {
            Interval = 3000
        };
        _statusTimer.Tick += (s, e) => UpdateTrayState();
        _statusTimer.Start();

        UpdateTrayState();
    }

    private void BuildContextMenu()
    {
        var contextMenu = new ContextMenuStrip
        {
            Renderer = new MeridianMenuRenderer(),
            ShowImageMargin = false,
            ShowCheckMargin = true,
            BackColor = Color.FromArgb(22, 22, 20),
            ForeColor = Color.FromArgb(239, 237, 231)
        };
        contextMenu.Opening += (s, e) => RefreshContextMenuItems();

        _statusHeaderItem = new ToolStripMenuItem("Status: Initializing...")
        {
            Enabled = false,
            Font = new Font(contextMenu.Font, FontStyle.Bold)
        };
        contextMenu.Items.Add(_statusHeaderItem);
        contextMenu.Items.Add(new ToolStripSeparator());

        var openItem = new ToolStripMenuItem("Open Dashboard", null, (s, e) => OpenDashboard())
        {
            Font = new Font(contextMenu.Font, FontStyle.Bold)
        };
        contextMenu.Items.Add(openItem);

        _pauseSubMenu = new ToolStripMenuItem("Pause Tracking");
        _pauseSubMenu.DropDownItems.Add("For 15 Minutes", null, (s, e) => _trackingService.Pause(TimeSpan.FromMinutes(15)));
        _pauseSubMenu.DropDownItems.Add("For 1 Hour", null, (s, e) => _trackingService.Pause(TimeSpan.FromHours(1)));
        _pauseSubMenu.DropDownItems.Add("Until Resumed", null, (s, e) => _trackingService.Pause(null));
        contextMenu.Items.Add(_pauseSubMenu);

        _resumeMenuItem = new ToolStripMenuItem("Resume Tracking", null, (s, e) => _trackingService.Resume())
        {
            Visible = false
        };
        contextMenu.Items.Add(_resumeMenuItem);

        _startWithWindowsItem = new ToolStripMenuItem("Start with Windows", null, (s, e) => ToggleStartWithWindows())
        {
            CheckOnClick = false,
            Checked = StartupManager.IsStartWithWindowsEnabled()
        };
        contextMenu.Items.Add(_startWithWindowsItem);

        contextMenu.Items.Add(new ToolStripSeparator());

        var exitItem = new ToolStripMenuItem("Exit", null, (s, e) => ExitApplication());
        contextMenu.Items.Add(exitItem);

        _notifyIcon.ContextMenuStrip = contextMenu;
    }

    private void RefreshContextMenuItems()
    {
        var status = _trackingService.GetStatus();

        if (_statusHeaderItem != null)
        {
            if (status.IsPaused)
            {
                if (status.PauseRemainingSeconds > 0)
                {
                    int mins = (status.PauseRemainingSeconds + 59) / 60;
                    _statusHeaderItem.Text = $"Status: Paused ({mins}m remaining)";
                }
                else
                {
                    _statusHeaderItem.Text = "Status: Paused (Until Resumed)";
                }
            }
            else if (status.IsTracking && status.TrackingTier == 1 && status.ActiveProject != null)
            {
                long todaySec = status.TodayActiveSeconds;
                long hours = todaySec / 3600;
                long mins = (todaySec % 3600) / 60;
                _statusHeaderItem.Text = $"Tracking: {status.ActiveProject.DisplayName} ({hours:D2}h {mins:D2}m today)";
            }
            else if (!string.IsNullOrEmpty(status.StandaloneAppName) &&
                     !string.IsNullOrEmpty(status.LiveStatusText) &&
                     status.LiveStatusText != "Idle")
            {
                long todaySec = status.TodayActiveSeconds;
                long hours = todaySec / 3600;
                long mins = (todaySec % 3600) / 60;
                string filePart = !string.IsNullOrEmpty(status.DetailLabel) ? $" - {status.DetailLabel}" : "";
                _statusHeaderItem.Text = $"Working: {status.StandaloneAppName}{filePart} ({hours:D2}h {mins:D2}m today)";
            }
            else
            {
                _statusHeaderItem.Text = "Status: Idle / Waiting for Game Engine or Creative App";
            }
        }

        if (_pauseSubMenu != null && _resumeMenuItem != null)
        {
            _pauseSubMenu.Visible = !status.IsPaused;
            _resumeMenuItem.Visible = status.IsPaused;
        }

        if (_startWithWindowsItem != null)
        {
            _startWithWindowsItem.Checked = StartupManager.IsStartWithWindowsEnabled();
        }
    }

    private void UpdateTrayState()
    {
        var status = _trackingService.GetStatus();

        bool isWorking = status.IsTracking ||
                         (!status.IsPaused &&
                          !string.IsNullOrEmpty(status.LiveStatusText) &&
                          status.LiveStatusText != "Idle");

        if (isWorking != _lastTrackingState || status.IsPaused != _lastPausedState)
        {
            _lastTrackingState = isWorking;
            _lastPausedState = status.IsPaused;

            var oldIcon = _notifyIcon.Icon;
            _notifyIcon.Icon = TrayIconGenerator.GenerateTrayIcon(isWorking, status.IsPaused);
            oldIcon?.Dispose();
        }

        string tooltip;
        if (status.IsPaused)
        {
            tooltip = "TickRate • Paused";
        }
        else if (status.IsTracking && status.TrackingTier == 1 && status.ActiveProject != null)
        {
            long dur = status.SessionDurationSeconds;
            long h = dur / 3600;
            long m = (dur % 3600) / 60;
            tooltip = $"TickRate • {status.ActiveProject.DisplayName} ({h}h {m}m)";
        }
        else if (isWorking && !string.IsNullOrEmpty(status.StandaloneAppName))
        {
            long dur = status.SessionDurationSeconds;
            long h = dur / 3600;
            long m = (dur % 3600) / 60;
            tooltip = $"TickRate • Working: {status.StandaloneAppName} ({h}h {m}m)";
        }
        else
        {
            tooltip = "TickRate • Idle";
        }

        // NotifyIcon text limit is 63 chars in Win32
        if (tooltip.Length > 63)
        {
            tooltip = tooltip.Substring(0, 60) + "...";
        }
        _notifyIcon.Text = tooltip;
    }

    private void ToggleStartWithWindows()
    {
        bool currentState = StartupManager.IsStartWithWindowsEnabled();
        bool newState = !currentState;
        if (StartupManager.SetStartWithWindows(newState))
        {
            _dbService.SetSetting("StartWithWindows", newState ? "true" : "false");
            if (_startWithWindowsItem != null)
            {
                _startWithWindowsItem.Checked = newState;
            }
        }
    }

    private static void OpenDashboard()
    {
        try
        {
            Process.Start(new ProcessStartInfo("http://localhost:5142") { UseShellExecute = true });
        }
        catch { }
    }

    public void RequestExit()
    {
        try
        {
            if (_notifyIcon.ContextMenuStrip?.InvokeRequired == true)
            {
                _notifyIcon.ContextMenuStrip.BeginInvoke(ExitApplication);
            }
            else
            {
                ExitApplication();
            }
        }
        catch
        {
            Application.Exit();
        }
    }

    private void ExitApplication()
    {
        _statusTimer.Stop();
        _statusTimer.Dispose();

        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();

        _trackingService.StopAndFlush();
        _syncService.Stop();

        Task.Run(async () =>
        {
            try
            {
                await _webHost.StopAsync(TimeSpan.FromSeconds(2));
            }
            catch { }
            finally
            {
                Application.Exit();
            }
        });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _statusTimer.Dispose();
            _notifyIcon.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed class MeridianMenuRenderer : ToolStripProfessionalRenderer
    {
        public MeridianMenuRenderer() : base(new MeridianColorTable()) { }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled
                ? (e.Item.Selected ? Color.FromArgb(222, 146, 89) : Color.FromArgb(239, 237, 231))
                : Color.FromArgb(111, 107, 99);
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var g = e.Graphics;
            var rect = e.ImageRectangle;
            using var bgBrush = new SolidBrush(Color.FromArgb(32, 32, 29));
            using var borderPen = new Pen(Color.FromArgb(222, 146, 89), 1f);
            g.FillRectangle(bgBrush, rect);
            g.DrawRectangle(borderPen, rect.X, rect.Y, rect.Width - 1, rect.Height - 1);

            using var checkPen = new Pen(Color.FromArgb(107, 196, 150), 2f);
            g.DrawLines(checkPen, new[]
            {
                new Point(rect.X + 3, rect.Y + rect.Height / 2),
                new Point(rect.X + rect.Width / 2 - 1, rect.Bottom - 4),
                new Point(rect.Right - 3, rect.Y + 4)
            });
        }
    }

    private sealed class MeridianColorTable : ProfessionalColorTable
    {
        private static readonly Color Rail = Color.FromArgb(22, 22, 20);
        private static readonly Color Hover = Color.FromArgb(38, 37, 34);
        private static readonly Color Border = Color.FromArgb(52, 50, 46);

        public override Color ToolStripDropDownBackground => Rail;
        public override Color MenuBorder => Border;
        public override Color MenuItemBorder => Border;
        public override Color MenuItemSelected => Hover;
        public override Color MenuItemSelectedGradientBegin => Hover;
        public override Color MenuItemSelectedGradientEnd => Hover;
        public override Color ImageMarginGradientBegin => Rail;
        public override Color ImageMarginGradientMiddle => Rail;
        public override Color ImageMarginGradientEnd => Rail;
        public override Color SeparatorDark => Border;
        public override Color SeparatorLight => Border;
    }
}
