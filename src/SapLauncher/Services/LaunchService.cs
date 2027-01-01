using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using SapLauncher.Interop;
using SapLauncher.Models;

namespace SapLauncher.Services;

/// <summary>
/// 启动 SAP GUI 并自动登录。
/// 依据本机取证结论设计降级链（sapshcut 为 GUI 子系统，退出码不可靠，统一用「会话窗口」判定）：
///   L0  临时 .sap + sapshcut -open          —— 密码不进命令行（首选）
///   L0b 临时 .sap 交给 shell 关联启动        —— -open 不可用时
///   L1  sapshcut -sysname -pw               —— 需用户显式允许（密码出现在命令行）
///   L2  sapshcut -system + -guiparm -pw     —— landscape 描述失配时
///   L3  saplogon /SHORTCUT（不带密码）      —— 由 SAP 自己弹密码框
///   L4  仅启动 saplogon                     —— 手动选择
///
/// 成功判定必须同时覆盖三种情况，否则会误判失败并降级到 L3（丢掉密码弹登录框）：
///   1) 新开出会话窗口            —— 句柄此前不存在
///   2) 会话已存在但被复用        —— 窗口被激活到前台，标题含 SID
///   3) 原本没有该 SID 的会话     —— 轮询中出现标题含 SID 的会话窗口
/// </summary>
public sealed class LaunchService
{
    /// <summary>-pw 静默登录等待上限。本机历史成功 p90≈2.06s、max≈2.44s，留 2 倍余量。</summary>
    private const int SilentPwTimeoutMs = 5000;
    /// <summary>不带 -pw 的守护填框路径等待上限。本机历史成功 p90≈5.15s；多次登录确认框出现时会自动顺延。</summary>
    private const int GuardFillTimeoutMs = 12000;

    private SapGuiInfo _gui;

    public LaunchService(SapGuiInfo gui) => _gui = gui;

    public SapGuiInfo Gui => _gui;

    public void Refresh() => _gui = SapGuiLocator.Locate(AppServices.Settings.GuiDir);

