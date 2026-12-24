using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using SapLauncher.Services;

namespace SapLauncher.Models;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}

public enum ConnKind
{
    Direct,
    Router,
    LoadBalanced
}

public enum EnvKind
{
    Unknown,
    Dev,
    Qas,
    Prd
}

public enum ProbeState
{
    Unknown,
    Probing,
    Online,
    Offline
}

/// <summary>一个 SAP 连接条目。非敏感字段持久化在 manifest.json。</summary>
public class SapSystem : ObservableObject
{
    private string _name = "";
    private string _sid = "";
    private string _host = "";
    private string _router = "";
    private string _messageServer = "";
    private string _group = "";
    private string _alias = "";
    private string _lastClient = "";
    private bool _favorite;
    private bool _isStale;
    private bool _isNew;
    private bool _isSelected;
    private int _loginCount;
    private DateTime? _lastLogin;
    private EnvKind _env = EnvKind.Unknown;
    private ProbeState _probe = ProbeState.Unknown;
    private int _probeLatency;
    private int _port = 3200;

    public string Uuid { get; set; } = "";
    public string Name { get => _name; set => Set(ref _name, value); }
    public string Sid { get => _sid; set => Set(ref _sid, value); }
    public string Host { get => _host; set { if (Set(ref _host, value)) OnPropertyChanged(nameof(ConnectionText)); } }
    public int Port { get => _port; set { if (Set(ref _port, value)) OnPropertyChanged(nameof(ConnectionText)); } }
    public string Router { get => _router; set { if (Set(ref _router, value)) { OnPropertyChanged(nameof(ConnectionText)); OnPropertyChanged(nameof(IsRouter)); } } }
    public string MessageServer { get => _messageServer; set { if (Set(ref _messageServer, value)) OnPropertyChanged(nameof(ConnectionText)); } }
    public string Memo { get; set; } = "";
    public ConnKind Kind { get; set; } = ConnKind.Direct;
    public bool IsLocal { get; set; }
    public int SortOrder { get; set; }

    /// <summary>项目分组名称（用户自定义）。</summary>
    public string Group { get => _group; set => Set(ref _group, value); }
    public string Alias { get => _alias; set { if (Set(ref _alias, value)) OnPropertyChanged(nameof(DisplayName)); } }
    public bool Favorite { get => _favorite; set => Set(ref _favorite, value); }
    public EnvKind Env { get => _env; set { if (Set(ref _env, value)) { OnPropertyChanged(nameof(EnvLabel)); OnPropertyChanged(nameof(IsProduction)); } } }
    public bool EnvManual { get; set; }
    public bool IsStale { get => _isStale; set { if (Set(ref _isStale, value)) OnPropertyChanged(nameof(IsDimmed)); } }
    public bool IsNew { get => _isNew; set => Set(ref _isNew, value); }
    public int LoginCount { get => _loginCount; set { if (Set(ref _loginCount, value)) OnPropertyChanged(nameof(LoginText)); } }
    public DateTime? LastLogin { get => _lastLogin; set { if (Set(ref _lastLogin, value)) OnPropertyChanged(nameof(LoginText)); } }
    public string LastClient
    {
        get => _lastClient;
        set { if (Set(ref _lastClient, value)) { OnPropertyChanged(nameof(ClientText)); OnPropertyChanged(nameof(SidClientText)); } }
    }

    /// <summary>登录方式覆盖：Auto=默认 .sap 链 / CmdPw=命令行带密码 / SapOnly=交给 SAP 自己管密码。</summary>
    public string LoginMethod { get; set; } = "Auto";

    /// <summary>
    /// 是否在自动登录时直达事务码。关闭时 .sap 不带 OK 代码，可避免 SAP 的
    /// 「快捷方式文件安全性」确认框（该确认每次登录都会弹）。
    /// </summary>
    public bool DirectTcode { get; set; }
    public List<string> Scripts { get; set; } = new();

    /// <summary>
    /// 该连接下曾经「成功登录」过的客户端编号（与凭据库是否保存过账号无关）。
    /// 每次登录成功后把本次客户端去重记入；用于编辑器只展示真正登录过的客户端。
    /// </summary>
    public List<string> LoggedInClients { get; set; } = new();

