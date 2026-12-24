using SapLauncher.Models;

namespace SapLauncher.Services;

/// <summary>
/// 全局「上次登录客户端」快照服务：记录最近一次成功登录的
/// 系统 + 客户端 + 账号 + 语言，并解析为一键登录所需的完整参数。
/// 仅保存账号名，密码始终留在加密凭据库中。
/// </summary>
public static class LastLogonService
{
    /// <summary>登录成功后调用：写入全局最近一次登录参数并落盘。</summary>
    public static void Record(SapSystem system, Credential? cred, string client, string language)
    {
        var data = AppServices.Manifest.Data;
        data.LastLogon = new LastLogonInfo
        {
            SystemUuid = system.Uuid,
            Client = client ?? "",
            User = cred?.User ?? "",
            Language = string.IsNullOrWhiteSpace(language) ? "ZH" : language.Trim().ToUpperInvariant(),
            At = DateTime.Now
        };
        AppServices.Manifest.Save();
    }

    /// <summary>取当前快照（界面展示用，无快照返回 null）。</summary>
    public static LastLogonInfo? Snapshot => AppServices.Manifest.Data.LastLogon;

    /// <summary>
    /// 解析快照为一键登录参数。
    /// 系统已删除、凭据库未解锁、或对应账号密码不存在时返回 null（前台入口置灰）。
    /// </summary>
    public static (SapSystem System, Credential Cred, string Client, string Language)? Resolve()
    {
        var last = Snapshot;
        if (last is null || string.IsNullOrWhiteSpace(last.SystemUuid)) return null;

        var system = AppServices.Manifest.Data.Systems
            .FirstOrDefault(s => string.Equals(s.Uuid, last.SystemUuid, StringComparison.Ordinal));
        if (system is null) return null;

        // 凭据库未解锁时无法直接取密码；主窗口会先 EnsureUnlocked 再重试
        if (!AppServices.Vault.IsUnlocked) return null;

        var cred = AppServices.Vault.GetByUser(last.SystemUuid, last.Client, last.User);
        if (cred is null || string.IsNullOrEmpty(cred.Password)) return null;

        var lang = string.IsNullOrWhiteSpace(last.Language) ? "ZH" : last.Language;
        return (system, cred, last.Client, lang);
    }

    /// <summary>
    /// 快照是否指向一个仍存在的系统（用于按钮启用状态）。
    /// 凭据库锁定不算无效：点击时先解锁再解析。
    /// </summary>
    public static bool HasValidTarget
    {
        get
        {
            var last = Snapshot;
            if (last is null || string.IsNullOrWhiteSpace(last.SystemUuid)) return false;
            return AppServices.Manifest.Data.Systems
                .Any(s => string.Equals(s.Uuid, last.SystemUuid, StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// 前台展示文本：系统名 · 客户端 · 账号 · 语言 · 上次时间；
    /// 无快照时返回空串。
    /// </summary>
    public static string Describe()
    {
        var last = Snapshot;
        if (last is null) return "";
        var system = AppServices.Manifest.Data.Systems
            .FirstOrDefault(s => string.Equals(s.Uuid, last.SystemUuid, StringComparison.Ordinal));
        var name = system?.DisplayName ?? Localizer.Get("LastLogon.DeletedSystem");
        var who = FormatAccount(last);
        var user = string.IsNullOrWhiteSpace(who) ? "" : " · " + who;
        var clientLabel = Localizer.Get("LastLogon.ClientLabel");
        var lastLabel = Localizer.Get("LastLogon.LastLabel");
        return $"{name} · {clientLabel} {last.Client}{user} · {last.Language} · {lastLabel} {last.At:MM-dd HH:mm}";
    }

    /// <summary>
    /// 上次登录账号显示：「姓名(账号)」；凭据中未填写姓名时仅显示账号。
    /// 凭据库未解锁或无对应凭据时回退为快照里的账号。
    /// </summary>
    public static string FormatAccount(LastLogonInfo last)
    {
        var user = (last.User ?? "").Trim();
        if (user.Length == 0) return "";
        var realName = "";
        if (AppServices.Vault.IsUnlocked)
            realName = AppServices.Vault.GetByUser(last.SystemUuid, last.Client, last.User)?.DisplayName ?? "";
        return FormatAccount(user, realName);
    }

    /// <summary>账号显示规则（纯函数）：「姓名(账号)」；无姓名时仅账号。</summary>
    public static string FormatAccount(string user, string? realName)
    {
        user = (user ?? "").Trim();
        realName = (realName ?? "").Trim();
        if (user.Length == 0) return "";
        return realName.Length == 0 ? user : $"{realName}({user})";
    }
}