    /// <summary>会话窗口标题是否对应指定 SID（实测标题形如 "SAP PRD (1)"、"General Table Display DQ1 (1)"）。</summary>
    public static bool TitleMatchesSid(string? title, string? sid)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(sid)) return false;
        return Regex.IsMatch(title, $@"\b{Regex.Escape(sid.Trim())}\b", RegexOptions.IgnoreCase);
    }

    public async Task<LaunchResult> LaunchAsync(SapSystem system, Credential? credential, AppSettings settings,
        string client, string language, string? logonGroup, CancellationToken ct = default,
        IReadOnlyList<SapSystem>? siblings = null)
    {
        if (!_gui.IsInstalled || string.IsNullOrWhiteSpace(_gui.SapLogonPath))
            return new LaunchResult
            {
                Outcome = LaunchOutcome.Failed,
                Level = "L-1",
                Message = "未检测到 SAP GUI，请先安装 SAP GUI for Windows"
            };

        ct.ThrowIfCancellationRequested();

        var clientText = string.IsNullOrWhiteSpace(client) ? settings.DefaultClient : client;
        var lang = string.IsNullOrWhiteSpace(language) ? "ZH" : language;

        // 登录弹框守护：SAP 7.40+ 已废弃 .sap 里的密码字段，走 .sap 必然弹登录框。
        // 这里在等待会话期间接管该弹框，回填密码并点登录（单次登录最多 1 次）。
        // displayName 必须传入：.sap 启动的登录框标题是 SAP Logon 显示名（如 "DEMO PRD"），
        // 不含 SID/客户端，guard 只能靠显示名匹配。遗漏此参数会导致 .sap 路径永远无法自动填密码。
        // 用命名参数显式写出，避免日后又漏掉这个可选参数。
        var guard = settings.AutoFillLogonDialog && !string.IsNullOrEmpty(credential?.Password)
            ? new LogonDialogGuard(
                sid: system.Sid,
                client: clientText,
                user: credential!.User,
                password: credential.Password,
                trustedDirs: TrustedSapDirs(),
                displayName: system.Name)
            : null;

        // SID 是否唯一。重名 SID（本机有 2 个 DD1、2 个 DQ1）用 -system=<SID> 启动会随机
        // 落到另一套系统；这类系统必须以三元组（-system + -guiparm）钉死端点。
        // 注意：漏传 siblings 时必须判为「不唯一」走钉端点分支——绝不能默认唯一，
        // 那会丢掉 guiparm 锁定（实测演示系统A 被连成 DEMO_QAS）。
        var sidUnique = IsSidUnique(siblings, system);

        // 启动前快照：句柄集合 + 是否已有该 SID 的会话（复用场景判定用）
        var beforeHandles = NativeMethods.GetSessionWindows().Select(w => w.handle).ToHashSet();
        var beforeDlgHandles = NativeMethods.GetVisibleDialogWindows().Select(d => d.handle).ToHashSet();
        if (guard is not null)
            foreach (var h in beforeDlgHandles) guard.IgnoreHandles.Add(h.ToInt64());
        var hadSessionForSid = NativeMethods.GetSessionWindows()
            .Any(w => TitleMatchesSid(w.title, system.Sid));

        string? tempFile = null;

        // 登录方式覆盖（按连接设置）
        var method = (system.LoginMethod ?? "Auto").Trim();
        if (method.Equals("SapOnly", StringComparison.OrdinalIgnoreCase))
        {
            Log.Info($"按连接设置跳过自动登录，交给 SAP Logon：{system.Name}");
            // SapOnly 表示「密码由 SAP 自己管」，此处不接管弹框
            return await LaunchViaSapLogonOnlyAsync(system, credential, clientText, lang, beforeHandles, hadSessionForSid, null, sidUnique, ct, beforeDlgHandles);
        }

        try
        {
            var hasPassword = credential is not null && !string.IsNullOrEmpty(credential.Password);
            Log.Info($"登录凭据：user={credential?.User}，有密码={hasPassword}，记住={credential?.Remember}，客户端={clientText}，方式={method}");

            // 主路径由「允许命令行密码」严格二选一，一次点击只发一个 sapshcut 请求：
            //  勾选（默认）→ 只用 -pw 静默登录（v1.6.5 行为，SAP 不弹登录框）；失败也不自动改走填框。
            //  未勾选      → 只用「不带 -pw 弹框 + 守护自动填密码」，密码不进命令行。
            if (hasPassword)
            {
                if (ShouldTrySilentPw(hasPassword, settings.AllowPasswordOnCommandLine))
                {
                    var (silentOk, silentLevel, silentHow, silentMsg) = await TrySilentPwAsync(system, credential!,
                        clientText, lang, logonGroup, beforeHandles, sidUnique, guard, beforeDlgHandles, ct);
                    if (silentOk)
                    {
                        Log.Info($"登录成功（{silentLevel}，命令行静默）：{system.Name} / 客户端 {clientText} / {silentMsg}");
                        return Ok(silentLevel, silentMsg);
                    }
                    // 静默路径下 SAP 弹了标准登录框且已被守护填过，仍未建会话 → 凭据被拒，不重发请求
                    if (guard is not null && guard.FillCount > 0)
                    {
                        Log.Warn($"静默路径自动填充后 SAP 仍未建立会话：{system.Name}（密码可能已失效）");
                        return new LaunchResult
                        {
                            Outcome = LaunchOutcome.NeedsManualLogin,
                            Level = silentLevel,
                            Message = string.Format(Localizer.Get("Launch.FillRejected"), credential!.User)
                        };
                    }
                    if (TryBringMultiLogonDialogToFront(out var multiSilent) && multiSilent is not null)
                        return new LaunchResult { Outcome = LaunchOutcome.NeedsManualLogin, Level = silentLevel, Message = multiSilent };
                    Log.Warn($"命令行静默登录未成功（{silentHow}），按设置不自动回退填框：{system.Name}");
                    return new LaunchResult
                    {
                        Outcome = LaunchOutcome.NeedsManualLogin,
                        Level = silentLevel,
                        Message = string.Format(Localizer.Get("Launch.SilentPwFailed"), silentHow)
                    };
                }

                if (guard is not null)
                {
                    var rGuard = await LaunchViaGuardShcutAsync(system, credential!, clientText, lang, logonGroup,
                        beforeHandles, guard, sidUnique, beforeDlgHandles, ct);
                    if (rGuard.Outcome == LaunchOutcome.Success)
                    {
                        Log.Info($"登录成功（守护自动填框）：{system.Name} / 客户端 {clientText} / {rGuard.Message}");
                        return rGuard;
                    }
                    Log.Warn($"守护填框路径未成功（Outcome={rGuard.Outcome}）：{rGuard.Message}");
                    return rGuard;
                }
            }

            // CmdPw：绕过临时文件，直接用命令行带密码
            if (hasPassword && method.Equals("CmdPw", StringComparison.OrdinalIgnoreCase))
            {
                var (okPw, levelPw, howPw, msgPw) = await TryCommandLineAsync(system, credential!, clientText, lang,
                    logonGroup, beforeHandles, hadSessionForSid, sidUnique, ct);
                if (okPw)
                {
                    Log.Info($"登录成功（{levelPw}，连接指定）：{system.Name} / 判定={howPw}");
                    return Ok(levelPw, msgPw);
                }
                Log.Warn($"连接指定的命令行登录未成功：{system.Name}");
            }

            if (hasPassword)
            {
                // .sap 的 Description 让 SAP 从本机 landscape 精确定位系统（消息服务器 /
                // 登录组 / Router 全对，重名 SID 也安全）。密码**不写进 .sap**：
                // SAP GUI 7.40 PL1 起已废除该字段（SAP Note 146173），写了只会白冒
                // 磁盘明文的风险。密码改由 guard 在登录框出现后填入。
                var preferCmd = settings.AllowPasswordOnCommandLine;
                if (preferCmd) Log.Info($"按设置走命令行登录：{system.Name}");

                if (!preferCmd)
                {
                var effective = new Credential
                {
                    SystemUuid = system.Uuid,
                    Client = clientText,
                    User = credential!.User,
                    Password = "",
                    Language = lang,
                    Tcode = credential.Tcode,
                    LogonGroup = string.IsNullOrWhiteSpace(logonGroup) ? credential.LogonGroup : logonGroup,
                    Remember = credential.Remember
                };

                try
                {
                    tempFile = ShortcutFileBuilder.CreateSapFile(system, effective, settings, clientText, lang,
                        system.DirectTcode, out _);
                }
                catch (Exception ex)
                {
                    Log.Warn("生成 .sap 临时文件失败：" + ex.Message);
                }

                if (tempFile is not null)
                {
                    // L0：sapshcut -open
                    if (TryStart(_gui.SapShcutPath, new[] { "-open", tempFile }, out var err0, out var proc0))
                    {
                        var (ok, how) = await WaitForSessionAsync(beforeHandles, hadSessionForSid, system, proc0, 20000, ct, guard);
                        if (ok)
                        {
                            Log.Info($"登录成功（L0）：{system.Name} / 客户端 {clientText} / 判定={how}");
                            return Ok("L0", "已登录 " + system.DisplayName);
                        }
                        if (guard is { FillCount: > 0 })
                        {
                            // 弹框已被接管但会话仍未建立 → 密码被拒，别再降级重复尝试
                            Log.Warn($"已自动填充登录框，SAP 仍未建立会话：{system.Name}（密码可能已失效）");
                            return new LaunchResult
                            {
                                Outcome = LaunchOutcome.NeedsManualLogin,
                                Level = "L0",
                                Message = $"已自动向登录框填入 {credential!.User} 的密码，但 SAP 未接受。" +
                                          "请右键连接 → 编辑凭据 更新密码，或联系管理员确认账号状态。"
                            };
                        }
                        if (NativeMethods.IsSapLogonDialogVisible(system.Name) || LogonDialogGuard.AnyLogonDialogVisible())
                        {
                            var dialogs = NativeMethods.GetVisibleDialogTitles();
                            Log.Warn($"L0 后 SAP 弹出登录框：{system.Name}；可见对话框：[{string.Join(" | ", dialogs)}]");
                            // 不在此返回：SAP GUI 7.40+ 已忽略 .sap 的密码字段，
                            // 这是预期行为而非异常，继续按降级链尝试其它方式。
                        }
                    }
                    else
                    {
                        Log.Warn("sapshcut -open 启动失败：" + err0);
                    }

                    // L0b：shell 关联
                    if (TryShellOpen(tempFile, out var err1))
                    {
                        var (ok, how) = await WaitForSessionAsync(beforeHandles, hadSessionForSid, system, null, 15000, ct, guard);
                        if (ok)
                        {
                            Log.Info($"登录成功（L0b）：{system.Name} / 判定={how}");
                            return Ok("L0b", "已登录 " + system.DisplayName);
                        }
                    }
                    else
                    {
                        Log.Warn("shell 打开 .sap 失败：" + err1);
                    }
                }
                else
                {
                    Log.Info("已关闭命令行密码，且 .sap 无法带密码（SAP GUI 7.40+），降级 L3：" + system.Name);
                }
                }

                // L1 / L2：命令行密码（SAP Note 103019 仍支持 -pw 参数）
                {
                    var (okCmd, levelCmd, howCmd, msgCmd) = await TryCommandLineAsync(system, credential!, clientText,
                        lang, logonGroup, beforeHandles, hadSessionForSid, sidUnique, ct, guard, beforeDlgHandles);
                    if (okCmd)
                    {
                        Log.Info($"登录成功（{levelCmd}）：{system.Name} / 判定={howCmd}");
                        return Ok(levelCmd, msgCmd);
                    }

                    // 密码已经通过命令行送出，SAP 仍然弹登录框 → 这组凭据被拒绝。
                    // 此时不再降级到 L3：那会再弹一个框，且结论相同。
                    TryClearStaleShortcutMissingDialog();
                    if (TryBringMultiLogonDialogToFront(out var multiMsg) && multiMsg is not null)
                    {
                        return new LaunchResult { Outcome = LaunchOutcome.NeedsManualLogin, Level = levelCmd, Message = multiMsg };
                    }
                    if (guard is { FillCount: > 0 } || HasNewLogonDialog(beforeDlgHandles, system.Name))
                    {
                        var dialogs = NativeMethods.GetVisibleDialogTitles();
                        var extra = dialogs
                            .Where(d => !string.Equals(d, system.Name, StringComparison.CurrentCultureIgnoreCase))
                            .ToList();
                        Log.Warn($"命令行带密码后 SAP 仍弹出登录框：{system.Name}；对话框：[{string.Join(" | ", dialogs)}]");

                        var reason = extra.Any(d => d.Contains("密码", StringComparison.OrdinalIgnoreCase) ||
                                                    d.Contains("Password", StringComparison.OrdinalIgnoreCase) ||
                                                    d.Contains("Change", StringComparison.OrdinalIgnoreCase) ||
                                                    d.Contains("修改", StringComparison.OrdinalIgnoreCase))
                            ? "SAP 提示需要修改密码，账号密码已过期"
                            : "密码错误、已被修改，或账号被锁定";

                        return new LaunchResult
                        {
                            Outcome = LaunchOutcome.NeedsManualLogin,
                            Level = levelCmd == "-" ? "L1" : levelCmd,
                            Message = $"SAP 拒绝了账号 {credential!.User}（客户端 {clientText}）：{reason}。" +
                                      "请在登录框中输入，或右键连接 → 编辑凭据 更新密码。"
                        };
                    }

                    Log.Warn($"命令行登录未检出会话：{system.Name}");
                }
            }

            return await LaunchViaSapLogonOnlyAsync(system, credential, clientText, lang, beforeHandles, hadSessionForSid, guard, sidUnique, ct, beforeDlgHandles);
        }
        catch (OperationCanceledException)
        {
            return new LaunchResult { Outcome = LaunchOutcome.Failed, Level = "-", Message = "已取消" };
        }
        catch (Exception ex)
        {
            Log.Error("启动登录流程异常", ex);
            return new LaunchResult { Outcome = LaunchOutcome.Failed, Level = "-", Message = "启动失败：" + ex.Message };
        }
        finally
        {
            ShortcutFileBuilder.DeleteQuietly(tempFile, 180000);
        }
    }

    /// <summary>
    /// SID 是否唯一（唯一时才允许 -system 单独定位）。
    /// siblings 为 null 视为<b>不唯一</b>：宁可多带 -guiparm 钉端点，也不能让 SAP 按 SID
    /// 反查 landscape 时随机命中同 SID 的另一套系统。
    /// </summary>
    internal static bool IsSidUnique(IReadOnlyList<SapSystem>? siblings, SapSystem system)
        => siblings is not null &&
           siblings.Count(x => string.Equals(x.Sid, system.Sid, StringComparison.OrdinalIgnoreCase)) <= 1;

    /// <summary>
    /// 定位参数：「三维唯一指向」（应用服务器 + 实例编号 + 系统标识）的命令行表达。
    /// 关键规则（决定性，勿改）：
    ///  - 定位键 = 应用服务器 + 实例编号（端口）+ 系统标识（SID）三元组；
    ///    连接串（-guiparm）钉死前两项，-system 钉死第三项。
    ///  - SID 唯一 → 只用 <c>-system=&lt;SID&gt;</c>，由 SAP 反查 landscape
    ///    （消息服务器 + 登录组元数据齐全），不弹「系统标识未知」。
    ///  - SID 重名 → <c>-system=&lt;SID&gt; -guiparm=&lt;连接串&gt;</c>，三元组全部显式给出。
    ///    <b>禁止 -sysname</b>：XML landscape 下按显示名解析失败，SAP 会弹
    ///    「系统标识未知」并把应用服务器/实例/系统标识<b>预填成同 SID 的另一套系统</b>
    ///    （实测演示系统A 被预填成 DEMO_QAS 的 192.0.2.20/00/DQ1，确认后就连错）。
    ///  - 唯一 SID 路径不带 -guiparm：避免覆盖 landscape 解析（负载均衡依赖 msid 元数据）。
    /// </summary>
    internal static List<string> BuildLocatorArgs(SapSystem system, string? logonGroup, bool sidUnique)
    {
        var args = new List<string>();
        if (!string.IsNullOrWhiteSpace(system.Sid))
        {
            args.Add("-system=" + system.Sid);
            // 重名 SID：再用连接串把应用服务器/实例端口钉死，凑齐三元组
            if (!sidUnique) args.Add("-guiparm=" + ShortcutFileBuilder.BuildGuiParm(system, logonGroup));
        }
        else
        {
            // 无 SID 的边角情况：按显示名 + 连接串兜底
            args.Add("-sysname=" + system.Name);
            args.Add("-guiparm=" + ShortcutFileBuilder.BuildGuiParm(system, logonGroup));
        }
        return args;
    }

    /// <summary>构造命令行登录的首选参数（L1）。抽成纯函数便于自检。</summary>
    internal static List<string> BuildShortcutArgs(SapSystem system, Credential credential,
        string clientText, string lang, bool sidUnique)
    {
        var args = BuildLocatorArgs(system, credential.LogonGroup, sidUnique);
        args.Add("-client=" + clientText);
        args.Add("-language=" + lang);
        if (!string.IsNullOrWhiteSpace(credential.User)) args.Add("-user=" + credential.User);
        args.Add("-pw=" + credential.Password);
        if (system.DirectTcode && !string.IsNullOrWhiteSpace(credential.Tcode))
        {
            // 与 SAP 官方示例一致：-type=Transaction 后接 -command=<tcode>（command 放最后）
            args.Add("-type=Transaction");
            args.Add("-command=" + credential.Tcode);
        }
        return args;
    }

    /// <summary>是否走 -pw 静默登录：有密码且设置允许命令行密码（勾选时唯一路径，不自动回退填框）。</summary>
    internal static bool ShouldTrySilentPw(bool hasPassword, bool allowPasswordOnCommandLine)
        => hasPassword && allowPasswordOnCommandLine;

    /// <summary>
    /// 单次 -pw 静默登录（v1.6.5 主路径）：成功则完全不弹登录框。
    /// 只发一个 sapshcut 请求；若 SAP 破例弹标准登录框、且守护可用则秒填；
    /// 若交接被丢弃（退出码 5 / 超时未检出），直接返回失败，不自动改走填框路径。
    /// </summary>
    private async Task<(bool ok, string level, string how, string message)> TrySilentPwAsync(
        SapSystem system, Credential credential, string clientText, string lang, string? logonGroup,
        HashSet<IntPtr> beforeHandles, bool sidUnique, LogonDialogGuard? guard,
        HashSet<IntPtr>? beforeDlgHandles, CancellationToken ct)
    {
        var args = BuildShortcutArgs(system, credential, clientText, lang, sidUnique);
        Log.Info("L1 定位参数（静默优先）：" + string.Join(" ", args.Where(a => !a.StartsWith("-pw=", StringComparison.Ordinal))));

        if (!TryStart(_gui.SapShcutPath, args, out var err, out var proc))
            return (false, "L1", "启动失败：" + err, "");

        var (ok, how) = await WaitForSessionAsync(beforeHandles, hadSessionForSid: false, system, proc,
            SilentPwTimeoutMs, ct, guard, beforeDlgHandles, requireNewWindow: true);
        if (ok) return (true, "L1", how, "已登录 " + system.DisplayName + "（密码曾短暂出现在命令行）");

        var exitInfo = proc is { HasExited: true } ? $"退出码={proc.ExitCode}" : "仍在运行";
        Log.Info($"L1 静默未成功（{how}）：launcher PID={proc?.Id} {exitInfo}");
        return (false, "L1", how, "");
    }

    /// <summary>不带命令行密码拉起快捷方式登录框，交给 LogonDialogGuard 自动回填并点击登录。</summary>
    private async Task<LaunchResult> LaunchViaGuardShcutAsync(SapSystem system, Credential credential,
        string clientText, string lang, string? logonGroup, HashSet<IntPtr> beforeHandles,
        LogonDialogGuard guard, bool sidUnique, HashSet<IntPtr>? beforeDlgHandles, CancellationToken ct)
    {
        var args = BuildShortcutArgs(system, credential, clientText, lang, sidUnique);
        args.RemoveAll(a => a.StartsWith("-pw=", StringComparison.Ordinal));

        if (!TryStart(_gui.SapShcutPath, args, out var err, out var proc))
        {
            return new LaunchResult { Outcome = LaunchOutcome.Failed, Level = "S0", Message = "sapshcut 启动失败：" + err };
        }

        var (ok, how) = await WaitForSessionAsync(beforeHandles, hadSessionForSid: false, system, launcher: null,
            timeoutMs: GuardFillTimeoutMs, ct, guard, beforeDlgHandles, requireNewWindow: true);
        if (ok)
            return Ok(guard.FillCount > 0 ? "S1" : "S1", string.Format(Localizer.Get("Launch.LoggedIn"), system.DisplayName));

        // 多次登录许可证框：提示用户先处理（已在前台）
        if (TryBringMultiLogonDialogToFront(out var mlMsg) && mlMsg is not null)
        {
            return new LaunchResult { Outcome = LaunchOutcome.NeedsManualLogin, Level = "S1", Message = mlMsg };
        }

        if (HasNewLogonDialog(beforeDlgHandles, system.Name))
        {
            NativeMethods.BringLogonDialogToFront(system.Name);
            return new LaunchResult
            {
                Outcome = LaunchOutcome.NeedsManualLogin,
                Level = "S1",
                Message = guard.FillCount > 0
                    ? string.Format(Localizer.Get("Launch.FillRejected"), credential.User)
                    : "已打开 SAP 登录界面（已提到前台），请输入密码完成登录"
            };
        }

        return new LaunchResult
        {
            Outcome = LaunchOutcome.Failed,
            Level = "S0",
            Message = "SAP GUI 暂时未响应登录请求（可能正在处理上一个窗口，请稍候几秒再试一次）。详情：" + how
        };
    }

    private async Task<(bool ok, string level, string how, string message)> TryCommandLineAsync(
        SapSystem system, Credential credential, string clientText, string lang, string? logonGroup,
        HashSet<IntPtr> beforeHandles, bool hadSessionForSid, bool sidUnique, CancellationToken ct,
        LogonDialogGuard? guard = null, HashSet<IntPtr>? beforeDlgHandles = null)
    {
        var args = BuildShortcutArgs(system, credential, clientText, lang, sidUnique);
        // 记录实际定位参数（脱敏：不记密码），便于事后核对 SAP 到底被指向了哪个端点
        Log.Info("L1 定位参数：" + string.Join(" ", args.Where(a => !a.StartsWith("-pw=", StringComparison.Ordinal))));

        if (TryStart(_gui.SapShcutPath, args, out _, out var p1))
        {
            var (ok, how) = await WaitForSessionAsync(beforeHandles, hadSessionForSid, system, p1, 12000, ct, guard, beforeDlgHandles);
            if (ok) return (true, "L1", how, "已登录 " + system.DisplayName + "（密码曾短暂出现在命令行）");
            Log.Info($"L1 未成功（{how}）：launcher PID={p1?.Id} 已退出={p1?.HasExited} 退出码={(p1 is { HasExited: true } ? p1.ExitCode.ToString() : "-")}");
        }

        var conn = ShortcutFileBuilder.BuildConnectionString(system,
            string.IsNullOrWhiteSpace(logonGroup) ? credential.LogonGroup : logonGroup);
        var args2 = new List<string>
        {
            "-system=" + system.Sid,
            "-guiparm=" + conn,
            "-client=" + clientText,
            "-language=" + lang
        };
        if (!string.IsNullOrWhiteSpace(credential.User)) args2.Add("-user=" + credential.User);
        args2.Add("-pw=" + credential.Password);

        if (TryStart(_gui.SapShcutPath, args2, out _, out var p2))
        {
            var (ok, how) = await WaitForSessionAsync(beforeHandles, hadSessionForSid, system, p2, 12000, ct, guard, beforeDlgHandles);
            if (ok) return (true, "L2", how, "已登录 " + system.DisplayName + "（通过连接串）");
            Log.Info($"L2 未成功（{how}）：launcher PID={p2?.Id} 已退出={p2?.HasExited} 退出码={(p2 is { HasExited: true } ? p2.ExitCode.ToString() : "-")}");
        }

        return (false, "-", "", "");
    }

    /// <summary>交给 SAP Logon 自己处理：可带用户名预填，但绝不带密码。</summary>
    private async Task<LaunchResult> LaunchViaSapLogonOnlyAsync(SapSystem system, Credential? credential,
        string clientText, string lang, HashSet<IntPtr> beforeHandles, bool hadSessionForSid,
        LogonDialogGuard? guard, bool sidUnique, CancellationToken ct, HashSet<IntPtr>? beforeDlgHandles = null)
    {
        var shortcutArg = BuildShortcutArg(system, clientText, credential?.User, lang, sidUnique);
        if (TryStart(_gui.SapLogonPath, new[] { "/SHORTCUT=" + shortcutArg }, out var err3, out var procL3))
        {
            var (opened, howL3) = await WaitForSessionAsync(beforeHandles, hadSessionForSid, system, procL3, 15000, ct, guard, beforeDlgHandles);
            Log.Info($"L3：{system.Name}，窗口出现={opened} / 判定={howL3} / 弹框回填={guard?.FillCount ?? 0}");

            // 弹框守护接管后登录成功：这是真正的自动登录，不该再报「需要手工输入」
            if (opened && guard is { FillCount: > 0 })
                return Ok("L3+", "已登录 " + system.DisplayName + "（自动填充登录框，未走命令行密码）");

            if (TryBringMultiLogonDialogToFront(out var mlMsg))
                return new LaunchResult
                {
                    Outcome = LaunchOutcome.NeedsManualLogin,
                    Level = "L3",
                    Message = mlMsg!
                };

            return new LaunchResult
            {
                Outcome = LaunchOutcome.NeedsManualLogin,
                Level = "L3",
                Message = opened
                    ? "已打开登录界面，请输入密码完成登录（可在 SAP 登录框勾选保存密码，之后即可全自动）"
                    : "已向 SAP Logon 发送登录请求，请手动完成登录"
            };
        }
        Log.Warn("saplogon /SHORTCUT 启动失败：" + err3);

        if (TryStart(_gui.SapLogonPath, Array.Empty<string>(), out var err4))
        {
            await WaitForSessionAsync(beforeHandles, hadSessionForSid, system, null, 10000, ct);
            return new LaunchResult
            {
                Outcome = LaunchOutcome.NeedsManualLogin,
                Level = "L4",
                Message = $"已打开 SAP Logon，请手动选择 {system.DisplayName}（{system.Sid}）"
            };
        }

        return new LaunchResult
        {
            Outcome = LaunchOutcome.Failed,
            Level = "L4",
            Message = "无法启动 SAP GUI：" + err4
        };
    }

    private static LaunchResult Ok(string level, string message) => new()
    {
        Outcome = LaunchOutcome.Success,
        Level = level,
        Message = message
    };

    /// <summary>
    /// 等待会话就绪。覆盖：新窗口 / 新建会话（标题含 SID）/ 复用并激活到前台 / 启动器已交接。
    /// SAP 一旦弹出登录框立即返回失败，避免白等超时。
    /// 返回 (是否成功, 判定依据) 便于日志诊断。
    /// </summary>
    internal static async Task<(bool ok, string how)> WaitForSessionAsync(HashSet<IntPtr> beforeHandles,
        bool hadSessionForSid, SapSystem system, Process? launcher, int timeoutMs, CancellationToken ct,
        LogonDialogGuard? guard = null, HashSet<IntPtr>? beforeDlgHandles = null,
        bool requireNewWindow = false)
    {
        var sw = Stopwatch.StartNew();
        long graceUntilMs = 0;
        long multiBroughtAtMs = -10000;
        long deadlineMs = timeoutMs;
        while (sw.ElapsedMilliseconds < deadlineMs)
        {
            if (ct.IsCancellationRequested) return (false, "已取消");
            try
            {
                var sessions = NativeMethods.GetSessionWindows();
                var foreground = NativeMethods.GetForegroundWindow();

                foreach (var (handle, title) in sessions)
                {
                    if (!beforeHandles.Contains(handle))
                    {
                        NativeMethods.BringWindowToFront(handle);
                        return (true, "新开会话窗口：" + title);
                    }

                    if (requireNewWindow) continue;   // 连续登录场景只认全新会话窗口句柄，旧会话不算
                    if (!TitleMatchesSid(title, system.Sid)) continue;

                    if (!hadSessionForSid) return (true, "该 SID 会话已建立");
                    if (foreground == handle) return (true, "复用并激活已有会话");
                }

                // 启动器进程已退出且目标 SID 会话存在 → 已交接给 SAP GUI
                // （等 2 秒后再采信，避免启动器瞬时崩溃被误判为成功）
                if (sw.ElapsedMilliseconds >= 2000 && launcher is { HasExited: true } &&
                    sessions.Any(w => TitleMatchesSid(w.title, system.Sid)))
                    return (true, "启动器已交接");

                // 弹框守护：能接管就先接管，随后给一段宽限期，避免"刚填完密码"被当成失败
                if (guard is not null && guard.TryHandleOnce())
                {
                    graceUntilMs = sw.ElapsedMilliseconds + 10000;
                    try { await Task.Delay(400, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return (false, "已取消"); }
                    continue;
                }

                // 清理上一次遗留的「快捷方式文件已被删除」模态报错框（它会卡死整个 SAP GUI）
                TryClearStaleShortcutMissingDialog();

                // 多次登录许可证确认框：绝不自动点选，提到前台让用户确认并尽早返回
                if (TryBringMultiLogonDialogToFront(out _))
                {
                    // 不提前退出：把确认框置顶后等用户点完，点完会自动建会话窗口并判定成功
                    if (sw.ElapsedMilliseconds - multiBroughtAtMs > 3000)
                    {
                        multiBroughtAtMs = sw.ElapsedMilliseconds;
                        Log.Info($"多次登录确认框已置前，等待用户确认（{system.Name}）…");
                    }
                    graceUntilMs = sw.ElapsedMilliseconds + 15000;   // 给用户留点确认时间，不被超时误判
                    deadlineMs = Math.Max(deadlineMs, sw.ElapsedMilliseconds + 20000);   // 总超时同步顺延 20 秒
                    await Task.Delay(500, ct).ConfigureAwait(false);
                    continue;
                }

                // SAP 弹出登录框：只认本次启动后新出现的登录框（避免被历史残留框秒退）
                var dialogVisible = beforeDlgHandles is not null
                    ? HasNewLogonDialog(beforeDlgHandles, system.Name)
                    : (NativeMethods.IsSapLogonDialogVisible(system.Name) || LogonDialogGuard.AnyLogonDialogVisible());
                if (dialogVisible && guard is { CanFill: true } && sw.ElapsedMilliseconds >= graceUntilMs)
                {
                    // 给守护 8 秒窗口期完成填密码与点登录（新弹框刚出现第 1 秒控件可能尚未就绪）
                    graceUntilMs = sw.ElapsedMilliseconds + 8000;
                    await Task.Delay(500, ct).ConfigureAwait(false);
                    continue;
                }
                if (dialogVisible && sw.ElapsedMilliseconds >= graceUntilMs)
                    return (false, "SAP 弹出登录框");
            }
            catch { }

            try { await Task.Delay(400, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return (false, "已取消"); }
        }
        try
        {
            var sess = string.Join(" | ", NativeMethods.GetSessionWindows().Select(w => w.title));
            var dlgs = string.Join(" | ", NativeMethods.GetVisibleDialogWindows().Select(d => d.title));
            string exitInfo = launcher is null ? "-" : (launcher.HasExited ? "已退出 code=" + launcher.ExitCode : "仍在运行");
            Log.Info($"超时现场（{system.Name}，基础 {timeoutMs / 1000}s）：launcher {exitInfo}；会话=[{sess}]；对话框=[{dlgs}]");
        }
        catch { }
        return (false, "超时未检出");
    }

    /// <summary>本次启动后新弹出的可见登录框。</summary>
    private static bool HasNewLogonDialog(HashSet<IntPtr>? beforeDlgHandles, string systemName)
    {
        foreach (var (h, t) in NativeMethods.GetVisibleDialogWindows())
        {
            if (beforeDlgHandles is not null && beforeDlgHandles.Contains(h)) continue;
            if (LogonDialogGuard.TryParseLogonTitle(t, out _)) return true;
            if (t.Equals(systemName.Trim(), StringComparison.CurrentCultureIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>自动点掉 SAP 因临时 .sap 被删而弹出的「无法打开快捷方式文件」模态报错框（只有 OK，不阻塞后续登录）。</summary>
    private static bool TryClearStaleShortcutMissingDialog()
    {
        bool cleared = false;
        foreach (var (h, t) in NativeMethods.GetVisibleDialogWindows())
        {
            if (!t.Equals("SAP GUI", StringComparison.CurrentCultureIgnoreCase) &&
                !t.StartsWith("SAP GUI ", StringComparison.OrdinalIgnoreCase)) continue;
            var msg = NativeMethods.GetDialogMessages(h);
            bool isMissingSap = msg.Contains(".sap", StringComparison.OrdinalIgnoreCase) &&
                (msg.Contains("无法打开") || msg.Contains("Cannot open", StringComparison.OrdinalIgnoreCase) ||
                 msg.Contains("无此类文件") || msg.Contains("does not exist", StringComparison.OrdinalIgnoreCase));
            if (!isMissingSap) continue;
            Log.Warn("自动关闭残留的「SAP 快捷方式文件不存在」报错弹框（上次临时 .sap 过早删除所致）");
            if (!NativeMethods.ClickDialogButton(h, 2)) NativeMethods.ClickDialogButton(h, 1);
            cleared = true;
        }
        return cleared;
    }

    /// <summary>SAP「多次登录许可证信息」框：移到前台并返回提示文案（不自动点击许可证审计选项）。</summary>
    private static bool TryBringMultiLogonDialogToFront(out string? message)
    {
        message = null;
        foreach (var (h, t) in NativeMethods.GetVisibleDialogWindows())
        {
            if (t.Contains("多次登录") || t.Contains("Multiple Logon", StringComparison.OrdinalIgnoreCase))
            {
                NativeMethods.BringWindowToFront(h);
                message = Localizer.Get("Launch.MultiLogonNotice");
                return true;
            }
        }
        return false;
    }

    private static bool TryStart(string exe, IEnumerable<string> args, out string error)
        => TryStart(exe, args, out error, out _);

    /// <summary>本程序实际启动过的 SAP exe 所在目录。这些目录下的登录弹框天然可信——
    /// 即使 GUI 安装目录检测失败或手动指定不准，弹框接管仍能工作。</summary>
    private static readonly HashSet<string> KnownSapDirs = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object KnownSapDirsLock = new();

    /// <summary>可信目录合集：检测到的安装目录 + 手动指定目录 + 本程序启动过的 SAP exe 目录。</summary>
    internal List<string?> TrustedSapDirs()
    {
        var list = new List<string?> { _gui.InstallDir, AppServices.Settings.GuiDir };
        lock (KnownSapDirsLock)
            list.AddRange(KnownSapDirs);
        return list;
    }

    private static bool TryStart(string exe, IEnumerable<string> args, out string error, out Process? process)
    {
        error = "";
        process = null;
        try
        {
            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            {
                error = "程序不存在：" + exe;
                return false;
            }

            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = false,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? Environment.CurrentDirectory
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            process = Process.Start(psi);
            Log.Info($"sap 进程已拉起：{Path.GetFileName(exe)} PID={process?.Id ?? 0}");
            // 记录启动的 SAP exe 目录：弹框接管时视为可信（同事机器 GUI 装在非标准路径也能自动填充）
            var exeDir = Path.GetDirectoryName(exe);
            if (!string.IsNullOrWhiteSpace(exeDir))
                lock (KnownSapDirsLock) KnownSapDirs.Add(exeDir);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Log.Warn("TryStart 拉起 SAP 进程异常：" + exe + " -> " + ex.Message);
            return false;
        }
    }

    private static bool TryShellOpen(string path, out string error)
    {
        error = "";
        try
        {
            // .sap 由注册表关联程序（通常是 saplogon.exe）打开；解析关联路径记入可信目录，
            // 使弹框接管在 GUI 目录检测失败/指定不准时仍然有效。
            try
            {
                using var key = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(@"\.sap\shell\open\command")
                                ?? Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.sap\UserChoice");
                var cmd = key?.GetValue(null) as string;
                if (!string.IsNullOrWhiteSpace(cmd))
                {
                    var m = System.Text.RegularExpressions.Regex.Match(cmd, '"'.ToString() + "([^\"]+" + '"'.ToString() + ")");
                    var exe = m.Success ? m.Groups[1].Value : cmd.Split(' ')[0];
                    var dir = Path.GetDirectoryName(Environment.ExpandEnvironmentVariables(exe));
                    if (!string.IsNullOrWhiteSpace(dir) && dir.Contains("SAP", StringComparison.OrdinalIgnoreCase))
                        lock (KnownSapDirsLock) KnownSapDirs.Add(dir);
                }
            }
            catch { }

            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static string BuildShortcutArg(SapSystem system, string client, string? user, string language,
        bool sidUnique)
    {
        // 与命令行链共用定位参数：重名 SID 时同样以三元组（-system + -guiparm）钉死端点
        var parts = BuildLocatorArgs(system, null, sidUnique);
        // -sysname 值可能含空格，拼接为单一命令串时加引号
        for (var i = 0; i < parts.Count; i++)
        {
            if (parts[i].StartsWith("-sysname=", StringComparison.Ordinal) && parts[i].Contains(' '))
                parts[i] = "-sysname=\"" + parts[i]["-sysname=".Length..] + "\"";
        }
        parts.Add("-client=" + client);
        parts.Add("-language=" + language);
        if (!string.IsNullOrWhiteSpace(user)) parts.Add("-user=" + user);
        return string.Join(" ", parts);
    }
}