    /// <summary>当前默认账号名（仅界面显示，来自加密库，不持久化）。</summary>
    [JsonIgnore] public string DefaultUser { get; set; } = "";

    [JsonIgnore] public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
    [JsonIgnore] public ProbeState Probe { get => _probe; set => Set(ref _probe, value); }
    [JsonIgnore] public int ProbeLatency { get => _probeLatency; set => Set(ref _probeLatency, value); }
    [JsonIgnore] public bool IsRouter => !string.IsNullOrWhiteSpace(Router);
    [JsonIgnore] public bool IsProduction => Env == EnvKind.Prd;
    [JsonIgnore] public bool IsDimmed => IsStale;
    [JsonIgnore] public string DisplayName => string.IsNullOrWhiteSpace(Alias) ? Name : Alias;

    [JsonIgnore]
    public string EnvLabel => Env switch
    {
        EnvKind.Dev => "DEV",
        EnvKind.Qas => "QAS",
        EnvKind.Prd => "PRD",
        _ => "SYS"
    };

    [JsonIgnore]
    public string ConnectionText => Kind switch
    {
        ConnKind.LoadBalanced => string.Format(Localizer.Get("Row.Connection.LoadBalanced"), MessageServer),
        ConnKind.Router when IsRouter => string.Format(Localizer.Get("Row.Connection.Router"), $"{Host}:{Port}"),
        _ => $"{Host}:{Port}"
    };

    /// <summary>实例编号（端口 - 3200，如 3200 → 00）；非标准端口时原样显示端口。</summary>
    [JsonIgnore]
    public string InstanceNumber => Port is >= 3200 and < 3300 ? (Port - 3200).ToString("00") : Port.ToString();

    /// <summary>
    /// 三维唯一键：应用服务器 + 实例编号 + 系统标识（SID），如 <c>192.0.2.10:00:DQ1</c>。
    /// SID 在同一台机器上可以重复（实测两个 DQ1：演示系统A / DEMO_QAS），
    /// 显示名也可能被改写，只有这三个维度组合起来才能唯一确定连接目标。
    /// 所有登录路径（.sap 的 GuiParm、sapshcut 命令行 -guiparm）都按此键锁定端点。
    /// </summary>
    [JsonIgnore]
    public string ConnKey
    {
        get
        {
            var server = (Kind == ConnKind.LoadBalanced ? MessageServer : Host) ?? "";
            return $"{server.Trim().ToLowerInvariant()}:{InstanceNumber}:{(Sid ?? "").Trim().ToUpperInvariant()}";
        }
    }

    [JsonIgnore]
    public string SidClientText => string.IsNullOrWhiteSpace(LastClient) ? Sid : $"{Sid} · {LastClient}";

    /// <summary>列表右侧显示的客户端（未记录过则显示占位符）。</summary>
    [JsonIgnore]
    public string ClientText => string.IsNullOrWhiteSpace(LastClient) ? "—" : LastClient;

    [JsonIgnore]
    public string LoginText => LastLogin is null
        ? Localizer.Get("Row.NeverLogin")
        : string.Format(Localizer.Get("Row.LastLoginFmt"), LastLogin.Value, LoginCount);

    /// <summary>切换界面语言后刷新本地化派生文本。</summary>
    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(LoginText));
        OnPropertyChanged(nameof(ConnectionText));
        OnPropertyChanged(nameof(AccountLine));
        OnPropertyChanged(nameof(Tooltip));
    }

    /// <summary>账号附加段（无默认账号时为空，用于行内显示）。</summary>
    [JsonIgnore]
    public string AccountLine => string.IsNullOrWhiteSpace(DefaultUser) ? "" : " · " + DefaultUser;

    [JsonIgnore]
    public string Tooltip =>
        DisplayName + "\n" + string.Format(Localizer.Get("Row.TipFields"), Sid, ConnectionText,
            IsRouter ? Router : Localizer.Get("Row.None"),
            string.IsNullOrWhiteSpace(Memo) ? Localizer.Get("Row.None") : Memo);
}

