using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using SapLauncher.Interop;
using SapLauncher.Models;
using SapLauncher.Views;

namespace SapLauncher.Services;

/// <summary>自检：验证配置解析、加密往返、快捷方式生成与各窗口 XAML 能否正常实例化。</summary>
public static class SelfTest
{
    public static string Run()
    {
        var sb = new StringBuilder();
        int pass = 0, fail = 0;

        void Check(string name, Action action)
        {
            try
            {
                action();
                pass++;
                sb.AppendLine($"[PASS] {name}");
            }
            catch (Exception ex)
            {
                fail++;
                var detail = ex.InnerException is null ? "" : " ← " + ex.InnerException.Message;
                sb.AppendLine($"[FAIL] {name} :: {ex.GetType().Name}: {ex.Message}{detail}");
            }
        }

        sb.AppendLine("===== 自检报告 =====");
        sb.AppendLine("时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        sb.AppendLine("数据目录：" + AppPaths.Root);
        sb.AppendLine();

        // 1. SAP GUI 定位
        Check("SAP GUI 定位", () =>
        {
            var gui = SapGuiLocator.Locate();
            sb.AppendLine($"      已安装={gui.IsInstalled} 版本={gui.Version}");
            sb.AppendLine($"      目录={gui.InstallDir}");
            sb.AppendLine($"      saplogon={(File.Exists(gui.SapLogonPath) ? "存在" : "缺失")} saplogon={(File.Exists(gui.SapShcutPath) ? "存在" : "缺失")}");
            if (!gui.IsInstalled) throw new InvalidOperationException("未检测到 SAP GUI");
        });

        // 1c. 主题解析（Light/Dark 透传，未知值回退 Dark，System 必解析出有效值）
        Check("主题解析（跟随系统 / 回退规则）", () =>
        {
            if (ThemeManager.Resolve("Light") != ThemeManager.Light) throw new InvalidOperationException("Light 应解析为浅色");
            if (ThemeManager.Resolve("dark") != ThemeManager.Dark) throw new InvalidOperationException("dark 应解析为深色");
            if (ThemeManager.Resolve("") != ThemeManager.Dark) throw new InvalidOperationException("未知值应回退深色");
            var eff = ThemeManager.Resolve("System");
            if (eff != ThemeManager.Light && eff != ThemeManager.Dark)
                throw new InvalidOperationException("System 必须解析为 Light/Dark，实际=" + eff);
            sb.AppendLine($"      系统实际主题={eff}");
        });

        // 1d. 更新检查：版本比较 / JSON 解析 / 附件匹配（纯函数，不联网）
        Check("更新检查：版本比较 / JSON 解析 / 附件匹配", () =>
        {
            if (UpdateChecker.CompareTags("v1.6.4", "v1.6.5") <= 0)
                throw new InvalidOperationException("v1.6.5 应比 v1.6.4 新");
            if (UpdateChecker.CompareTags("v1.6.5", "v1.7.0") <= 0)
                throw new InvalidOperationException("v1.7.0 应比 v1.6.5 新");
            if (UpdateChecker.CompareTags("v1.6.4", "v1.10.0") <= 0)
                throw new InvalidOperationException("v1.10.0 应比 v1.6.4 新");
            if (UpdateChecker.CompareTags("v1.6.4", "v1.6.4") != 0)
                throw new InvalidOperationException("相同版本应相等");
            if (UpdateChecker.CompareTags("v1.6.4", "not-a-version") != 0)
                throw new InvalidOperationException("非法版本应保守返回 0");

            const string json = """
                {"tag_name":"v9.9.9","name":"Release","published_at":"2026-11-24T10:00:00Z",
                 "body":"notes","assets":[
                   {"name":"SAPLogonManager-v9.9.9.zip","browser_download_url":"https://example.test/a.zip","size":1},
                   {"name":"SAPLogonManager-v9.9.9-SingleFile.exe","browser_download_url":"https://example.test/a.exe","size":2}]}
                """;
            var release = UpdateChecker.Parse(json);
            if (release.Tag != "v9.9.9" || release.Assets.Count != 2)
                throw new InvalidOperationException("Release JSON 解析失败");
            var zip = UpdateChecker.PickDownloadUrl(release, PackageKind.Zip);
            var single = UpdateChecker.PickDownloadUrl(release, PackageKind.SingleFile);
            if (zip != "https://example.test/a.zip" || single != "https://example.test/a.exe")
                throw new InvalidOperationException("附件匹配错误");
            sb.AppendLine($"      当前版本={UpdateChecker.CurrentTag} 当前形态={UpdateChecker.DetectPackageKind()}");
        });

        // 1e. 更新检查每日标记（用临时路径，不触碰真实数据目录）
        Check("更新检查：每日首次标记", () =>
        {
            var tmp = Path.Combine(Path.GetTempPath(),
                "saplauncher-updatecheck-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                if (!UpdateStartupCheck.ShouldCheckToday(tmp))
                    throw new InvalidOperationException("无标记时应检查");
                UpdateStartupCheck.MarkChecked(tmp);
                if (UpdateStartupCheck.ShouldCheckToday(tmp))
                    throw new InvalidOperationException("当天已标记却仍判定为需检查");
                File.WriteAllText(tmp, "2000-01-01");
                if (!UpdateStartupCheck.ShouldCheckToday(tmp))
                    throw new InvalidOperationException("过期标记应触发检查");
                sb.AppendLine("      标记读写与过期判定正常");
            }
            finally
            {
                try { File.Delete(tmp); } catch { }
            }
        });

        // 1f. 上次登录客户端 + 界面模式设置（沙箱内验证，不污染真实数据）
        Check("上次登录客户端 / 界面模式与贴边设置", () =>
        {
            var original = AppPaths.Root;
            var sandbox = Path.Combine(original, "selftest-lastlogon");
            try
            {
                AppPaths.OverrideRoot(sandbox);
                Directory.CreateDirectory(sandbox);
                AppServices.Manifest.Load();
                var data = AppServices.Manifest.Data;
                if (!data.Settings.StartCompact || data.Settings.UiMode != "Compact" || !data.Settings.EdgeDockEnabled || data.Settings.DockEdge != "Right")
                    throw new InvalidOperationException("界面模式默认值不符（应为 Compact / 开启贴边 / 右边缘）");

                var sys = new SapSystem { Uuid = "u-last", Name = "上次登录系统", Sid = "DQ1", Host = "1.2.3.4" };
                data.Systems.Add(sys);
                if (LastLogonService.HasValidTarget) throw new InvalidOperationException("无快照时不应可用");

                LastLogonService.Record(sys,
                    new Credential { User = "DEMO", Client = "300", Password = "x" }, "300", "en");
                if (!LastLogonService.HasValidTarget) throw new InvalidOperationException("有快照且系统存在时应可用");
                var desc = LastLogonService.Describe();
                if (!desc.Contains("DEMO") || !desc.Contains("300") || !desc.Contains("EN"))
                    throw new InvalidOperationException("上次登录描述缺少参数：" + desc);
                if (LastLogonService.FormatAccount("425010055", "张三") != "张三(425010055)")
                    throw new InvalidOperationException("有姓名时应显示为 姓名(账号)");
                if (LastLogonService.FormatAccount("425010055", "") != "425010055")
                    throw new InvalidOperationException("无姓名时应仅显示账号");
                var snap = LastLogonService.Snapshot;
                if (snap is null || snap.User != "DEMO" || snap.Language != "EN")
                    throw new InvalidOperationException("上次登录快照参数不符");

                // 验证「启动时精简模式」勾选与当前会话 UiMode 解耦：切到 Full 不改勾选，勾选默认 true
                data.Settings.StartCompact = true;
                data.Settings.UiMode = "Full";
                AppServices.Manifest.Save();
                AppServices.Manifest.Load();
                if (!AppServices.Settings.StartCompact || AppServices.Settings.UiMode != "Full")
                    throw new InvalidOperationException("StartCompact 与当前 UiMode 未解耦");
                data = AppServices.Manifest.Data;   // Load 会替换 Data 实例，同步局部引用
                data.Settings.UiMode = "Compact";
                data.Settings.EdgeDockEnabled = false;
                data.Settings.DockEdge = "Left";
                AppServices.Manifest.Save();
                AppServices.Manifest.Load();
                if (AppServices.Settings.UiMode != "Compact" || AppServices.Settings.EdgeDockEnabled ||
                    AppServices.Settings.DockEdge != "Left")
                    throw new InvalidOperationException("界面模式设置未正确持久化");

                sb.AppendLine("      上次登录参数记录 / 置灰判定 / 模式设置持久化正常");
            }
            finally
            {
                AppPaths.OverrideRoot(original);
                AppServices.Manifest.Load();
                try { Directory.Delete(sandbox, true); } catch { }
            }
        });

        // 1b. SAP GUI 定位：手动指定优先、无效目录回退、探测记录
        Check("SAP GUI 定位：手动目录优先 / 无效目录回退", () =>
        {
            var auto = SapGuiLocator.Locate();
            if (!auto.IsInstalled) throw new InvalidOperationException("自动探测失败，无法继续验证");

            // a) 指向真实目录：应原样返回该目录
            var byOverride = SapGuiLocator.Locate(auto.InstallDir);
            sb.AppendLine($"      手动指定 {auto.InstallDir} → {byOverride.InstallDir}");
            if (!byOverride.IsInstalled) throw new InvalidOperationException("手动指定真实目录却判定为未安装");
            if (!string.Equals(byOverride.InstallDir.TrimEnd('\\'), auto.InstallDir.TrimEnd('\\'),
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("手动指定目录未被优先采用");

            // b) 指向不存在的目录：应回退到自动探测，而不是直接判定未安装
            var fallback = SapGuiLocator.Locate(@"Z:\definitely-not-exist\SAPgui");
            sb.AppendLine($"      无效覆盖 → 回退结果 {fallback.InstallDir}");
            if (!fallback.IsInstalled) throw new InvalidOperationException("无效目录未回退到自动探测");

            // c) 探测记录不为空（诊断页依赖它列出尝试过的路径）
            if (SapGuiLocator.LastProbed.Count == 0) throw new InvalidOperationException("未记录探测路径");
            sb.AppendLine($"      探测路径 {SapGuiLocator.LastProbed.Count} 条");
        });

        // 2. 配置解析
        LandscapeScanResult? scan = null;
        Check("SAP Logon 配置解析", () =>
        {
            scan = LandscapeReader.Scan();
            sb.AppendLine($"      来源文件 {scan.Sources.Count} 个，条目 {scan.Entries.Count} 条");
            foreach (var f in scan.Sources) sb.AppendLine("        · " + f);
            foreach (var w in scan.Warnings) sb.AppendLine("      警告：" + w);
            if (scan.Entries.Count == 0) throw new InvalidOperationException("未解析到任何系统");
        });

        // 3. 合并逻辑
        if (scan is not null)
        {
            Check("清单合并（新增/更新/失效）", () =>
            {
                var list = new List<SapSystem>();
                var r1 = ListSyncService.Merge(list, scan, new AppSettings());
                sb.AppendLine($"      首次合并：{r1.Summary}");

                // 模拟改名
                var first = list[0];
                var original = first.Name;
                first.Name = original + "-old";
                var r2 = ListSyncService.Merge(list, scan, new AppSettings());
                sb.AppendLine($"      模拟改名后：{r2.Summary}");
                if (r2.Renamed < 1) throw new InvalidOperationException("改名未被识别");

                // 模拟条目消失
                var removed = list[1];
                var fake = new LandscapeScanResult();
                foreach (var e in scan.Entries.Where(x => x.Uuid != removed.Uuid)) fake.Entries.Add(e);
                var r3 = ListSyncService.Merge(list, fake, new AppSettings());
                sb.AppendLine($"      模拟失效后：{r3.Summary}");
                if (!removed.IsStale) throw new InvalidOperationException("失效标记未生效");
                if (list.Count != scan.Entries.Count) throw new InvalidOperationException("条目数异常（不应删除）");
            });

            // 4. 备注线索识别
            Check("备注账号线索识别", () =>
            {
                int withCandidates = 0, totalCandidates = 0;
                foreach (var e in scan.Entries)
                {
                    var c = MemoCredentialParser.Parse(e.Memo);
                    if (c.Count > 0) withCandidates++;
                    totalCandidates += c.Count;
                }
                sb.AppendLine($"      {withCandidates} 个系统识别出线索，共 {totalCandidates} 条");
            });
        }

        // 5. 快捷方式生成
        Check("生成 .sap 内容（GBK + CRLF）", () =>
        {
            var sys = new SapSystem
            {
                Uuid = "test",
                Name = "演示系统A",
                Sid = "DQ1",
                Host = "192.0.2.10",
                Port = 3200,
                Kind = ConnKind.Direct
            };
            var cred = new Credential { User = "TESTUSER", Password = "P@ss&1:x!$", Tcode = "SE80" };
            var content = ShortcutFileBuilder.BuildContent(sys, cred, new AppSettings(), "300", "ZH");
            var bytes = Interop.NativeMethods.ToAnsi(content);

            if (!content.Contains("\r\n")) throw new InvalidOperationException("缺少 CRLF");
            if (!content.Contains("Description=演示系统A")) throw new InvalidOperationException("缺少 Description");
            // 三维唯一指向：.sap 必须带 GuiParm 连接串钉死应用服务器/实例端口
            // （重名 SID 时 SAP 反查 landscape 会串到同 SID 的另一套系统）
            if (!content.Contains("GuiParm=/H/192.0.2.10/S/3200"))
                throw new InvalidOperationException("缺少 GuiParm 端点锁定（三元组不完整）");
            // SAP GUI 7.40+ 已废除 .sap 密码字段：内容里绝不允许出现密码
            if (content.Contains("Password=") || content.Contains("P@ss&1:x!$"))
                throw new InvalidOperationException(".sap 不应包含密码");
            if (!content.Contains("Name=TESTUSER")) throw new InvalidOperationException("缺少用户名");
            if (!content.Contains("[Options]")) throw new InvalidOperationException("缺少 [Options]");

            // 中文应编码为 GBK（演 = D1 DD）
            bool gbk = bytes.Length > 2 && bytes.Contains((byte)0xD1) && bytes.Contains((byte)0xDD);
            sb.AppendLine($"      字节数 {bytes.Length}，GBK 编码={gbk}");
            if (!gbk) throw new InvalidOperationException("中文未按 GBK 编码");
        });

        // 9. 事务码开关与稳定文件名（避免 SAP 快捷方式安全确认框每次弹）
        Check("事务码开关 / 临时文件名稳定", () =>
        {
            var sandbox = Path.Combine(AppPaths.Root, "selftest-shortcut");
            var original = AppPaths.Root;
            try
            {
                AppPaths.OverrideRoot(sandbox);
                Directory.CreateDirectory(AppPaths.Temp);

                var sys = new SapSystem { Uuid = "u-x", Name = "演示系统A", Sid = "DQ1", Host = "192.0.2.10", Port = 3200 };
                var cred = new Credential { User = "SV01", Password = "p@ss", Tcode = "SE16N" };
                var settings = new AppSettings();

                // a) 关闭（默认）：不得出现 OK 代码
                var off = ShortcutFileBuilder.BuildContent(sys, cred, settings, "500", "ZH", false);
                if (off.Contains("Command=") || off.Contains("Type=Transaction"))
                    throw new InvalidOperationException("关闭事务码时不应写入 OK 代码");
                if (off.Contains("SE16N")) throw new InvalidOperationException("关闭事务码时不应出现事务码");

                // b) 开启：应出现
                var on = ShortcutFileBuilder.BuildContent(sys, cred, settings, "500", "ZH", true);
                if (!on.Contains("Command=SE16N") || !on.Contains("Type=Transaction"))
                    throw new InvalidOperationException("开启事务码时应写入 OK 代码");

                // c) 文件名稳定：同系统+客户端+账号 → 同路径；换账号 → 不同路径
                var p1 = ShortcutFileBuilder.CreateSapFile(sys, cred, settings, "500", "ZH", false, out _);
                var p2 = ShortcutFileBuilder.CreateSapFile(sys, cred, settings, "500", "ZH", false, out _);
                if (p1 != p2) throw new InvalidOperationException("同账号两次登录的临时文件名应一致（否则 SAP 无法记住决定）");
                if (Path.GetFileName(p1)!.Contains(Guid.NewGuid().ToString("N")))
                    throw new InvalidOperationException("临时文件名不应含随机 GUID");

                var other = new Credential { User = "SD02", Password = "p@ss", Tcode = "SE16N" };
                var p3 = ShortcutFileBuilder.CreateSapFile(sys, other, settings, "500", "ZH", false, out _);
                if (p3 == p1) throw new InvalidOperationException("不同账号应使用不同临时文件");

                sb.AppendLine($"      关闭无 OK 代码、开启有；文件名 {Path.GetFileName(p1)}");
            }
            finally
            {
                AppPaths.OverrideRoot(original);
                try { Directory.Delete(sandbox, true); } catch { }
            }
        });

        // 6. 连接串生成
        Check("连接串生成（直连/Router/负载均衡）", () =>
        {
            var direct = new SapSystem { Kind = ConnKind.Direct, Host = "10.1.1.1", Port = 3200 };
            var router = new SapSystem
            {
                Kind = ConnKind.Router,
                Host = "192.0.2.20",
                Port = 3200,
                Router = "/H/203.0.113.10"
            };
            var lb = new SapSystem { Kind = ConnKind.LoadBalanced, MessageServer = "s4prdascs.example.com" };

            var a = ShortcutFileBuilder.BuildConnectionString(direct);
            var b = ShortcutFileBuilder.BuildConnectionString(router);
            var c = ShortcutFileBuilder.BuildConnectionString(lb, "SPACE");
            sb.AppendLine("      直连：" + a);
            sb.AppendLine("      Router：" + b);
            sb.AppendLine("      负载均衡：" + c);

            if (a != "/H/10.1.1.1/S/3200") throw new InvalidOperationException("直连串错误");
            if (b != "/H/203.0.113.10/S/3299/H/192.0.2.20/S/3200") throw new InvalidOperationException("Router 串错误");
            if (!c.StartsWith("/M/s4prdascs.example.com/S/3600/G/", StringComparison.Ordinal)) throw new InvalidOperationException("负载均衡串错误");
        });

        // 6d. 前台/活动刷新规则：可见 + 无探测在跑 + 最近有操作 + 已过最小间隔
        Check("连通状态刷新规则（前台/活动）", () =>
        {
            var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            var lastActivity = now.AddSeconds(-2);      // 2 秒前有操作
            var lastProbe = now.AddSeconds(-40);        // 40 秒前探测过

            if (!MainWindow.ShouldProbeForActivity(true, false, now, lastActivity, lastProbe, 3000, 30000))
                throw new InvalidOperationException("满足条件时未判定为需要刷新");
            if (MainWindow.ShouldProbeForActivity(false, false, now, lastActivity, lastProbe, 3000, 30000))
                throw new InvalidOperationException("窗口不可见时不应刷新");
            if (MainWindow.ShouldProbeForActivity(true, true, now, lastActivity, lastProbe, 3000, 30000))
                throw new InvalidOperationException("已有探测在跑时不应刷新");
            if (MainWindow.ShouldProbeForActivity(true, false, now, now.AddSeconds(-10), lastProbe, 3000, 30000))
                throw new InvalidOperationException("长时间无操作时不应刷新");
            if (MainWindow.ShouldProbeForActivity(true, false, now, lastActivity, now.AddSeconds(-5), 3000, 30000))
                throw new InvalidOperationException("未到最小间隔时不应刷新");

            sb.AppendLine("      活动窗口 3s / 最小间隔 30s，规则校验通过");
        });

        // 6c. 连通性探测：端点解析 + 被取消时状态复位（否则圆点永久停在「检测中」）
        Check("连通性探测：端点解析与取消后状态复位", () =>
        {
            var direct = new SapSystem { Kind = ConnKind.Direct, Host = "192.0.2.10", Port = 3200 };
            var router = new SapSystem { Kind = ConnKind.Router, Host = "192.0.2.20", Port = 3200, Router = "/H/203.0.113.10" };
            var lb = new SapSystem { Kind = ConnKind.LoadBalanced, MessageServer = "s4prdascs.example.com" };

            var e1 = ConnectivityProbe.ResolveEndpoint(direct);
            var e2 = ConnectivityProbe.ResolveEndpoint(router);
            var e3 = ConnectivityProbe.ResolveEndpoint(lb);
            sb.AppendLine($"      直连={e1.host}:{e1.port} Router={e2.host}:{e2.port} 负载均衡={e3.host}:{e3.port}");
            if (e1.host != "192.0.2.10" || e1.port != 3200) throw new InvalidOperationException("直连端点解析错误");
            if (e2.host != "203.0.113.10" || e2.port != 3299) throw new InvalidOperationException("Router 端点解析错误");
            if (e3.host != "s4prdascs.example.com" || e3.port != 3600) throw new InvalidOperationException("负载均衡端点解析错误");

            // 取消后不得停在 Probing
            var target = new SapSystem { Uuid = "probe-x", Name = "探测取消用例", Host = "192.0.2.99", Port = 3200 };
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            // Check 只接受同步委托，必须同步等待，否则异常会被 async void 吞掉
            ConnectivityProbe.ProbeAllAsync(new[] { target }, cts.Token).GetAwaiter().GetResult();
            if (target.Probe == ProbeState.Probing)
                throw new InvalidOperationException("探测被取消后状态仍停在 Probing");
            sb.AppendLine($"      取消后状态={target.Probe}");
        });

        // 6b. 命令行定位参数：唯一 SID 必须用 -system，且绝不带 -guiparm / -sysname
        Check("命令行定位：唯一 SID 用 -system 且不带 guiparm", () =>
        {
            var sys = new SapSystem
            {
                Uuid = "u2",
                Name = "DEMO PRD",
                Sid = "PRD",
                Kind = ConnKind.LoadBalanced,
                MessageServer = "s4prdascs.example.com"
            };
            var cred = new Credential { User = "200002", Password = "pw", Tcode = "SE16N" };

            var unique = LaunchService.BuildShortcutArgs(sys, cred, "800", "ZH", true);
            sb.AppendLine("      唯一SID：" + string.Join(" ", unique));
            if (!unique.Contains("-system=PRD")) throw new InvalidOperationException("唯一 SID 未用 -system");
            if (unique.Any(x => x.StartsWith("-sysname", StringComparison.Ordinal)))
                throw new InvalidOperationException("唯一 SID 不应使用 -sysname（XML landscape 下会弹「系统标识未知」）");
            if (unique.Any(x => x.StartsWith("-guiparm", StringComparison.Ordinal)))
                throw new InvalidOperationException("不应带 -guiparm（会覆盖 landscape 解析，正是「系统标识未知」来源）");

            var dup = LaunchService.BuildShortcutArgs(sys, cred, "800", "ZH", false);
            sb.AppendLine("      重名SID：" + string.Join(" ", dup));
            if (!dup.Any(x => x.StartsWith("-system=", StringComparison.Ordinal)))
                throw new InvalidOperationException("重名 SID 仍需 -system 提供系统标识");
            if (!dup.Any(x => x.StartsWith("-guiparm=", StringComparison.Ordinal)))
                throw new InvalidOperationException("重名 SID 必须带 -guiparm 钉死应用服务器/实例端口（三元组）");
            if (dup.Any(x => x.StartsWith("-sysname", StringComparison.Ordinal)))
                throw new InvalidOperationException("重名 SID 禁止 -sysname（会弹「系统标识未知」并预填成同 SID 的另一套系统）");

            // 真实回归：演示系统A（DQ1 重名）必须以三元组钉死端点，防止被解析成 DEMO_QAS
            var zw = new SapSystem
            {
                Uuid = "u5", Name = "演示系统A", Sid = "DQ1",
                Host = "192.0.2.10", Port = 3200, Kind = ConnKind.Direct
            };
            var zwArgs = LaunchService.BuildShortcutArgs(zw, cred, "500", "ZH", false);
            sb.AppendLine("      演示系统A重名定位：" + string.Join(" ", zwArgs));
            if (!zwArgs.Contains("-system=DQ1")) throw new InvalidOperationException("三元组缺少系统标识");
            if (!zwArgs.Contains("-guiparm=/H/192.0.2.10/S/3200"))
                throw new InvalidOperationException("三元组未钉死应用服务器/实例端口");

            // sidUnique 判定回归：漏传 siblings 绝不能默认唯一（否则丢 guiparm → 演示系统A 串成 DEMO_QAS）
            var zw2 = new SapSystem
            {
                Uuid = "u6", Name = "DEMO_QAS", Sid = "DQ1",
                Host = "192.0.2.20", Port = 3200, Kind = ConnKind.Router, Router = "/H/203.0.113.10"
            };
            if (LaunchService.IsSidUnique(null, zw))
                throw new InvalidOperationException("siblings 为 null 时必须判为不唯一（保守钉端点）");
            if (LaunchService.IsSidUnique(new[] { zw, zw2 }, zw))
                throw new InvalidOperationException("同 SID 多条目时必须判为不唯一");
            if (!LaunchService.IsSidUnique(new[] { zw }, zw))
                throw new InvalidOperationException("单条目 SID 应判为唯一");

            // 勾选「登录后直达」+ 填了事务码 → 命令行必须带 -command / -type=Transaction
            var sysT = new SapSystem
            {
                Uuid = "u3", Name = "DEMO PRD", Sid = "PRD",
                Kind = ConnKind.LoadBalanced, DirectTcode = true
            };
            var credT = new Credential { User = "200002", Password = "pw", Tcode = "SE16N" };
            var withCmd = LaunchService.BuildShortcutArgs(sysT, credT, "800", "ZH", true);
            sb.AppendLine("      直达事务码：" + string.Join(" ", withCmd));
            if (!withCmd.Contains("-command=SE16N"))
                throw new InvalidOperationException("勾选直达事务码却未带 -command");
            if (!withCmd.Contains("-type=Transaction"))
                throw new InvalidOperationException("勾选直达事务码却未带 -type=Transaction");

            // 未勾选 → 不带 -command
            var noCmd = LaunchService.BuildShortcutArgs(
                new SapSystem { Uuid = "u4", Name = "X", Sid = "PRD", DirectTcode = false },
                credT, "800", "ZH", true);
            if (noCmd.Any(x => x.StartsWith("-command", StringComparison.Ordinal)))
                throw new InvalidOperationException("未勾选直达却带了 -command");
        });

        // 6b. 静默优先与守护回退分流（勾选「允许命令行密码」时优先 -pw，失败再回退弹框填表）
        Check("静默优先与守护回退分流", () =>
        {
            if (!LaunchService.ShouldTrySilentPw(true, true, true))
                throw new InvalidOperationException("勾选允许命令行密码时应优先 -pw 静默登录");
            if (LaunchService.ShouldTrySilentPw(true, false, true))
                throw new InvalidOperationException("未勾选允许命令行密码时不应走 -pw");
            if (LaunchService.ShouldTrySilentPw(false, true, true))
                throw new InvalidOperationException("无密码时不应走 -pw");
            if (LaunchService.ShouldTrySilentPw(true, true, false))
                throw new InvalidOperationException("守护不可用时不应走 -pw 主路径");

            var sysProbe = new SapSystem { Uuid = "u7", Name = "DEMO PRD", Sid = "PRD", Kind = ConnKind.LoadBalanced };
            var credProbe = new Credential { User = "200002", Password = "TOP-SECRET" };
            var args = LaunchService.BuildShortcutArgs(sysProbe, credProbe, "800", "ZH", true);
            if (!args.Contains("-pw=TOP-SECRET"))
                throw new InvalidOperationException("静默路径依赖的 -pw 参数被移除");
            sb.AppendLine("      勾选→静默优先，失败回退守护填框；未勾选→纯弹框填表；-pw 参数保留");
        });

        // 7. 加密往返（隔离目录，不触碰真实凭据）
        Check("AES-256-GCM 加解密与篡改检测", () =>
        {
            var salt = RandomNumberGenerator.GetBytes(16);
            var key = VaultService.DeriveKey("unit-test-password", salt, 120_000);
            var plain = Encoding.UTF8.GetBytes("hello 世界 12345");
            var nonce = RandomNumberGenerator.GetBytes(12);
            var cipher = new byte[plain.Length];
            var tag = new byte[16];

            using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, plain, cipher, tag);
            var back = new byte[plain.Length];
            using (var aes = new AesGcm(key, 16)) aes.Decrypt(nonce, cipher, tag, back);
            if (!back.SequenceEqual(plain)) throw new InvalidOperationException("解密结果不一致");

            tag[0] ^= 0xFF;
            bool detected = false;
            try
            {
                using var aes = new AesGcm(key, 16);
                aes.Decrypt(nonce, cipher, tag, new byte[plain.Length]);
            }
            catch (CryptographicException) { detected = true; }
            if (!detected) throw new InvalidOperationException("篡改未被检测");
        });

        // 8. 凭据库完整往返（仅在隔离数据目录内进行）
        Check("凭据库写入/锁定/解锁", () =>
        {
            var original = AppPaths.Root;
            var sandbox = Path.Combine(original, "selftest-vault");
            try
            {
                AppPaths.OverrideRoot(sandbox);
                Directory.CreateDirectory(sandbox);

                var vault = new VaultService();
                vault.Initialize("unit-test-password");
                vault.Upsert(new Credential
                {
                    SystemUuid = "uuid-1",
                    Client = "300",
                    User = "TESTUSER",
                    Password = "P@ss&1:x!$",
                    Remember = true
                });
                vault.Lock();

                var reopened = new VaultService();
                if (!reopened.Unlock("unit-test-password", out var err))
                    throw new InvalidOperationException("正确密码解锁失败：" + err);
                var item = reopened.Get("uuid-1", "300");
                if (item is null || item.Password != "P@ss&1:x!$")
                    throw new InvalidOperationException("凭据内容不一致");

                var wrong = new VaultService();
                if (wrong.Unlock("bad-password", out _))
                    throw new InvalidOperationException("错误密码竟然解锁成功");

                sb.AppendLine("      写入→锁定→解锁→校验 通过，错误密码被拒绝");
            }
            finally
            {
                AppPaths.OverrideRoot(original);
                try { Directory.Delete(sandbox, true); } catch { }
            }
        });

        // 8b. 无主密码的凭据库：空密码可打开，空密码库不可被非空密码打开
        Check("凭据库：主密码可选（空密码库往返）", () =>
        {
            var original = AppPaths.Root;
            var sandbox = Path.Combine(original, "selftest-vault-nopw");
            try
            {
                AppPaths.OverrideRoot(sandbox);
                Directory.CreateDirectory(sandbox);

                var vault = new VaultService();
                vault.Initialize("");                       // 未启用主密码保护
                vault.Upsert(new Credential
                {
                    SystemUuid = "uuid-nopw",
                    Client = "300",
                    User = "TESTUSER",
                    Password = "P@ss",
                    Remember = true
                });
                vault.Lock();

                var reopened = new VaultService();
                if (!reopened.Unlock("", out var errNone))
                    throw new InvalidOperationException("空密码解锁失败：" + errNone);
                var item = reopened.Get("uuid-nopw", "300");
                if (item is null || item.Password != "P@ss")
                    throw new InvalidOperationException("空密码库的凭据内容不一致");
                if (!reopened.Verify(""))
                    throw new InvalidOperationException("空密码校验失败");

                // 反向：空密码库不应被任意非空密码打开
                var wrong = new VaultService();
                if (wrong.Unlock("some-password", out _))
                    throw new InvalidOperationException("空密码库被非空密码解锁");

                sb.AppendLine("      空密码库：空密码可解锁、凭据一致、其它密码被拒绝");
            }
            finally
            {
                AppPaths.OverrideRoot(original);
                try { Directory.Delete(sandbox, true); } catch { }
            }
        });

        // 9. 导出 / 导入往返
        Check("导出/导入往返（连接 + 加密凭据）", () =>
        {
            var original = AppPaths.Root;
            var sandbox = Path.Combine(original, "selftest-export");
            try
            {
                Directory.CreateDirectory(sandbox);
                AppPaths.OverrideRoot(Path.Combine(sandbox, "data"));
                Directory.CreateDirectory(AppPaths.Root);

                var vault = new VaultService();
                vault.Initialize("export-pwd");
                vault.Upsert(new Credential
                {
                    SystemUuid = "u1",
                    Client = "300",
                    User = "EXPORTUSER",
                    Password = "P@ss&1:x!$",
                    Remember = true
                });

                var systems = new List<SapSystem>
                {
                    new() { Uuid = "u1", Name = "导出测试", Sid = "DQ1", Host = "1.2.3.4", Port = 3200, Group = "G1",
                            DirectTcode = true, LoginMethod = "CmdPw",
                            LoggedInClients = new List<string> { "800", "300", "500" } }
                };
                var groups = new List<GroupDef> { new() { Name = "G1" } };
                var file = Path.Combine(sandbox, "bundle.json");

                ExportImportService.Export(file, systems, groups, vault, "export-pwd");
                var bundle = ExportImportService.Read(file);
                if (bundle is null) throw new InvalidOperationException("导出文件无法解析");
                if (!bundle.IncludesCredentials) throw new InvalidOperationException("凭据未写入");

                var target = new List<SapSystem>();
                var targetGroups = new List<GroupDef>();
                var (added, updated, skipped) = ExportImportService.Apply(bundle, target, targetGroups, new ImportOptions());
                if (added != 1 || target.Count != 1) throw new InvalidOperationException("连接导入数量异常");
                if (!targetGroups.Any(g => g.Name == "G1")) throw new InvalidOperationException("分组未导入");
                var t0 = target[0];
                if (!t0.DirectTcode) throw new InvalidOperationException("导出/导入未保住 DirectTcode（登录后直达事务码）");
                if (!string.Equals(t0.LoginMethod, "CmdPw", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("导出/导入未保住 LoginMethod");
                if (t0.LoggedInClients is null || !t0.LoggedInClients.SequenceEqual(new[] { "800", "300", "500" }))
                    throw new InvalidOperationException("导出/导入未保住登录过的客户端列表");

                var fresh = new VaultService();
                fresh.Initialize("other-pwd");
                var imported = ExportImportService.ImportCredentials(bundle, fresh, "export-pwd");
                if (imported != 1) throw new InvalidOperationException("凭据导入失败");
                var restored = fresh.Get("u1", "300");
                if (restored is null || restored.Password != "P@ss&1:x!$")
                    throw new InvalidOperationException("凭据内容不一致");

                var wrong = ExportImportService.ImportCredentials(bundle, fresh, "bad-pwd");
                if (wrong != -1) throw new InvalidOperationException("错误导出密码未被拒绝");

                sb.AppendLine($"      连接 新增{added}/更新{updated}/跳过{skipped}，凭据 1 条，错误密码被拒绝");
            }
            finally
            {
                AppPaths.OverrideRoot(original);
                try { Directory.Delete(sandbox, true); } catch { }
            }
        });

        // 8b. manifest 备份回滚：旧快照（无「登录过的客户端」字段）恢复后应完成迁移
        Check("manifest 备份回滚迁移", () =>
        {
            var original = AppPaths.Root;
            var sandbox = Path.Combine(AppPaths.Root, "selftest-backup-restore");
            try
            {
                AppPaths.OverrideRoot(sandbox);
                Directory.CreateDirectory(AppPaths.Backups);

                // 手工放入一份「旧版本格式」快照：只有 LastClient，没有 LoggedInClients 字段
                var oldSnapshot = """
                    {
                      "Settings": {},
                      "Systems": [
                        { "Uuid": "u1", "Name": "旧快照连接", "Sid": "DQ1", "Host": "1.2.3.4", "Port": 3200, "LastClient": "800" }
                      ]
                    }
                    """;
                File.WriteAllText(Path.Combine(AppPaths.Backups, "manifest-20260101-000000.json"), oldSnapshot);

                var store = new ManifestStore();
                if (!store.RestoreLatestBackup(out _))
                    throw new InvalidOperationException("回滚失败");

                var s0 = store.Data.Systems.FirstOrDefault();
                if (s0 is null) throw new InvalidOperationException("回滚后系统清单为空");
                if (store.Data.Settings is null) throw new InvalidOperationException("回滚后 Settings 未兜底");
                if (s0.LoggedInClients is null || !s0.LoggedInClients.Contains("800"))
                    throw new InvalidOperationException("旧快照回滚后未从 LastClient 迁移登录过的客户端");

                sb.AppendLine("      旧快照（仅 LastClient）回滚后自动迁移为「登录过的客户端」");
            }
            finally
            {
                AppPaths.OverrideRoot(original);
                try { Directory.Delete(sandbox, true); } catch { }
            }
        });

        // 9. 批量操作（多选移动分组）与客户端显示
        Check("批量移动分组 / 客户端显示", () =>
        {
            var all = new List<SapSystem>
            {
                new() { Uuid = "a", Name = "A", IsSelected = true },
                new() { Uuid = "b", Name = "B", IsSelected = true },
                new() { Uuid = "c", Name = "C", IsSelected = false },
            };
            var groups = new List<GroupDef>();

            var selected = all.Where(s => s.IsSelected).ToList();
            var moved = BatchOps.MoveToGroup(selected, "统一分组", groups);
            if (moved != 2) throw new InvalidOperationException("处理数量不是 2");
            if (all[0].Group != "统一分组" || all[1].Group != "统一分组")
                throw new InvalidOperationException("勾选项未全部移动");
            if (!string.IsNullOrEmpty(all[2].Group))
                throw new InvalidOperationException("未勾选项被误移动");
            if (!groups.Any(g => g.Name == "统一分组"))
                throw new InvalidOperationException("分组未登记到清单");

            // 已存在分组不重复登记
            BatchOps.MoveToGroup(selected, "统一分组", groups);
            if (groups.Count(g => g.Name == "统一分组") != 1)
                throw new InvalidOperationException("分组重复登记");

            all[0].LastClient = "300";
            if (all[0].ClientText != "300") throw new InvalidOperationException("客户端未显示");
            if (all[2].ClientText != "\u2014") throw new InvalidOperationException("空客户端占位异常");

            var deleted = BatchOps.Delete(all, selected);
            if (deleted != 2 || all.Count != 1 || all[0].Name != "C")
                throw new InvalidOperationException("批量删除数量异常");

            sb.AppendLine("      \u62d2\u9009 2 \u9879\u79fb\u52a8\u6210\u529f\uff0c\u672a\u52d8\u9009\u9879\u672a\u53d7\u5f71\u54cd\uff0c\u5ba2\u6237\u7aef\u663e\u793a\u6b63\u5e38");
        });

        // 9. 运行时枚举 SAP 会话窗口（验证 P/Invoke 与实时数据）
        Check("SAP 会话窗口枚举（实时）", () =>
        {
            var sessions = NativeMethods.GetSessionWindows();
            sb.AppendLine($"      \u5f53\u524d SAP \u4f1a\u8bdd\u7a97\u53e3 {sessions.Count} \u4e2a");
            foreach (var (_, title) in sessions.Take(6))
                sb.AppendLine("        \u00b7 " + title);

            foreach (var (_, title) in sessions)
            {
                var m = System.Text.RegularExpressions.Regex.Match(title, @"\b([A-Z0-9]{3})\s*\(\d+\)\s*$");
                if (m.Success && !LaunchService.TitleMatchesSid(title, m.Groups[1].Value))
                    throw new InvalidOperationException("标题中的 SID 未被识别：" + title);
            }

            // 登录框识别（类 #32770，标题即系统名）
            sb.AppendLine("      \u767b\u5f55\u6846\u68c0\u6d4b\u51fd\u6570\u53ef\u7528\uff0c\u5f53\u524d\u53ef\u89c1=" + NativeMethods.IsSapLogonDialogVisible("DEMO PRD"));
        });

        // 9. 会话窗口标题与 SID 匹配（登录成功判定依赖此逻辑）
        Check("会话标题 SID 匹配", () =>
        {
            var cases = new (string title, string sid, bool expect)[]
            {
                ("SAP PRD (1)", "PRD", true),
                ("General Table Display DQ1 (1)", "DQ1", true),
                ("\u9500\u552e\u4e3b\u7ba1\u63d0\u6210\u8ba1\u7b97\u62a5\u8868  [\u6761\u76ee\u6570\uff1a3] QAS (1)", "QAS", true),
                ("SAP Easy Access", "DQ1", false),
                ("DEV (1)", "DEV", true),
                ("DEVELOPMENT TOOLS (1)", "DEV", false),
                ("", "DQ1", false),
                ("DQ1 (1)", "", false),
                ("sap prd (1)", "PRD", true),
            };

            foreach (var (title, sid, expect) in cases)
            {
                var actual = LaunchService.TitleMatchesSid(title, sid);
                if (actual != expect)
                    throw new InvalidOperationException($"标题 [{title}] 与 SID [{sid}] 期望 {expect}，实际 {actual}");
            }
            sb.AppendLine("      \u4e09\u7c7b\u5b9e\u6d4b\u6807\u9898\u683c\u5f0f\u5747\u6b63\u786e\u8bc6\u522b");
        });

        // 9. 登录弹框守护：标题解析 + 目标匹配 + 次数上限（自动填充的安全阀）
        Check("登录弹框守护（解析/匹配/上限）", () =>
        {
            var parseCases = new (string title, bool parse, string sid, string client)[]
            {
                ("SAP GUI \u5feb\u6377\u65b9\u5f0f - \u767b\u5f55 (PRD, 800, ZH, )", true, "PRD", "800"),
                ("SAP GUI Shortcut - Logon (DQ1, 300, EN, )", true, "DQ1", "300"),
                ("SAP GUI \u5feb\u6377\u65b9\u5f0f - \u767b\u5f55 (PRD, 800, ZH, 200002)", true, "PRD", "800"),
                ("SAP GUI", false, "", ""),
                ("SAP GUI \u5feb\u6377\u65b9\u5f0f\u7684\u90e8\u5206\u6570\u636e\u4e0d\u53ef\u7528\uff1a\u7cfb\u7edf\u6807\u8bc6\u672a\u77e5\u3002", false, "", ""),
                ("SAP Easy Access (1)", false, "", ""),
                ("", false, "", ""),
            };
            foreach (var (title, parse, sid, client) in parseCases)
            {
                var ok = LogonDialogGuard.TryParseLogonTitle(title, out var info);
                if (ok != parse)
                    throw new InvalidOperationException($"标题 [{title}] 解析期望 {parse}，实际 {ok}");
                if (ok && (info.Sid != sid || info.Client != client))
                    throw new InvalidOperationException(
                        $"标题 [{title}] 解析出 ({info.Sid},{info.Client})，期望 ({sid},{client})");
            }

            // SID 或客户端任一不符都必须拒绝，否则会把 PRD 的密码填进 QAS
            var guard = new LogonDialogGuard("PRD", "800", "u1", "p1", null);
            var matchCases = new (string sid, string client, bool expect)[]
            {
                ("PRD", "800", true),
                ("prd", "800", true),
                ("DQ1", "800", false),
                ("PRD", "300", false),
            };
            foreach (var (sid, client, expect) in matchCases)
            {
                var actual = guard.Matches(new LogonDialogInfo(sid, client, "ZH", ""), out var why);
                if (actual != expect)
                    throw new InvalidOperationException(
                        $"目标 ({sid},{client}) 期望 {expect}，实际 {actual}（{why}）");
            }

            // 没有密码 / 额度用完 → 绝不接管
            if (new LogonDialogGuard("PRD", "800", "u1", "", null).CanFill)
                throw new InvalidOperationException("空密码不应允许填充");
            if (!guard.CanFill)
                throw new InvalidOperationException("有密码时应允许填充");
            if (LogonDialogGuard.MaxFillsPerLaunch != 1)
                throw new InvalidOperationException("单次登录的回填上限必须为 1");

            sb.AppendLine("      标题解析 7 例、目标匹配 4 例、额度规则均正确；单次上限=1");
        });

        // 9. 多账号规则：不限数量、默认账号、改名/删除差异同步、批量落盘
        Check("多账号规则（不限数量/默认/改名/删除/批量落盘）", () =>
        {
            var original = AppPaths.Root;
            var sandbox = Path.Combine(original, "selftest-accounts");
            try
            {
                AppPaths.OverrideRoot(Path.Combine(sandbox, "data"));
                Directory.CreateDirectory(AppPaths.Root);
                var vault = new VaultService();
                vault.Initialize("multi-account-test");

                const string uuid = "sys-1";
                const string client = "300";

                // a) 首个账号自动成为默认
                AccountService.Save(vault, new Credential { SystemUuid = uuid, Client = client, User = "U01", Password = "p1" }, out var e1);
                if (!string.IsNullOrEmpty(e1)) throw new InvalidOperationException("首个账号保存失败：" + e1);
                if (vault.Get(uuid, client)?.User != "U01" || !vault.Get(uuid, client)!.IsDefault)
                    throw new InvalidOperationException("首个账号应自动成为默认");

                // b) 账号数量不设上限：连存 12 个（含原会被拒绝的第 9 个）全部成功
                for (int i = 2; i <= 12; i++)
                {
                    if (!AccountService.Save(vault,
                            new Credential { SystemUuid = uuid, Client = client, User = "U" + i.ToString("00") },
                            out var eAdd))
                        throw new InvalidOperationException($"第 {i} 个账号不应被拒绝：{eAdd}");
                }
                if (AccountService.Count(vault, uuid, client) != 12)
                    throw new InvalidOperationException("账号数应为 12");

                // c) 设为默认
                AccountService.SetDefault(vault, uuid, client, "U05");
                if (vault.Get(uuid, client)?.User != "U05") throw new InvalidOperationException("默认账号切换失败");
                if (vault.Items.Count(c => c.IsDefault) != 1) throw new InvalidOperationException("默认账号必须唯一");

                // d) 删除默认 → 自动提升
                AccountService.Delete(vault, uuid, client, "U05");
                if (vault.Get(uuid, client)?.User == "U05") throw new InvalidOperationException("默认账号删除后应换人");
                if (vault.Items.Count(c => c.IsDefault) != 1) throw new InvalidOperationException("提升后默认账号应唯一");
                if (AccountService.Count(vault, uuid, client) != 11) throw new InvalidOperationException("删除后应为 11 个");

                // e) 改名：旧名不在新集合中 → 删旧建新，数量不变
                var work = vault.GetAll(uuid, client).Select(c => new Credential
                {
                    SystemUuid = c.SystemUuid, Client = c.Client, User = c.User, Password = c.Password,
                    IsDefault = c.IsDefault, Remember = c.Remember, Language = c.Language,
                    Tcode = c.Tcode, LogonGroup = c.LogonGroup
                }).ToList();
                var renamed = work.First();
                renamed.User = "RENAMED";
                var keep = work.Select(c => c.User).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var old in vault.GetAll(uuid, client).Where(o => !keep.Contains(o.User)).ToList())
                    AccountService.Delete(vault, uuid, client, old.User);
                foreach (var a in work) AccountService.Save(vault, a, out _);

                if (AccountService.Count(vault, uuid, client) != 11)
                    throw new InvalidOperationException("改名后数量应不变");
                if (vault.GetByUser(uuid, client, "RENAMED") is null)
                    throw new InvalidOperationException("改名后新账号应存在");
                if (vault.GetByUser(uuid, client, renamed.User) is null) throw new InvalidOperationException("占位异常");

                // f) GetAll 默认账号在前
                var ordered = vault.GetAll(uuid, client);
                if (!ordered.First().IsDefault) throw new InvalidOperationException("GetAll 应把默认账号排在前面");

                // g) 批量落盘：persist=false 连写多条后只 Save 一次，重新解锁数据完整
                foreach (var bulkUser in new[] { "B1", "B2", "B3" })
                {
                    if (!AccountService.Save(vault,
                            new Credential { SystemUuid = uuid, Client = "800", User = bulkUser },
                            out _, persist: false))
                        throw new InvalidOperationException("批量写入不应失败");
                }
                vault.Save();
                var reopened = new VaultService();
                if (!reopened.Unlock("multi-account-test", out var eReopen))
                    throw new InvalidOperationException("批量落盘后无法解锁：" + eReopen);
                if (AccountService.Count(reopened, uuid, "800") != 3)
                    throw new InvalidOperationException("批量落盘后账号应完整保存");

                sb.AppendLine("      不限数量（12 个全部成功）、默认切换、删默认自动提升、改名差异同步、批量落盘均正确");
            }
            finally
            {
                AppPaths.OverrideRoot(original);
                try { Directory.Delete(sandbox, true); } catch { }
            }
        });

        // 9b. 多客户端矩阵：同一系统多个客户端 × 多个账号（右键菜单分组的数据来源）
        Check("多客户端矩阵 / 按客户端分组", () =>
        {
            const string uuid = "sys-matrix";
            var items = new List<Credential>();
            var matrix = new (string Client, string[] Users)[]
            {
                ("100", new[] { "U1", "U2", "U3", "U4" }),
                ("300", new[] { "U1", "U2", "U3", "U4" }),
                ("500", new[] { "U1", "U2" })
            };
            foreach (var row in matrix)
            {
                foreach (var u in row.Users)
                {
                    items.Add(new Credential
                    {
                        SystemUuid = uuid, Client = row.Client, User = u,
                        UpdatedAt = DateTime.Now.AddMinutes(-items.Count)
                    });
                }
            }

            // 每个客户端各有自己的默认账号
            items.First(c => c.Client == "100" && c.User == "U2").IsDefault = true;
            items.First(c => c.Client == "300" && c.User == "U4").IsDefault = true;
            items.First(c => c.Client == "500" && c.User == "U1").IsDefault = true;

            var groups = AccountService.GroupByClient(items, uuid);
            if (groups.Count != 3) throw new InvalidOperationException("应分出 3 个客户端组");
            if (groups[0].Client != "100" || groups[1].Client != "300" || groups[2].Client != "500")
                throw new InvalidOperationException("客户端应按数值升序");
            if (groups[0].Accounts.Count != 4 || groups[1].Accounts.Count != 4 || groups[2].Accounts.Count != 2)
                throw new InvalidOperationException("各组账号数不正确");
            if (!groups[0].Accounts[0].IsDefault || groups[0].Accounts[0].User != "U2")
                throw new InvalidOperationException("组内默认账号应排在最前");

            // 跨客户端同名账号是彼此独立的凭据
            if (items.Count(c => c.User == "U1") != 3)
                throw new InvalidOperationException("跨客户端同名账号应各自独立");

            // 其它系统的凭据不得混入
            items.Add(new Credential { SystemUuid = "other-system", Client = "900", User = "X1" });
            if (AccountService.GroupByClient(items, uuid).Count != 3)
                throw new InvalidOperationException("不应混入其它系统");
        });

        // 9c. 保存维度：客户端 + 姓名 + 账号 + 密码 + 登录语言；唯一键=客户端+账号
        //     （姓名/密码/语言均为属性，随条保存、覆盖时更新、跨客户端互不影响）；
        //     登录前按右键「客户端 → 姓名(账号)」分组切换。
        Check("保存维度（客户端+姓名+账号+密码+语言 / 账号唯一 / 其余为属性）", () =>
        {
            var original = AppPaths.Root;
            var sandbox = Path.Combine(original, "selftest-dimensions");
            try
            {
                AppPaths.OverrideRoot(Path.Combine(sandbox, "data"));
                Directory.CreateDirectory(AppPaths.Root);
                var vault = new VaultService();
                vault.Initialize("dimension-test");

                const string uuid = "sys-dim";
                // 用户场景：客户端 100 存账户 1-4，客户端 300 存账户 1-4，各带姓名+密码+登录语言
                var matrix = new (string Client, string User, string Name, string Pw, string Lang)[]
                {
                    ("100", "U1", "张三", "pw100-1", "ZH"), ("100", "U2", "李四", "pw100-2", "EN"),
                    ("100", "U3", "王五", "pw100-3", "ZH"), ("100", "U4", "赵六", "pw100-4", "ZH"),
                    ("300", "U1", "张三", "pw300-1", "EN"), ("300", "U2", "李四", "pw300-2", "ZH"),
                    ("300", "U3", "王五", "pw300-3", "ZH"), ("300", "U4", "赵六", "pw300-4", "EN"),
                };
                foreach (var m in matrix)
                    if (!AccountService.Save(vault, new Credential
                        {
                            SystemUuid = uuid, Client = m.Client, User = m.User,
                            DisplayName = m.Name, Password = m.Pw, Language = m.Lang, Remember = true
                        }, out var e))
                        throw new InvalidOperationException($"保存失败 {m.Client}/{m.User}: {e}");

                // 客户端+姓名+账号+密码+语言 五个维度全部落库
                if (vault.Items.Count(c => c.SystemUuid == uuid) != 8)
                    throw new InvalidOperationException("应保存 8 条凭据");
                var c100u1 = vault.GetByUser(uuid, "100", "U1") ?? throw new InvalidOperationException("缺 100/U1");
                if (c100u1.DisplayName != "张三" || c100u1.Password != "pw100-1" || c100u1.Language != "ZH")
                    throw new InvalidOperationException("姓名/密码/语言未随条保存");
                var c100u2 = vault.GetByUser(uuid, "100", "U2") ?? throw new InvalidOperationException("缺 100/U2");
                if (c100u2.Language != "EN")
                    throw new InvalidOperationException("同客户端不同账号可有各自登录语言");
                var c300u1 = vault.GetByUser(uuid, "300", "U1") ?? throw new InvalidOperationException("缺 300/U1");
                if (c300u1.Password != "pw300-1" || c300u1.Language != "EN")
                    throw new InvalidOperationException("跨客户端同名账号应各自独立（密码/语言不同）");

                // 唯一键=客户端+账号：同客户端同账号再存 → 覆盖，条数不变，姓名/密码/语言被更新
                if (!AccountService.Save(vault, new Credential
                    {
                        SystemUuid = uuid, Client = "100", User = "U1",
                        DisplayName = "张三改", Password = "newpw", Language = "EN", Remember = true
                    }, out _))
                    throw new InvalidOperationException("覆盖保存失败");
                if (vault.Items.Count(c => c.SystemUuid == uuid) != 8)
                    throw new InvalidOperationException("同客户端同账号应覆盖而非新增");
                var changed = vault.GetByUser(uuid, "100", "U1")!;
                if (changed.DisplayName != "张三改" || changed.Password != "newpw" || changed.Language != "EN")
                    throw new InvalidOperationException("覆盖后姓名/密码/语言未更新");

                // 登录前右键分组数据：2 组各 4 条，显示串为「姓名 (账号)」
                var groups = AccountService.GroupByClient(vault.Items, uuid);
                if (groups.Count != 2 || groups[0].Accounts.Count != 4 || groups[1].Accounts.Count != 4)
                    throw new InvalidOperationException("右键分组应为 2 个客户端各 4 条");
                if (!groups[0].Accounts.Any(a => a.Display == "李四 (U2)"))
                    throw new InvalidOperationException("显示串应为『姓名 (账号)』");

                // 右键菜单整行：客户端（纯数字） · 账号（姓名） · 语言；无"客户端"前缀、无"（默认）"字样
                if (AccountService.FormatEntryLine(new Credential { Client = "500", User = "DEMO_USER", Language = "ZH" })
                    != "500 · DEMO_USER · ZH")
                    throw new InvalidOperationException("菜单整行应为『500 · DEMO_USER · ZH』");
                if (AccountService.FormatEntryLine(new Credential { Client = "300", User = "SYSD", DisplayName = "张三", Language = "EN", IsDefault = true })
                    != "300 · SYSD（张三） · EN")
                    throw new InvalidOperationException("默认账号也不得附加『（默认）』字样");
                if (AccountService.FormatAccountBrief(new Credential { User = "SYSD", DisplayName = "张三", Language = "EN" })
                    != "SYSD（张三） · EN")
                    throw new InvalidOperationException("菜单简要串应为『账号（姓名） · 语言』");
                if (AccountService.FormatAccountBrief(new Credential { User = "SYSD", Language = "ZH" })
                    != "SYSD · ZH")
                    throw new InvalidOperationException("姓名为空时菜单应省略括号");
                if (AccountService.FormatAccountBrief(new Credential { User = "SYSD", DisplayName = "张三" })
                    != "SYSD（张三） · ZH")
                    throw new InvalidOperationException("语言为空应按 ZH");

                // 右键账号主项文字不含语言；语言由二级菜单提供（ZH/EN）
                if (AccountService.FormatEntryLineNoLang(new Credential { Client = "900", User = "SYSD", DisplayName = "Nick", Language = "ZH" })
                    != "900 · SYSD（Nick）")
                    throw new InvalidOperationException("主项文字应去掉语言，形如『900 · SYSD（Nick）』");
                if (AccountService.FormatEntryLineNoLang(new Credential { Client = "800", User = "SYSD", Language = "EN" })
                    != "800 · SYSD")
                    throw new InvalidOperationException("无姓名主项应为『800 · SYSD』");
                if (!AccountService.LoginLanguages.SequenceEqual(new[] { "ZH", "EN" }))
                    throw new InvalidOperationException("语言二级菜单应为 ZH / EN");

                // 删除账号：同名组保留带姓名的条目，并把被删条目的密码/语言/Tcode 合并进去
                var delNoName = new Credential { SystemUuid = "u", Client = "800", User = "225048040",
                                                  Password = "pw-a", Language = "EN", Tcode = "SU01" };
                var delNamed = new Credential { SystemUuid = "u", Client = "800", User = "225048040",
                                                 DisplayName = "Selena", Password = "", Language = "ZH" };
                var delKeeper = AccountService.PickDeletionKeeper(new[] { delNamed });
                if (delKeeper is null || !ReferenceEquals(delKeeper, delNamed))
                    throw new InvalidOperationException("删除时应保留带姓名的那条");
                AccountService.MergeInto(delKeeper, delNoName);
                if (delKeeper.Password != "pw-a" || delKeeper.Language != "ZH" || delKeeper.Tcode != "SU01" || delKeeper.DisplayName != "Selena")
                    throw new InvalidOperationException("删除合并应补齐空字段(密码/Tcode)、保留已有语言与姓名");
                if (AccountService.PickDeletionKeeper(new[] { delNoName }) is not null)
                    throw new InvalidOperationException("同名组都不带姓名时应整体删除（keeper 为 null）");

                // 默认登录项（带 Enter）与平铺项去重：同系统+同客户端+同账号视为同一条
                var defItem = new Credential { SystemUuid = "u", Client = "800", User = "SYSD", DisplayName = "Nick", Language = "ZH", IsDefault = true };
                if (!AccountService.IsSameAccount(defItem, new Credential { SystemUuid = "u", Client = "800", User = "sysd" }))
                    throw new InvalidOperationException("同账号（大小写不同）应判定为同一条，平铺项须跳过避免重复");
                if (AccountService.IsSameAccount(defItem, new Credential { SystemUuid = "u", Client = "900", User = "SYSD" }))
                    throw new InvalidOperationException("不同客户端的同名账号是不同条，不应跳过");
                if (AccountService.IsSameAccount(defItem, new Credential { SystemUuid = "u", Client = "800", User = "OTHER" }))
                    throw new InvalidOperationException("同客户端不同账号不应跳过");

                sb.AppendLine("      八条(100/300 各 1-4)全部保存；跨客户端同名账号独立；同账号覆盖；语言随条；菜单整行『客户端 账号（姓名）·语言』无默认字样；默认项与平铺项去重正确");
            }
            finally
            {
                AppPaths.OverrideRoot(original);
                try { Directory.Delete(sandbox, true); } catch { }
            }
        });

        Check("登录过的客户端记录（去重/排序/空值）", () =>
        {
            var sys = new SapSystem { Uuid = "lc-u", Name = "客户端历史", Sid = "DQ1", Host = "1.2.3.4" };
            if (!AccountService.MarkLoggedInClient(sys, "500")) throw new InvalidOperationException("首次记录应返回 true");
            AccountService.MarkLoggedInClient(sys, "300");
            AccountService.MarkLoggedInClient(sys, "800");
            if (!sys.LoggedInClients.SequenceEqual(new[] { "300", "500", "800" }))
                throw new InvalidOperationException("应按客户端号数值升序");
            // 重复（含大小写/空白差异）不得再次加入
            if (AccountService.MarkLoggedInClient(sys, " 500 ")) throw new InvalidOperationException("空白差异应视为重复");
            if (AccountService.MarkLoggedInClient(sys, "800")) throw new InvalidOperationException("重复客户端不应新增");
            if (sys.LoggedInClients.Count != 3) throw new InvalidOperationException("去重后仍应为 3 条");
            // 空值忽略
            if (AccountService.MarkLoggedInClient(sys, "  ")) throw new InvalidOperationException("空客户端应忽略");
            if (AccountService.MarkLoggedInClient(sys, null)) throw new InvalidOperationException("null 客户端应忽略");
            // 非数字客户端排最后
            AccountService.MarkLoggedInClient(sys, "ABC");
            if (sys.LoggedInClients.Last() != "ABC") throw new InvalidOperationException("非数字客户端应排在最后");
            sb.AppendLine("      成功登录客户端去重、数值升序、非数字排后、空值忽略均正确");
        });

        // 9. 命令行密码：默认开启 + 一次性迁移 + 尊重用户手动关闭
        // 9. 登录框标题两种格式 + .sap 不携带密码
        Check("登录框标题识别与 .sap 无密码", () =>
        {
            // 格式①：命令行 -system 启动（实测标题）
            if (!LogonDialogGuard.TryParseLogonTitle("SAP GUI 快捷方式 - 登录 (PRD, 800, ZH, )", out var a) ||
                a.Sid != "PRD" || a.Client != "800" || a.Language != "ZH")
                throw new InvalidOperationException("格式①解析失败");

            // 客户端必须是数字，否则是别种弹框
            if (LogonDialogGuard.TryParseLogonTitle("系统标识未知 (PRD, abc)", out _))
                throw new InvalidOperationException("非数字客户端不应被接受");
            if (LogonDialogGuard.TryParseLogonTitle("SAP Easy Access", out _))
                throw new InvalidOperationException("无括号标题不应被接受");

            // 格式②：.sap 启动，标题即显示名（实测 "DEMO PRD"）
            var guard = new LogonDialogGuard("PRD", "800", "200002", "secret", new[] { "C:////SAP" }, "DEMO PRD");
            var info = guard.MatchTitle("DEMO PRD");
            if (info is null) throw new InvalidOperationException("格式②（显示名）未被识别");
            if (info.Value.Sid != "PRD" || info.Value.Client != "800")
                throw new InvalidOperationException("格式② 补全的 SID/客户端不正确");

            // 大小写与首尾空格应容忍
            if (guard.MatchTitle("  demo prd ") is null)
                throw new InvalidOperationException("显示名匹配应忽略大小写与首尾空格");

            // 别的系统的显示名不应命中
            var other = new LogonDialogGuard("QAS", "300", "u", "p", new[] { "C:////SAP" }, "DEMO_QAS");
            if (other.MatchTitle("DEMO PRD") is not null)
                throw new InvalidOperationException("不同系统的显示名被误匹配");

            // 回归：未传入 displayName 时，纯显示名标题（.sap 路径）必须匹配失败。
            // 这正是 v9 发布后「仍弹密码框」的根因——LaunchAsync 构造 guard 漏传了 displayName。
            var noName = new LogonDialogGuard("PRD", "800", "200002", "secret", new[] { "C:////SAP" });
            if (noName.MatchTitle("DEMO PRD") is not null)
                throw new InvalidOperationException("未传 displayName 时不应匹配显示名标题（会导致 .sap 路径无法自动填密码）");

            // 目标一致性：SID 与客户端不符必须拒绝
            if (guard.Matches(new LogonDialogInfo("QAS", "800", "", ""), out _))
                throw new InvalidOperationException("SID 不符却被接受");
            if (guard.Matches(new LogonDialogInfo("PRD", "300", "", ""), out _))
                throw new InvalidOperationException("客户端不符却被接受");

            // .sap 不得携带密码
            var sys = new SapSystem { Uuid = "u1", Name = "演示系统A", Sid = "DQ1", Host = "192.0.2.10", Port = 3200 };
            var content = ShortcutFileBuilder.BuildContent(sys,
                new Credential { User = "SV01", Password = "TOP-SECRET" }, new AppSettings(), "500", "ZH", false);
            if (content.Contains("Password="))
                throw new InvalidOperationException(".sap 不应包含密码行");
            if (content.Contains("TOP-SECRET"))
                throw new InvalidOperationException(".sap 不应包含密码内容");
            if (!content.Contains("Name=SV01")) throw new InvalidOperationException("用户名应保留");
            if (!content.Contains("Description=演示系统A")) throw new InvalidOperationException("Description 应保留");

            sb.AppendLine("      两种标题格式均识别、跨系统不误匹配、.sap 无密码");
        });

        // 9. 复用会话判定回归（本次用户反馈的核心缺陷）
        Check("复用会话时仍能判定登录成功", () =>
        {
            var sessions = NativeMethods.GetSessionWindows();
            var existing = sessions.FirstOrDefault(w => LaunchService.TitleMatchesSid(w.title, "PRD"));
            if (existing.title is null)
            {
                sb.AppendLine("      \u5f53\u524d\u65e0 PRD \u4f1a\u8bdd\uff0c\u8df3\u8fc7\u5b9e\u65f6\u6821\u9a8c");
                return;
            }

            var before = sessions.Select(w => w.handle).ToHashSet();
            var system = new SapSystem { Name = "DEMO PRD", Sid = "PRD" };

            // 场景：会话已存在，启动器进程已退出交接，且不会开出新窗口
            var launcher = Process.Start("cmd.exe", "/c exit");
            launcher?.WaitForExit();

            var (ok, how) = LaunchService.WaitForSessionAsync(before, true, system, launcher, 8000,
                CancellationToken.None).GetAwaiter().GetResult();

            sb.AppendLine($"      \u5df2\u6709\u4f1a\u8bdd\u3001\u65e0\u65b0\u7a97\u53e3\u3001\u542f\u52a8\u5668\u5df2\u9000\u51fa \u2192 \u5224\u5b9a={how}");
            if (!ok) throw new InvalidOperationException("复用场景被误判为失败，会错误降级到 L3 丢掉密码");
        });

        // 9. 可编辑下拉（客户端手工输入）
        Check("客户端下拉支持手工输入", () =>
        {
            // 独立创建的控件不会自动套用 Application 级隐式样式，显式取出再赋
            var style = Application.Current.TryFindResource(typeof(System.Windows.Controls.ComboBox)) as Style;
            if (style is null) throw new InvalidOperationException("未找到 ComboBox 隐式样式");

            var editableCombo = new System.Windows.Controls.ComboBox { IsEditable = true, Style = style };
            editableCombo.ItemsSource = new[] { "100", "200", "300" };
            editableCombo.ApplyTemplate();

            var editableBox = editableCombo.Template.FindName("PART_EditableTextBox", editableCombo)
                as System.Windows.Controls.TextBox;
            if (editableBox is null)
                throw new InvalidOperationException("模板缺少 PART_EditableTextBox，IsEditable 无效，无法手工输入");
            if (editableBox.Visibility != Visibility.Visible)
                throw new InvalidOperationException("编辑态下输入框未显示，实际 " + editableBox.Visibility);

            var plain = new System.Windows.Controls.ComboBox { Style = style };
            plain.ApplyTemplate();
            var plainBox = plain.Template.FindName("PART_EditableTextBox", plain) as System.Windows.Controls.TextBox;
            if (plainBox is not null && plainBox.Visibility == Visibility.Visible)
                throw new InvalidOperationException("非编辑态输入框应隐藏");

            // 手工输入应同步到 Text
            editableBox.Text = "205";
            if (editableCombo.Text != "205")
                throw new InvalidOperationException("手工输入未同步到 ComboBox.Text，实际 " + editableCombo.Text);

            sb.AppendLine("      模板含 PART_EditableTextBox，输入 205 同步成功");
        });

        // 8b. 账号登录菜单共享构建（快速搜索与主窗口复用）：去重 + 语言二级项
        Check("账号登录菜单共享构建（去重/语言子项）", () =>
        {
            var uuid = "SELFTEST-MENU-" + Guid.NewGuid().ToString("N");
            var a1 = new Credential { SystemUuid = uuid, Client = "100", User = "DEMO_A", DisplayName = "演示甲", Language = "ZH", IsDefault = true };
            var a2 = new Credential { SystemUuid = uuid, Client = "100", User = "DEMO_B", DisplayName = "演示乙", Language = "EN" };
            var a3 = new Credential { SystemUuid = uuid, Client = "300", User = "DEMO_C", Language = "ZH" };
            var list = new List<Credential> { a1, a2, a3 };

            var items = AccountLoginMenu.BuildAdditionalAccountItems(list, uuid, a1,
                () => null, (_, _, _) => Task.CompletedTask, () => { });

            // a1 为默认项，不应在平铺列表里重复出现
            if (items.Count != 2) throw new InvalidOperationException($"平铺账号数应为 2，实际 {items.Count}");
            if (items.Any(i => (i.Header?.ToString() ?? "").Contains("DEMO_A")))
                throw new InvalidOperationException("默认账号在平铺列表中重复出现");
            if (items.Any(i => !AccountService.LoginLanguages.All(l => i.Items.OfType<System.Windows.Controls.MenuItem>().Any(m => m.Header?.ToString() == l))))
                throw new InvalidOperationException("账号项缺少 ZH/EN 语言二级菜单");
            sb.AppendLine("      默认账号已去重，其余 2 条均含 ZH/EN 子菜单");
        });

        // 9. 窗口 XAML 实例化
        MainWindow? main = null;
        Check("主窗口 XAML", () => { main = new MainWindow(); });
        Check("解锁/设置主密码对话框", () =>
        {
            _ = new Views.VaultDialog(Views.VaultMode.Unlock);
            _ = new Views.VaultDialog(Views.VaultMode.Setup);
            _ = new Views.VaultDialog(Views.VaultMode.Change);
        });
        Check("连接属性对话框", () => { _ = new Views.EntryEditorWindow(null, null); });
        if (main is not null) Check("设置对话框", () => { _ = new Views.SettingsWindow(main!); });
        Check("批量登录窗口", () => { _ = new Views.BatchWindow(new List<SapSystem>()); });
        Check("快速搜索窗口", () =>
        {
            _ = new Views.QuickSearchWindow(new List<SapSystem>(), (_, _, _) => Task.CompletedTask);
        });
        // 回归：Window.Close() 期间 Deactivated 处理器曾再次调用 Close()，
        // 触发「Cannot set Visibility ... while a Window is closing」。统一关闭入口必须可重入。
        Check("快速搜索窗口关闭防重入", () =>
        {
            var win = new Views.QuickSearchWindow(new List<SapSystem>(), (_, _, _) => Task.CompletedTask);
            win.Show();
            try
            {
                var method = typeof(Views.QuickSearchWindow).GetMethod("RequestClose",
                    System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.NonPublic);
                if (method is null) throw new InvalidOperationException("缺少统一关闭入口 RequestClose");
                method.Invoke(win, null);   // 第一次：正常关闭
                method.Invoke(win, null);   // 第二次：必须静默返回
            }
            finally
            {
                try { win.Close(); } catch { /* 已关闭 */ }
            }
        });
        Check("脚本管理窗口", () => { _ = new Views.ScriptsWindow(null); });
        Check("导入窗口", () => { _ = new Views.ImportWindow(); });
        Check("关于窗口", () => { _ = new Views.AboutWindow(); });
        Check("更新提示窗口", () =>
        {
            var release = new ReleaseInfo("v9.9.9", "Test", DateTimeOffset.UtcNow,
                "## What's new\n- item", Array.Empty<ReleaseAsset>());
            _ = new Views.UpdatePromptWindow(release);
        });

        // 密码框「小眼睛」：按住显示明文、松开隐藏、密码不丢
        Check("密码框小眼睛按住显示/松开隐藏", () =>
        {
            var pf = new Views.PasswordField();
            pf.Password = "Secret123";
            if (pf.Password != "Secret123") throw new InvalidOperationException("密码读写异常");

            var eye = (System.Windows.Controls.Button)pf.FindName("EyeButton")!;
            var plain = (System.Windows.Controls.TextBox)pf.FindName("InnerPlain")!;

            System.Windows.Input.MouseButtonEventArgs Evt(System.Windows.RoutedEvent re)
                => new(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
                { RoutedEvent = re, Source = eye };

            eye.RaiseEvent(Evt(System.Windows.UIElement.PreviewMouseDownEvent));
            if (plain.Visibility != Visibility.Visible || plain.Text != "Secret123")
                throw new InvalidOperationException("按住眼睛未以明文显示");
            if (pf.Password != "Secret123") throw new InvalidOperationException("按住时取值异常");

            eye.RaiseEvent(Evt(System.Windows.UIElement.PreviewMouseUpEvent));
            if (plain.Visibility == Visibility.Visible)
                throw new InvalidOperationException("松开后未隐藏");
            if (pf.Password != "Secret123") throw new InvalidOperationException("隐藏后密码丢失");
        });
        // 长按排序：移动后重排 SortOrder
        Check("长按排序：移动到目标并重排 SortOrder", () =>
        {
            var a = new SapSystem { Name = "A", SortOrder = 0 };
            var b = new SapSystem { Name = "B", SortOrder = 1 };
            var c = new SapSystem { Name = "C", SortOrder = 2 };
            var list = new List<SapSystem> { a, b, c };
            if (!ReorderUtil.MoveSystem(list, c, a)) throw new InvalidOperationException("系统移动未生效");
            if (c.SortOrder != 0 || a.SortOrder != 1 || b.SortOrder != 2)
                throw new InvalidOperationException("系统 SortOrder 重排错误");

            var g1 = new GroupDef { Name = "g1", SortOrder = 0 };
            var g2 = new GroupDef { Name = "g2", SortOrder = 1 };
            var g3 = new GroupDef { Name = "g3", SortOrder = 2 };
            var gl = new List<GroupDef> { g1, g2, g3 };
            if (!ReorderUtil.MoveGroup(gl, g1, g3)) throw new InvalidOperationException("分组移动未生效");
            if (g2.SortOrder != 0 || g3.SortOrder != 1 || g1.SortOrder != 2)
                throw new InvalidOperationException("分组 SortOrder 重排错误");
        });

        Check("账号显示：姓名(账号) / 无姓名仅账号", () =>
        {
            var withName = new Credential { User = "200002", DisplayName = "张三" };
            if (withName.Display != "张三 (200002)")
                throw new InvalidOperationException("有姓名时显示格式错误：" + withName.Display);

            var noName = new Credential { User = "200002" };
            if (noName.Display != "200002")
                throw new InvalidOperationException("无姓名时应仅显示账号：" + noName.Display);
        });

        Check("凭据克隆保留姓名等所有字段", () =>
        {
            var c = new Credential { User = "u1", DisplayName = "张三", Tcode = "SE16N", IsDefault = true };
            var k = c.Clone();
            if (k.User != "u1" || k.DisplayName != "张三" || k.Tcode != "SE16N" || !k.IsDefault)
                throw new InvalidOperationException("克隆丢失字段（姓名/事务码/默认标记）");
        });

        Check("同名账号条目合并：空姓名不得覆盖有效姓名", () =>
        {
            // 复现实测缺陷：点「新增账号」后输入已存在账号名 → 工作副本出现两条同账号条目，
            // 后保存的空姓名条目经 Upsert 覆盖有效姓名 → 用户看到「姓名无法保存」
            var list = new List<Credential>
            {
                new() { User = "100001", DisplayName = "张三", Password = "pw-a" },
                new() { User = "200002", DisplayName = "Nick", Password = "pw1" },
                new() { User = "100001", Password = "pw-a" } // 重复条目：姓名为空
            };
            EntryEditorWindow.MergeDuplicateAccounts(list);
            if (list.Count != 2)
                throw new InvalidOperationException($"合并后应剩 2 条，实际 {list.Count}");
            var merged = list.First(a => a.User == "100001");
            if (merged.DisplayName != "张三")
                throw new InvalidOperationException("合并后有效姓名被空姓名条目抹掉");
            if (merged.Password != "pw-a")
                throw new InvalidOperationException("合并后密码丢失");
        });

        Check("同名账号条目合并：择优补全与默认标记", () =>
        {
            var list = new List<Credential>
            {
                new() { User = "u1", Password = "oldpw" },                    // 先：无姓名
                new() { User = "u1", DisplayName = "李四", Tcode = "SE16N", IsDefault = true } // 后：信息全
            };
            EntryEditorWindow.MergeDuplicateAccounts(list);
            if (list.Count != 1)
                throw new InvalidOperationException($"合并后应剩 1 条，实际 {list.Count}");
            var m = list[0];
            if (m.DisplayName != "李四" || m.Tcode != "SE16N" || m.Password != "oldpw" || !m.IsDefault)
                throw new InvalidOperationException("合并未逐项择优保留（姓名/事务码/密码/默认标记）");
        });

        Check("同名账号条目合并：不同账号不受影响", () =>
        {
            var list = new List<Credential>
            {
                new() { User = "a", DisplayName = "甲" },
                new() { User = "b", DisplayName = "乙" },
                new() { User = "c" }
            };
            EntryEditorWindow.MergeDuplicateAccounts(list);
            if (list.Count != 3)
                throw new InvalidOperationException($"无重复时不应删减条目，实际剩 {list.Count}");
        });

        Check("粘贴新建：「复制连接信息」分享文本往返（直连/路由/负载均衡）", () =>
        {
            // 直连：完整字段往返
            var src = new SapSystem
            {
                Name = "演示系统A", Sid = "DQ1", Host = "192.0.2.10", Port = 3200,
                Kind = ConnKind.Direct, LastClient = "500", Memo = "沙箱说明"
            };
            var direct = ConnectionPasteParser.TryParse(ExportImportService.BuildShareText(src, "SY01"));
            if (direct is null || direct.System.Kind != ConnKind.Direct ||
                direct.System.Name != "演示系统A" || direct.System.Sid != "DQ1" ||
                direct.System.Host != "192.0.2.10" || direct.System.Port != 3200 ||
                direct.System.LastClient != "500" || direct.System.Memo != "沙箱说明")
                throw new InvalidOperationException("直连分享文本往返解析错误");

            // 经 Router
            var rSrc = new SapSystem
            {
                Name = "远程系统", Sid = "TST", Host = "192.0.2.20", Port = 3200,
                Router = "1.2.3.4", Kind = ConnKind.Router
            };
            var router = ConnectionPasteParser.TryParse(ExportImportService.BuildShareText(rSrc, null));
            if (router is null || router.System.Kind != ConnKind.Router ||
                router.System.Router != "1.2.3.4" || router.System.Host != "192.0.2.20")
                throw new InvalidOperationException("Router 分享文本往返解析错误");

            // 消息服务器
            var mSrc = new SapSystem
            {
                Name = "集团PRD", Sid = "PRD", MessageServer = "ms.corp.com",
                Port = 3600, Kind = ConnKind.LoadBalanced
            };
            var lb = ConnectionPasteParser.TryParse(ExportImportService.BuildShareText(mSrc, null));
            if (lb is null || lb.System.Kind != ConnKind.LoadBalanced ||
                lb.System.MessageServer != "ms.corp.com" || lb.System.Port != 3600)
                throw new InvalidOperationException("消息服务器分享文本往返解析错误");
        });

        Check("粘贴新建：斜杠连接串解析（直连/路由/负载均衡）", () =>
        {
            var direct = ConnectionPasteParser.TryParse("/H/192.0.2.10/S/3200");
            if (direct is null || direct.System.Kind != ConnKind.Direct ||
                direct.System.Host != "192.0.2.10" || direct.System.Port != 3200)
                throw new InvalidOperationException("直连串解析错误");

            var router = ConnectionPasteParser.TryParse("/H/1.2.3.4/H/192.0.2.10/S/3200");
            if (router is null || router.System.Kind != ConnKind.Router ||
                router.System.Router != "1.2.3.4" || router.System.Host != "192.0.2.10")
                throw new InvalidOperationException("路由串解析错误");

            var lb = ConnectionPasteParser.TryParse("/M/mshost.corp.com/S/3600/G/SPACE");
            if (lb is null || lb.System.Kind != ConnKind.LoadBalanced ||
                lb.System.MessageServer != "mshost.corp.com" || lb.System.Port != 3600 ||
                !lb.System.Memo.Contains("SPACE"))
                throw new InvalidOperationException("负载均衡串解析错误");

            var prefixed = ConnectionPasteParser.TryParse("conn=/H/192.0.2.10/S/3200");
            if (prefixed is null || prefixed.System.Host != "192.0.2.10")
                throw new InvalidOperationException("conn= 前缀未剥离");
        });

        Check("粘贴新建：host:port / SID 多段 / 无效输入", () =>
        {
            var ep = ConnectionPasteParser.TryParse("192.0.2.10:3200");
            if (ep is null || ep.System.Host != "192.0.2.10" || ep.System.Port != 3200)
                throw new InvalidOperationException("host:port 解析错误");

            var bare = ConnectionPasteParser.TryParse("192.0.2.20");
            if (bare is null || bare.System.Port != 3200)
                throw new InvalidOperationException("裸主机应默认端口 3200");

            var three = ConnectionPasteParser.TryParse("DQ1 192.0.2.10 3200");
            if (three is null || three.System.Sid != "DQ1" || three.System.Host != "192.0.2.10")
                throw new InvalidOperationException("SID 主机 端口 解析错误");

            var twoSid = ConnectionPasteParser.TryParse("TST,192.0.2.10");
            if (twoSid is null || twoSid.System.Sid != "TST" || twoSid.System.Port != 3200)
                throw new InvalidOperationException("SID,主机 两段解析错误");

            var hostPort = ConnectionPasteParser.TryParse("sap.corp.com 3600");
            if (hostPort is null || hostPort.System.Host != "sap.corp.com" || hostPort.System.Port != 3600)
                throw new InvalidOperationException("主机 端口 两段解析错误");

            foreach (var bad in new[] { null, "", "hello world", "这是一段说明文字", "a b c d" })
                if (ConnectionPasteParser.TryParse(bad) is not null)
                    throw new InvalidOperationException($"无效输入不应解析成功：{bad}");
        });

        Check("凭据姓名/密码写盘后能读回", () =>
        {
            var original = AppPaths.Root;
            var sandbox = Path.Combine(original, "selftest-persist");
            try
            {
                Directory.CreateDirectory(sandbox);
                AppPaths.OverrideRoot(Path.Combine(sandbox, "data"));
                Directory.CreateDirectory(AppPaths.Root);

                var v = new VaultService();
                v.Initialize("pwd-123456");
                AccountService.Save(v, new Credential
                {
                    SystemUuid = "u9", Client = "300", User = "U9",
                    Password = "secret", DisplayName = "张三", Remember = true
                }, out var saveErr);
                if (!string.IsNullOrEmpty(saveErr)) throw new InvalidOperationException(saveErr);

                var v2 = new VaultService();
                if (!v2.Unlock("pwd-123456", out var unlockErr))
                    throw new InvalidOperationException("解锁失败：" + unlockErr);

                var got = v2.GetAll("u9", "300").FirstOrDefault();
                if (got is null) throw new InvalidOperationException("读不到账号");
                if (got.DisplayName != "张三")
                    throw new InvalidOperationException("姓名未持久化：" + got.DisplayName);
                if (got.Password != "secret")
                    throw new InvalidOperationException("密码未持久化");
            }
            finally
            {
                AppPaths.OverrideRoot(original);
            }
        });

        Check("输入框 / 分组选择", () =>
        {
            _ = new Views.InputDialog("测试", "名称", "值");
            _ = new Views.GroupPickerDialog(new[] { "A", "B" }, "A");
        });

        Check("登录队列：连续点击按序执行且不并发", () =>
        {
            Task.Run(() =>
            {
                var q = new LoginQueue();
                var order = new List<int>();
                int active = 0, maxActive = 0;
                var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var first = q.EnqueueAsync(async _ =>
                {
                    Interlocked.Increment(ref active);
                    maxActive = Math.Max(maxActive, active);
                    order.Add(1);
                    await gate.Task;
                    Interlocked.Decrement(ref active);
                });
                var second = q.EnqueueAsync(async _ =>
                {
                    Interlocked.Increment(ref active);
                    maxActive = Math.Max(maxActive, active);
                    order.Add(2);
                    await Task.Delay(20);
                    Interlocked.Decrement(ref active);
                });
                var third = q.EnqueueAsync(_ => { order.Add(3); return Task.CompletedTask; });
                if (q.PendingCount != 2 || !q.IsRunning) throw new InvalidOperationException("队列状态不正确");
                gate.SetResult();
                Task.WaitAll(first, second, third);
                if (maxActive != 1) throw new InvalidOperationException("出现并发登录");
                if (!order.SequenceEqual(new[] { 1, 2, 3 })) throw new InvalidOperationException("执行顺序不是 FIFO");
                if (q.IsRunning || q.PendingCount != 0) throw new InvalidOperationException("队列未清空");
            }).GetAwaiter().GetResult();
        });

        Check("登录队列：取消的排队项不会执行", () =>
        {
            Task.Run(() =>
            {
                var q = new LoginQueue();
                var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var cts = new CancellationTokenSource();
                int ran = 0;
                var first = q.EnqueueAsync(_ => gate.Task);
                var second = q.EnqueueAsync(_ => { ran++; return Task.CompletedTask; }, cts.Token);
                cts.Cancel();
                gate.SetResult();
                Task.WaitAll(first, second);
                if (ran != 0) throw new InvalidOperationException("已取消的排队项仍被执行");
            }).GetAwaiter().GetResult();
        });

        sb.AppendLine();
        sb.AppendLine($"===== 结果：通过 {pass} 项，失败 {fail} 项 =====");

        var report = sb.ToString();
        try
        {
            AppPaths.EnsureAll();
            var file = Path.Combine(AppPaths.Logs, $"selftest-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            File.WriteAllText(file, report, Encoding.UTF8);
            File.WriteAllText(Path.Combine(AppPaths.Root, "selftest-latest.txt"), report, Encoding.UTF8);
            Log.Info($"自检完成：通过 {pass}，失败 {fail}，报告 {file}");
        }
        catch { }

        return report;
    }

    /// <summary>把各窗口离屏渲染成 PNG，用于视觉核对（不弹窗、不影响用户当前操作）。</summary>
    public static List<string> CaptureShots(string dir)
    {
        Directory.CreateDirectory(dir);
        var files = new List<string>();

        void Shot(string name, Func<Window> factory, double width)
        {
            try
            {
                var win = factory();
                var background = win.Background;
                var content = (FrameworkElement)win.Content;
                var dataContext = content.DataContext; // 重新挂载会丢失继承的 DataContext
                win.Content = null;

                // 内容根节点通常透明，离屏渲染需补窗口底色
                var host = new System.Windows.Controls.Border { Background = background, Child = content, DataContext = dataContext };
                // 用窗口自身尺寸布局：Grid 的 * 行在无限高度测量下会塌成 0
                var w = win.Width > 0 ? win.Width : width;
                host.Measure(new Size(w, double.PositiveInfinity));
                // SizeToContent 的窗口 Height 为 NaN，改用期望高度（受 MaxHeight 约束）
                var desired = host.DesiredSize.Height;
                var cap = double.IsNaN(win.MaxHeight) ? double.PositiveInfinity : win.MaxHeight;
                var h = !double.IsNaN(win.Height) && win.Height > 0
                    ? win.Height
                    : Math.Min(desired, cap);
                host.Arrange(new Rect(0, 0, w, h));
                host.UpdateLayout();

                var bmp = new RenderTargetBitmap((int)w, (int)Math.Ceiling(h), 96, 96,
                    System.Windows.Media.PixelFormats.Pbgra32);
                bmp.Render(host);

                var file = Path.Combine(dir, name + ".png");
                using var fs = File.Create(file);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                encoder.Save(fs);
                files.Add(file);
            }
            catch (Exception ex)
            {
                files.Add($"[FAIL] {name}: {ex.Message}");
            }
        }

        var main = new MainWindow();
        Shot("main", () => main, 1140);

        // 多账号编辑器：沙箱凭据库，不触碰真实数据
        var savedRoot = AppPaths.Root;
        try
        {
            AppPaths.OverrideRoot(Path.Combine(dir, "shot-vault"));
            Directory.CreateDirectory(AppPaths.Root);
            AppServices.Vault.Initialize("shot-only");

            var sys = new SapSystem { Uuid = "shot-sys", Name = "演示系统A", Sid = "DQ1", LastClient = "300" };

            // 演示「同一连接 × 多客户端 × 多账号」矩阵，账号名全部为虚构 DEMO 数据
            var demoGroups = new (string Client, string[] Users)[]
            {
                ("100", new[] { "DEMO_USER_A", "DEMO_USER_B", "DEMO_USER_C" }),
                ("300", new[] { "DEMO_USER_D", "DEMO_USER_E", "DEMO_USER_F", "DEMO_USER_G" }),
                ("500", new[] { "DEMO_USER_H", "DEMO_USER_I" })
            };
            foreach (var row in demoGroups)
            {
                for (int i = 0; i < row.Users.Length; i++)
                {
                    AppServices.Vault.Upsert(new Credential
                    {
                        SystemUuid = sys.Uuid,
                        Client = row.Client,
                        User = row.Users[i],
                        Password = "x",
                        Remember = true,
                        IsDefault = i == 0
                    });
                }
            }
            sys.DefaultUser = "DEMO_USER_D";

            Shot("editor-multi", () => new Views.EntryEditorWindow(sys, AppServices.Vault.Get("shot-sys", "300")), 720);
        }
        finally
        {
            AppPaths.OverrideRoot(savedRoot);
            try { Directory.Delete(Path.Combine(dir, "shot-vault"), true); } catch { }
        }
        Shot("vault-setup", () => new Views.VaultDialog(Views.VaultMode.Setup), 440);
        Shot("entry-editor", () => new Views.EntryEditorWindow(null, null), 720);
        Shot("settings", () => new Views.SettingsWindow(main), 720);
        Shot("scripts", () => new Views.ScriptsWindow(null), 880);
        Shot("batch", () => new Views.BatchWindow(new List<SapSystem>()), 660);
        Shot("import", () => new Views.ImportWindow(), 640);
        Shot("about", () => new Views.AboutWindow(), 520);
        Shot("quicksearch", () => new Views.QuickSearchWindow(new List<SapSystem>(), (_, _, _) => Task.CompletedTask), 604);

        return files;
    }
}
