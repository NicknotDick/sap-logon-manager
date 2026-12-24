using System.Drawing;
using System.Windows.Forms;
using SapLauncher.Services;

namespace SapLauncher.Services;

/// <summary>托盘图标与菜单。</summary>
public sealed class TrayService : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _show, _search, _sync, _lockItem, _exit;

    public event Action? ShowRequested;
    public event Action? SearchRequested;
    public event Action? SyncRequested;
    public event Action? LockRequested;
    public event Action? ExitRequested;

    public TrayService()
    {
        var menu = new ContextMenuStrip
        {
            ShowImageMargin = false,
            Font = new Font("Microsoft YaHei UI", 9f)
        };

        _show = new ToolStripMenuItem(Localizer.Get("App.Title")) { Font = new Font("Microsoft YaHei UI", 9f, System.Drawing.FontStyle.Bold) };
        _show.Click += (_, _) => ShowRequested?.Invoke();
        menu.Items.Add(_show);
        menu.Items.Add(new ToolStripSeparator());

        _search = new ToolStripMenuItem(Localizer.Get("Tray.Search"));
        _search.Click += (_, _) => SearchRequested?.Invoke();
        menu.Items.Add(_search);

        _sync = new ToolStripMenuItem(Localizer.Get("Btn.Sync"));
        _sync.Click += (_, _) => SyncRequested?.Invoke();
        menu.Items.Add(_sync);

        _lockItem = new ToolStripMenuItem(Localizer.Get("Tray.Lock"));
        _lockItem.Click += (_, _) => LockRequested?.Invoke();
        menu.Items.Add(_lockItem);
        menu.Items.Add(new ToolStripSeparator());

        _exit = new ToolStripMenuItem(Localizer.Get("Tray.Exit"));
        _exit.Click += (_, _) => ExitRequested?.Invoke();
        menu.Items.Add(_exit);

        Icon? icon = null;
        try
        {
            var path = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(path)) icon = Icon.ExtractAssociatedIcon(path!);
        }
        catch { }

        _icon = new NotifyIcon
        {
            Visible = true,
            Icon = icon ?? SystemIcons.Application,
            ContextMenuStrip = menu,
            Text = Localizer.Get("App.Title")
        };
        _icon.DoubleClick += (_, _) => ShowRequested?.Invoke();
    }

    /// <summary>界面语言切换后刷新托盘菜单与提示文字。</summary>
    public void UpdateTexts()
    {
        try
        {
            _show.Text = Localizer.Get("App.Title");
            _search.Text = Localizer.Get("Tray.Search");
            _sync.Text = Localizer.Get("Btn.Sync");
            _lockItem.Text = Localizer.Get("Tray.Lock");
            _exit.Text = Localizer.Get("Tray.Exit");
            _icon.Text = Localizer.Get("App.Title");
        }
        catch { }
    }

    public void ShowBalloon(string title, string text, bool warning = false)
    {
        try
        {
            _icon.BalloonTipTitle = title;
            _icon.BalloonTipText = text;
            _icon.BalloonTipIcon = warning ? ToolTipIcon.Warning : ToolTipIcon.Info;
            _icon.ShowBalloonTip(3000);
        }
        catch { }
    }

    public void Dispose()
    {
        try
        {
            _icon.Visible = false;
            _icon.Dispose();
        }
        catch { }
    }
}