/// <summary>凭据（仅存在于加密库中）。</summary>
/// <summary>凭据（仅存在于加密库中）。同一「系统 + 客户端」可保存任意多个账号，客户端数量亦不设上限。</summary>
public class Credential
{
    public string SystemUuid { get; set; } = "";
    public string Client { get; set; } = "";
    public string User { get; set; } = "";
    /// <summary>账号对应的真实姓名（可选），用于界面更友好地显示。</summary>
    public string DisplayName { get; set; } = "";
    public string Password { get; set; } = "";

    /// <summary>是否默认账号：未指定账号登录时使用它。</summary>
    public bool IsDefault { get; set; }

    public bool Remember { get; set; }
    public string Language { get; set; } = "ZH";
    public string Tcode { get; set; } = "";
    public string LogonGroup { get; set; } = "";
    public DateTime UpdatedAt { get; set; } = DateTime.Now;

    /// <summary>界面显示：「姓名 (账号)」，无姓名时仅显示账号。</summary>
    [JsonIgnore] public string Display => string.IsNullOrWhiteSpace(DisplayName) ? User : $"{DisplayName} ({User})";

    [JsonIgnore] public string Key => MakeKey(SystemUuid, Client, User);
    public static string MakeKey(string uuid, string client, string user) => uuid + "|" + client + "|" + user;

    /// <summary>深拷贝（逐字段），避免手写克隆漏字段导致数据丢失（如姓名）。</summary>
    public Credential Clone() => (Credential)MemberwiseClone();
}

public class VaultPayload
{
    public List<Credential> Items { get; set; } = new();
}

public class GroupDef
{
    public string Name { get; set; } = "";
    public int SortOrder { get; set; }
}

public class ScriptDef
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string FileName { get; set; } = "";
    public string Description { get; set; } = "";
}

public class AppSettings
{
    public string Theme { get; set; } = "Dark";
    public string Language { get; set; } = "zh-CN";
    public bool RememberMasterKey { get; set; }
    /// <summary>
    /// 凭据库是否启用了主密码保护。
    /// true = 启用（打开需输入主密码）；false = 未启用（打开即用，仅受 Windows 账户与文件权限保护）；
    /// null = 未知（老版本数据），启动时自动探测一次并写回。
    /// </summary>
    public bool? MasterPasswordRequired { get; set; }
    /// <summary>启用后用 Windows Hello（PIN/指纹/面容）验证代替手输主密码解锁。</summary>
    public bool UseWindowsHello { get; set; }
    /// <summary>闲置自动锁定（分钟），0 表示不锁定。默认 0：登录器常驻可用，无需反复解锁。</summary>
    public int IdleLockMinutes { get; set; } = 0;
    public bool StartWithWindows { get; set; } = true;
    public bool MinimizeToTray { get; set; } = true;
    public bool ConfirmProduction { get; set; } = true;
    public bool SkipUnreachableInBatch { get; set; } = true;
    /// <summary>
    /// 是否允许密码出现在 sapshcut 命令行。默认开启：登录更直接、不依赖弹框自动填表。
    /// 密码会短暂出现在 sapshcut 进程命令行里（进程列表可见），安全性弱于「.sap 定位 +
    /// 登录框自动填表」主路径；对安全性要求高的环境可关闭，改走弹框自动填表。
    /// </summary>
    public bool AllowPasswordOnCommandLine { get; set; } = true;

    /// <summary>
    /// SAP 弹出「快捷方式 - 登录」对话框时，是否用凭据库里的密码自动填充并点击登录。
    /// 仅当窗口属于 SAP 安装目录下的进程、且标题里的 SID/客户端与本次登录目标一致时才动；
    /// 一次登录最多回填 1 次，避免密码被拒后反复重试导致账号锁定。
    /// </summary>
    public bool AutoFillLogonDialog { get; set; } = true;

    public int BatchIntervalSeconds { get; set; } = 3;
    public string Hotkey { get; set; } = "Ctrl+Alt+S";
    public string SortMode { get; set; } = "Recent";
    public string DefaultClient { get; set; } = "100";

