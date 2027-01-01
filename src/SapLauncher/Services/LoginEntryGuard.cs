namespace SapLauncher.Services;

/// <summary>
/// 登录入口「同手势重复投递」去重：只吞掉同一系统 150ms 内重复进入的登录请求。
/// 这不是排队、也不是点击冷却——超过窗口的每一次点击都会立即发起登录，仍支持
/// 用户有意连续登录同一系统的多个会话。仅用于挡住一次输入经多个事件入口重复触发
/// （例如右键菜单预览按下 + Click 同时进入），避免一次点击发出两个 sapshcut。
/// </summary>
public sealed class LoginEntryGuard
{
    /// <summary>同手势去重窗口（毫秒）。人手连点不会短于此值；SAP Logon 单实例串行也远慢于此值。</summary>
    public const int WindowMs = 150;

    private readonly Dictionary<string, long> _last = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    /// <summary>返回 true 表示本次为重复入口，应直接忽略；false 表示立即登录。</summary>
    public bool ShouldIgnore(string? systemKey)
        => ShouldIgnore(systemKey, Environment.TickCount64, _last, _gate);

    /// <summary>纯函数判定，便于自检覆盖边界；返回 true 表示忽略。</summary>
    internal static bool ShouldIgnore(string? systemKey, long nowMs, Dictionary<string, long> state,
        object gate, int windowMs = WindowMs)
    {
        if (string.IsNullOrEmpty(systemKey)) return false;
        lock (gate)
        {
            if (state.TryGetValue(systemKey, out var prev) && nowMs - prev >= 0 && nowMs - prev < windowMs)
                return true;
            state[systemKey] = nowMs;
            return false;
        }
    }
}
