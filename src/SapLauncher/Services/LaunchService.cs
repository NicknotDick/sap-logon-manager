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
                Message = Localizer.Get("Msg.NoGui")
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
        var hadSessionForSid = NativeMethods.GetSessionWindows()
            .Any(w => TitleMatchesSid(w.title, system.Sid));

        string? tempFile = null;

        // 登录方式覆盖（按连接设置）
        var method = (system.LoginMethod ?? "Auto").Trim();
        if (method.Equals("SapOnly", StringComparison.OrdinalIgnoreCase))
        {
            Log.Info($"按连接设置跳过自动登录，交给 SAP Logon：{system.Name}");
            // SapOnly 表示「密码由 SAP 自己管」，此处不接管弹框
            return await LaunchViaSapLogonOnlyAsync(system, credential, clientText, lang, beforeHandles, hadSessionForSid, null, sidUnique, ct);
        }

        try
        {
            var hasPassword = credential is not null && !string.IsNullOrEmpty(credential.Password);
            Log.Info($"登录凭据：user={credential?.User}，有密码={hasPassword}，记住={credential?.Remember}，客户端={clientText}，方式={method}");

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
                            return Ok("L0", string.Format(Localizer.Get("Launch.LoggedIn"), system.DisplayName));
                        }
                        if (guard is { FillCount: > 0 })
                        {
                            // 弹框已被接管但会话仍未建立 → 密码被拒，别再降级重复尝试
                            Log.Warn($"已自动填充登录框，SAP 仍未建立会话：{system.Name}（密码可能已失效）");
                            return new LaunchResult
                            {
                                Outcome = LaunchOutcome.NeedsManualLogin,
                                Level = "L0",
                                Message = string.Format(Localizer.Get("Launch.FillRejected"), credential!.User)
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
                            return Ok("L0b", string.Format(Localizer.Get("Launch.LoggedIn"), system.DisplayName));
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
                        lang, logonGroup, beforeHandles, hadSessionForSid, sidUnique, ct);
                    if (okCmd)
                    {
                        Log.Info($"登录成功（{levelCmd}）：{system.Name} / 判定={howCmd}");
                        return Ok(levelCmd, msgCmd);
                    }

                    // 密码已经通过命令行送出，SAP 仍然弹登录框 → 这组凭据被拒绝。
                    // 此时不再降级到 L3：那会再弹一个框，且结论相同。
                    if (NativeMethods.IsSapLogonDialogVisible(system.Name) || LogonDialogGuard.AnyLogonDialogVisible())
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
                            ? Localizer.Get("Launch.PwdExpired")
                            : Localizer.Get("Launch.PwdWrong");

                        return new LaunchResult
                        {
                            Outcome = LaunchOutcome.NeedsManualLogin,
                            Level = levelCmd == "-" ? "L1" : levelCmd,
                            Message = string.Format(Localizer.Get("Launch.Rejected"), credential!.User, clientText, reason)
                        };
                    }

                    Log.Warn($"命令行登录未检出会话：{system.Name}");
                }
            }

            return await LaunchViaSapLogonOnlyAsync(system, credential, clientText, lang, beforeHandles, hadSessionForSid, guard, sidUnique, ct);
        }
        catch (OperationCanceledException)
        {
            return new LaunchResult { Outcome = LaunchOutcome.Failed, Level = "-", Message = Localizer.Get("Launch.Cancelled") };
        }
        catch (Exception ex)
        {
            Log.Error("启动登录流程异常", ex);
            return new LaunchResult { Outcome = LaunchOutcome.Failed, Level = "-", Message = "启动失败：" + ex.Message };
        }
        finally
        {
            ShortcutFileBuilder.DeleteQuietly(tempFile, 8000);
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

    /// <summary>命令行带密码登录：优先 -system（SID 唯一），失败再 -system + -guiparm 兜底。</summary>
    private async Task<(bool ok, string level, string how, string message)> TryCommandLineAsync(
        SapSystem system, Credential credential, string clientText, string lang, string? logonGroup,
        HashSet<IntPtr> beforeHandles, bool hadSessionForSid, bool sidUnique, CancellationToken ct)
    {
        var args = BuildShortcutArgs(system, credential, clientText, lang, sidUnique);
        // 记录实际定位参数（脱敏：不记密码），便于事后核对 SAP 到底被指向了哪个端点
        Log.Info("L1 定位参数：" + string.Join(" ", args.Where(a => !a.StartsWith("-pw=", StringComparison.Ordinal))));

        if (TryStart(_gui.SapShcutPath, args, out _, out var procL1))
        {
            Log.Info($"L1 已拉起 sapshcut PID={procL1?.Id}，exe={_gui.SapShcutPath}");
            var (ok, how) = await WaitForSessionAsync(beforeHandles, hadSessionForSid, system, null, 15000, ct);
            if (ok) return (true, "L1", how, "已登录 " + system.DisplayName + "（密码曾短暂出现在命令行）");
            Log.Info($"L1 命令行尝试未成功（{system.Name}）：{how}");
            KillIfStuck(procL1);
        }
        else
        {
            Log.Warn($"sapshcut L1 启动失败：{_gui.SapShcutPath}");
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

        if (TryStart(_gui.SapShcutPath, args2, out _, out var procL2))
        {
            var (ok, how) = await WaitForSessionAsync(beforeHandles, hadSessionForSid, system, null, 15000, ct);
            if (ok) return (true, "L2", how, "已登录 " + system.DisplayName + "（通过连接串）");
            Log.Info($"L2 命令行尝试未成功（{system.Name}）：{how}");
            KillIfStuck(procL2);
        }

        return (false, "-", "", "");
    }

    /// <summary>交给 SAP Logon 自己处理：可带用户名预填，但绝不带密码。</summary>
    private async Task<LaunchResult> LaunchViaSapLogonOnlyAsync(SapSystem system, Credential? credential,
        string clientText, string lang, HashSet<IntPtr> beforeHandles, bool hadSessionForSid,
        LogonDialogGuard? guard, bool sidUnique, CancellationToken ct)
    {
        // saplogon /SHORTCUT 在已有 SAP Logon 运行时经常吞掉请求、不弹任何窗口（实测），
        // 改用 sapshcut（不带 -pw）拉起快捷方式登录框，交给 LogonDialogGuard 自动回填密码。
        var shcutArgs = BuildLocatorArgs(system, credential?.LogonGroup, sidUnique);
        shcutArgs.Add("-client=" + clientText);
        shcutArgs.Add("-language=" + lang);
        if (!string.IsNullOrWhiteSpace(credential?.User)) shcutArgs.Add("-user=" + credential.User);

        if (TryStart(_gui.SapShcutPath, shcutArgs, out var errShcut, out var procL3))
        {
            var (okL3, howL3) = await WaitForSessionAsync(beforeHandles, hadSessionForSid, system, null, 15000, ct, guard);
            Log.Info($"L3（sapshcut 弹框）：{system.Name} / 登录成功={okL3} / 判定={howL3} / 弹框回填={guard?.FillCount ?? 0}");

            if (okL3)
                return Ok(guard is { FillCount: > 0 } ? "L3+" : "L3",
                    string.Format(Localizer.Get("Launch.LoggedIn"), system.DisplayName));

            var dlgVisible = LogonDialogGuard.AnyLogonDialogVisible() ||
                             NativeMethods.IsSapLogonDialogVisible(system.Name);
            if (dlgVisible)
            {
                NativeMethods.BringLogonDialogToFront(system.Name);
                return new LaunchResult
                {
                    Outcome = LaunchOutcome.NeedsManualLogin,
                    Level = "L3",
                    Message = "已打开 SAP 登录界面（已提到前台），请输入密码完成登录"
                };
            }
            KillIfStuck(procL3);
        }
        else
        {
            Log.Warn("sapshcut 弹框启动失败：" + errShcut);
        }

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
        LogonDialogGuard? guard = null)
    {
        var sw = Stopwatch.StartNew();
        long graceUntilMs = 0;
        while (sw.ElapsedMilliseconds < timeoutMs)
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

                    if (!TitleMatchesSid(title, system.Sid)) continue;

                    if (!hadSessionForSid)
                    {
                        NativeMethods.BringWindowToFront(handle);
                        return (true, "该 SID 会话已建立");
                    }
                    if (foreground == handle) return (true, "复用并激活已有会话");
                }

                // 启动器进程已退出且目标 SID 会话存在 → 已交接给 SAP GUI
                // （等 2 秒后再采信，避免启动器瞬时崩溃被误判为成功）
                if (sw.ElapsedMilliseconds >= 2000 && launcher is { HasExited: true } &&
                    sessions.Any(w => TitleMatchesSid(w.title, system.Sid)))
                {
                    var matched = sessions.First(w => TitleMatchesSid(w.title, system.Sid));
                    NativeMethods.BringWindowToFront(matched.handle);
                    return (true, "启动器已交接");
                }

                // 弹框守护：能接管就先接管，随后给一段宽限期，避免"刚填完密码"被当成失败
                if (guard is not null && guard.TryHandleOnce())
                {
                    graceUntilMs = sw.ElapsedMilliseconds + 10000;
                    try { await Task.Delay(400, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return (false, "已取消"); }
                    continue;
                }

                // SAP 弹出登录框：交由上层给出准确提示
                var dialogVisible = NativeMethods.IsSapLogonDialogVisible(system.Name) ||
                                    LogonDialogGuard.AnyLogonDialogVisible();
                if (dialogVisible && sw.ElapsedMilliseconds >= graceUntilMs)
                {
                    NativeMethods.BringLogonDialogToFront(system.Name);
                    return (false, "SAP 弹出登录框");
                }
            }
            catch { }

            try { await Task.Delay(400, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return (false, "已取消"); }
        }
        try
        {
            var sess = string.Join(" | ", NativeMethods.GetSessionWindows().Select(s => s.title));
            var dlgs = string.Join(" | ", NativeMethods.GetVisibleDialogWindows().Select(d => d.title));
            Log.Info($"等待超时现场（{system.Name}）：可见会话=[{sess}]；可见对话框=[{dlgs}]");
        }
        catch { }
        return (false, "超时未检出");
    }

    private static void KillIfStuck(Process? p)
    {
        try { if (p is not null && !p.HasExited) p.Kill(); } catch { }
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

            // 走 ShellExecute（等同资源管理器双击启动），避免后台/子进程上下文导致 SAP GUI 建窗异常
            var argList = args.ToList();
            var quoted = argList.Select(a => a.Contains(' ') || a.Contains('\t')
                ? "\"" + a.Replace("\"", "\\\"") + "\""
                : a);
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Arguments = string.Join(" ", quoted)
            };
            process = Process.Start(psi);
            // 记录启动的 SAP exe 目录：弹框接管时视为可信（同事机器 GUI 装在非标准路径也能自动填充）
            var exeDir = Path.GetDirectoryName(exe);
            if (!string.IsNullOrWhiteSpace(exeDir))
                lock (KnownSapDirsLock) KnownSapDirs.Add(exeDir);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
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