    /// <summary>
    /// 手动指定的 SAP GUI 安装目录（含 saplogon.exe / sapshcut.exe）。
    /// 留空表示自动探测；自动探测失败时可在设置页指定。
    /// </summary>
    public string GuiDir { get; set; } = "";
    public bool ShowNewBadge { get; set; } = true;
    public DateTime? LastSyncUtc { get; set; }
    public string WorkDir { get; set; } = @"C:\SAPWorkDir";
    public bool SeenSecurityNotice { get; set; }
    public bool ReuseSession { get; set; } = true;

    /// <summary>界面布局模式：Full=完整模式（A），Compact=竖向精简模式（D）。</summary>
    public string UiMode { get; set; } = "Compact";

    /// <summary>下次启动是否直接进入竖向精简模式（与当前会话窗口模式 UiMode 解耦）。</summary>
    public bool StartCompact { get; set; } = true;
    /// <summary>竖向精简模式下，窗口靠近屏幕左/右边缘时自动缩进为窄条（默认开启）。</summary>
    public bool EdgeDockEnabled { get; set; } = true;
    /// <summary>贴边缩进停靠侧：Right=右边缘，Left=左边缘。</summary>
    public string DockEdge { get; set; } = "Right";
}

/// <summary>全局最近一次成功登录的参数快照（仅存账号名，不含密码）。</summary>
public class LastLogonInfo
{
    public string SystemUuid { get; set; } = "";
    public string Client { get; set; } = "";
    public string User { get; set; } = "";
    public string Language { get; set; } = "ZH";
    public DateTime At { get; set; }
}

/// <summary>manifest.json 根对象（不含任何密钥）。</summary>
public class ManifestData
{
    public int Version { get; set; } = 1;
    public List<SapSystem> Systems { get; set; } = new();
    public List<GroupDef> Groups { get; set; } = new();
    public List<ScriptDef> Scripts { get; set; } = new();
    public AppSettings Settings { get; set; } = new();
    /// <summary>全局最近一次登录参数，用于前台「上次登录客户端」一键登录。</summary>
    public LastLogonInfo? LastLogon { get; set; }
}

public class SyncResult
{
    public int Added { get; set; }
    public int Updated { get; set; }
    public int Renamed { get; set; }
    public int Stale { get; set; }
    public int Revived { get; set; }
    public int Total { get; set; }
    public long ElapsedMs { get; set; }
    public bool Failed { get; set; }
    public string? Error { get; set; }
    public List<string> Details { get; } = new();

    public string Summary => Failed
        ? string.Format(Localizer.Get("Sync.Failed"), Error)
        : string.Format(Localizer.Get("Sync.Summary"), Added, Updated)
          + (Renamed > 0 ? string.Format(Localizer.Get("Sync.Renamed"), Renamed) : "")
          + (Stale > 0 ? string.Format(Localizer.Get("Sync.Stale"), Stale) : "")
          + string.Format(Localizer.Get("Sync.Total"), Total, ElapsedMs);
}

public enum LaunchOutcome
{
    Success,
    LaunchedWithoutProof,
    NeedsManualLogin,
    Failed
}

public class LaunchResult
{
    public LaunchOutcome Outcome { get; set; }
    public string Level { get; set; } = "";
    public string Message { get; set; } = "";
}

public class LandscapeEntry
{
    public string Uuid { get; set; } = "";
    public string Name { get; set; } = "";
    public string Sid { get; set; } = "";
    public string Host { get; set; } = "";
    public int Port { get; set; } = 3200;
    public string Router { get; set; } = "";
    public string MessageServer { get; set; } = "";
    public string Memo { get; set; } = "";
    public ConnKind Kind { get; set; } = ConnKind.Direct;
    public int Order { get; set; }
    public string SourceFile { get; set; } = "";
}

public class LandscapeScanResult
{
    public List<LandscapeEntry> Entries { get; } = new();
    public List<string> Sources { get; } = new();
    public List<string> Warnings { get; } = new();
}
