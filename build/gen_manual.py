# -*- coding: utf-8 -*-
"""生成《SAP 登录管理器 操作使用手册（中英双语）》PDF 排版配置。
输出 build/manual_config.json，供 pdfkit pdf_create --config 使用。
"""
import json
import os
import sys
from datetime import datetime

# 手册封面版本号与日期取生成时刻；程序「关于」窗口的 GURURU 版本号取 exe 构建时刻。
# 发布时传 --tag=GURURUYYYYMMDDHHMM，使手册与 exe 的「关于」版本号完全一致。
_tag_arg = next((a for a in sys.argv if a.startswith("--tag=")), None)
BUILD_TAG = _tag_arg.split("=", 1)[1] if _tag_arg else "GURURU" + datetime.now().strftime("%Y%m%d%H%M")
DOC_DATE = datetime.now().strftime("%Y-%m-%d")

OUT_PDF = r"E:\WorkBuddy\SAP 登陆器\SAP登录管理器-操作使用手册-User-Manual.pdf"
FONT = r"C:\Windows\Fonts\msyh.ttc"
GREY = "#5a5a5a"
# 手册插图目录：全部截图取自独立的虚构演示数据环境
SHOTS = r"E:\WorkBuddy\SAP 登陆器\docs\manual-shots"

E = []


def title(text, **kw):
    d = {"type": "title", "text": text}
    d.update(kw)
    E.append(d)


def h1(zh, en):
    E.append({"type": "heading", "text": f"{zh} / {en}", "level": 1})


def h2(zh, en):
    E.append({"type": "heading", "text": f"{zh} / {en}", "level": 2})


def p(text, **kw):
    d = {"type": "paragraph", "text": text}
    d.update(kw)
    E.append(d)


def zh(text, **kw):
    p(text, **kw)


def en(text, **kw):
    kw.setdefault("font_color", GREY)
    kw.setdefault("space_after", 10)
    p(text, **kw)


def note(text_zh, text_en):
    p(text_zh, bg_color="#FFF8E1", border_color="#F0C36D")
    en(text_en)


def bq(text):
    E.append({"type": "blockquote", "text": text})


def ul(items, ordered=False):
    E.append({"type": "list", "items": items, "ordered": ordered, "font_size": 10.5})


def kv(pairs, key_width=165):
    E.append({"type": "key_value",
              "pairs": [{"key": k, "value": v} for k, v in pairs],
              "key_width": key_width})


def tbl(headers, rows, col_widths=None):
    d = {"type": "table", "headers": headers, "rows": rows,
         "body_font_size": 9.5, "header_font_size": 10}
    if col_widths:
        d["col_widths"] = col_widths
    E.append(d)


_FIG_NO = 0


def fig(name, caption_zh, caption_en, width=340):
    """插入演示界面截图（图片位于 docs/manual-shots，全部为虚构数据）。

    pdfkit 的 image 元素只给 width 时 ReportLab 会保留原始像素高度导致拉伸，
    因此这里按图片实际宽高比显式给出 height。
    """
    global _FIG_NO
    _FIG_NO += 1
    from PIL import Image as PILImage
    path = os.path.join(SHOTS, name)
    with PILImage.open(path) as im:
        w0, h0 = im.size
    E.append({
        "type": "image",
        "path": path,
        "width": width,
        "height": round(width * h0 / w0, 2),
        "alignment": "center",
        "caption": f"图 {_FIG_NO} / Fig. {_FIG_NO} — {caption_zh} / {caption_en}",
    })


def spacer(h=10):
    E.append({"type": "spacer", "height": h})


def hr():
    E.append({"type": "hr"})


def pb():
    E.append({"type": "page_break"})


# ============================== 封面 ==============================
title("SAP 登录管理器", font_size=30)
p("操作使用手册  |  User Manual", font_size=17, alignment="center", space_after=4)
p("中英双语版 · Chinese-English Bilingual Edition",
  font_size=11, alignment="center", font_color=GREY, space_after=18)
kv([
    ("软件版本 / Version", BUILD_TAG),
    ("发行版本 / Release", "v1.8.0"),
    ("文档日期 / Date", DOC_DATE),
    ("适用平台 / Platform", "Windows 10 / 11（64 位）/ 64-bit"),
    ("SAP 客户端 / SAP GUI", "7.40 及以上（已在 8.0 实测）/ 7.40 or later (verified on 8.0)"),
    ("作者 / Author", "Gururu Nick"),
], key_width=185)
spacer(6)
hr()
bq("本手册为 SAP 登录管理器（SAP Logon Manager）的中英双语操作使用手册，涵盖环境要求、日常操作、"
   "账号与安全管理、便捷功能、故障排查与数据迁移。/ This bilingual manual covers system requirements, "
   "daily operations, account and security management, productivity features, troubleshooting and data migration.")
pb()

# ============================== 目录 ==============================
h1("目录", "Contents")
ul([
    "1. 产品概述 / Product Overview",
    "2. 环境要求 / System Requirements",
    "3. 快速上手 / Getting Started",
    "4. 主界面说明 / Main Window",
    "5. 配置同步 / Configuration Sync",
    "6. 批量登录 / Batch Logon",
    "7. 凭据与账号管理 / Credentials & Account Management",
    "8. 安全机制 / Security Mechanisms",
    "9. 便捷功能 / Productivity Features",
    "10. 登录机制与故障排查 / Logon Mechanism & Troubleshooting",
    "11. 导出、导入与分享 / Export, Import & Sharing",
    "12. 脚本管理 / Script Management",
    "13. 快捷键 / Keyboard Shortcuts",
    "14. 数据存储与迁移 / Data Storage & Migration",
    "15. 隐私与免责声明 / Privacy & Disclaimer",
    "16. 从源码构建 / Build from Source",
    "17. 版本迭代 / Version History",
])
spacer(6)
note("插图声明：本手册所有界面截图均取自独立的演示数据环境，系统名、SID、主机地址、账号、分组与路径全部为虚构示例（IP 采用 RFC 5737 文档保留地址），截图中不含任何真实业务系统、服务器、账号或个人信息。",
     "About the screenshots: every screenshot was captured in an isolated demo environment. System names, "
     "SIDs, hosts, accounts, groups and paths are fabricated examples (IPs use RFC 5737 documentation "
     "ranges). No real systems, servers, accounts or personal data appear in any screenshot.")
pb()

# ============================== 1. 产品概述 ==============================
h1("1. 产品概述", "1. Product Overview")
zh("SAP 登录管理器是一款免安装的 Windows 桌面工具，用于集中管理 SAP Logon 中的系统连接与登录凭据，"
   "实现「双击即登录」，免去每日重复输入账号密码。")
en("SAP Logon Manager is a portable Windows desktop utility that centralizes SAP Logon connections and "
   "credentials, enabling one-click sign-on and eliminating repetitive manual logins.")
zh("核心特性：")
ul([
    "单文件绿色版：双击即用，不写注册表、不安装运行时 / Portable single executable; no registry writes, no runtime install",
    "自动读取本机 SAP Logon 配置，一键同步 / Auto-reads local SAP Logon configuration with one-click sync",
    "凭据经 AES-256-GCM 加密，仅保存在本机 / Credentials protected with AES-256-GCM and stored locally only",
    "支持批量登录、分组收藏、事务码直达、脚本绑定、导入导出 / Batch logon, groups & favorites, transaction shortcuts, script binding, import/export",
    "支持 Windows Hello 与 Windows 账户密码解锁主密码 / Windows Hello and Windows-account-password unlock",
    "支持便携模式，整包拷贝即可换机使用 / Portable mode for migration to another PC",
])
en("The tool only invokes SAP's official executables (sapshcut.exe / saplogon.exe). It does not modify "
   "SAP GUI files nor write back to SAP Logon configuration.", space_before=4)

# ============================== 2. 环境要求 ==============================
h1("2. 环境要求", "2. System Requirements")
kv([
    ("操作系统 / OS", "Windows 10 / 11（64 位）/ Windows 10 / 11 (64-bit)"),
    ("SAP 客户端 / SAP GUI", "SAP GUI for Windows 7.40 及以上（8.0 实测通过）/ 7.40 or later (verified on 8.0)"),
    ("权限 / Privileges", "普通用户即可，无需管理员权限 / Standard user; administrator rights not required"),
    ("网络 / Network", "无需联网；仅在登录 SAP 时访问你的 SAP 服务器 / No Internet access needed; only contacts your SAP server at logon"),
])
zh("本工具仅调用 SAP 官方的 sapshcut.exe / saplogon.exe，不修改 SAP GUI 任何文件，也不会回写你的 SAP Logon 配置。",
   space_before=6)
en("This tool only invokes SAP's official sapshcut.exe / saplogon.exe. It does not modify SAP GUI files "
   "and never writes back to your SAP Logon configuration.")

h2("2.1 SAP GUI 检测与手动指定", "2.1 SAP GUI Detection and Manual Override")
zh("程序启动时自动探测 SAP GUI 安装位置，覆盖以下来源：")
ul([
    "注册表：HKLM / HKCU，含 32 位与 64 位视图（WOW6432Node）。/ Registry: HKLM / HKCU, both 32- and 64-bit views (WOW6432Node).",
    "系统卸载项：显示名含 “SAP GUI” 或 “SAP Front End” 的安装条目。/ Uninstall entries whose display name contains “SAP GUI” or “SAP Front End”.",
    "PATH 环境变量与 SAPGUI_DIR。/ The PATH environment variable and SAPGUI_DIR.",
    "各固定磁盘下的 \\SAP\\FrontEnd\\SAPgui、\\Program Files\\...、\\Program Files (x86)\\...。/ Standard subfolders on every fixed drive.",
], ordered=True)
zh("若仍提示「未检测到 SAP GUI」：打开「设置 → SAP GUI」，点「浏览…」直接选中 saplogon.exe（或 sapshcut.exe），"
   "点「重新检测」确认状态后保存。该路径会被记住，后续启动直接使用。检测失败时诊断信息中会列出已尝试的全部路径。")
en("If SAP GUI is still not detected, open Settings → SAP GUI, click “Browse…” and pick saplogon.exe (or "
   "sapshcut.exe), verify with “Detect again” and save. The path is remembered. When detection fails, the "
   "diagnostics report lists every path that was tried.")
fig("settings-sapgui.png", "设置 → SAP GUI：检测结果与手动指定目录", "Settings → SAP GUI: detected installation and manual override", 400)

# ============================== 3. 快速上手 ==============================
h1("3. 快速上手", "3. Getting Started")
zh("首次使用约需 1 分钟：")
ul([
    "双击 SAP登录管理器.exe 启动程序。/ Double-click SAP登录管理器.exe to launch the program.",
    "主密码是可选的：默认不启用保护，直接进入；需要时勾选「启用主密码保护」并设置至少 6 位。/ The master password is optional: the program opens directly by default; check “Enable master password protection” to set one of at least 6 characters.",
    "点击右上角「自动获取现有配置」（快捷键 F5），扫描本机 SAP Logon 并列出全部系统。/ Click “Sync from SAP Logon” (F5) to scan and list all systems.",
    "双击某个系统（或选中后按 Enter、或右键选「登录」），填入账号密码，勾选「保存密码并自动登录」后保存。/ Double-click a system (or select it and press Enter, or right-click → Log on), enter credentials and check “Save password and log on automatically”.",
    "之后登录只需双击，即直达 SAP 系统界面。/ From then on, a double-click opens the SAP system directly.",
], ordered=True)
note("未启用主密码时，安全性依赖 Windows 账户登录与文件权限（凭据文件仅当前用户可读）；共享电脑上建议启用主密码。"
     "启用后若主密码遗忘，已保存凭据无法恢复（这是加密的设计，不是缺陷），请在「设置 → 数据与诊断」中定期导出加密备份。",
     "Without a master password, protection relies on the Windows account and file permissions (the credential "
     "file is readable by the current user only); enable a master password on shared PCs. If enabled and "
     "forgotten, credentials cannot be recovered by design — export encrypted backups regularly in "
     "Settings → Data & Diagnostics.")
fig("vault-setup.png", "首次启动：主密码默认为可选项，不勾选即可直接进入", "First launch: master password protection is optional and off by default", 300)

# ============================== 4. 主界面说明 ==============================
h1("4. 主界面说明", "4. Main Window")
zh("主界面由顶部工具栏（搜索、自动获取现有配置、批量登录、新增连接、排序）、左侧分组导航（全部系统 / 收藏 / 自定义分组）、"
   "中部系统列表与底部状态栏组成。")
en("The main window consists of a top toolbar (search, sync, batch logon, new connection, sorting), a left "
   "navigation pane (All Systems / Favorites / custom groups), the system list and a status bar.")
fig("main.png", "主界面全貌：工具栏、分组导航、系统列表与状态栏（演示数据）", "Main window: toolbar, group navigation, system list and status bar (demo data)", 440)

h2("4.1 系统列表", "4.1 System List")
zh("每行展示：环境徽标（DEV 绿 / QAS 橙 / PRD 红）· 系统名 · SID · 连接方式 · 上次登录时间 · 客户端 · "
   "通状态指示灯 · 收藏星标；列表行不再显示「登录」文字按钮。双击行、选中按 Enter 或右键菜单「登录」均可登录。行内蓝色文字为该系统当前的默认登录账号；账号绑定姓名后显示为「姓名 (账号)」。")
en("Each row shows: environment badge (DEV green / QAS orange / PRD red), system name, SID, connection "
   "mode, last logon time, client, connectivity dot, favorite star and the logon button. Blue text is the "
   "default account; with a display name bound it renders as “Name (Account)”.")
zh("列表条目与分组均支持长按拖拽排序（见 9.5）。")
en("Items and groups support press-and-drag reordering (see 9.5).")

h2("4.2 环境徽标", "4.2 Environment Badges")
zh("按系统名称与 SID 自动推断环境类型（DEV / QAS / PRD），也可在「编辑连接」中手动指定。生产系统（PRD）默认在登录前弹出二次确认，防止误入生产。")
en("The environment type (DEV / QAS / PRD) is inferred from the system name and SID, and can be set "
   "manually in “Edit Connection”. Production systems require a confirmation before logon to prevent mistakes.")

h2("4.3 连通性指示", "4.3 Connectivity Indicator")
zh("绿色 = 可连通；红色 = 不可达；黄色 = 检测中。经 Router 的系统探测 Router 端口（3299），负载均衡系统探测消息服务器端口（3600）。")
en("Green = reachable; red = unreachable; yellow = probing. Router-based systems probe the Router port "
   "(3299); load-balanced systems probe the message server port (3600).")
fig("main-rows.png", "系统列表：连接参数、客户端与联通状态指示灯", "System list: connection parameters, client and connectivity indicator", 400)

h2("4.4 连通状态即时刷新（v1.6.0 起）", "4.4 Live Connectivity Refresh (since v1.6.0)")
zh("连通状态在下列时机自动重新探测，无需手动刷新：")
ul([
    "窗口回到前台：从托盘恢复、切回本程序时立即探测一次。/ The window returns to the foreground: probing starts immediately when the window is restored from the tray or brought forward.",
    "窗口内有操作：鼠标移动或点击、键盘输入、滚轮滚动，满足节流条件后立即探测。/ Interaction inside the window: mouse move or click, keyboard input or wheel — probing starts as soon as the throttling conditions allow.",
    "节流规则：操作判定窗口 3 秒，两次探测最小间隔 30 秒；窗口隐藏（最小化到托盘）时不探测。/ Throttling: activity window 3 seconds, minimum interval between two probes 30 seconds; no probing while the window is hidden in the tray.",
], ordered=True)
zh("探测方式是 TCP 连接（1.5 秒超时），只连接 SAP 服务器端口，不发送 ICMP ping，也不会触发任何 SAP 登录动作。"
   "若探测被新一轮刷新取代，圆点会回到「未知」而不是停留在「检测中」。")
en("Probing uses a TCP connection (1.5 s timeout) against the SAP server port only — no ICMP ping and no SAP "
   "logon activity. If a probe is superseded by a newer one, the dot returns to “unknown” instead of "
   "staying in “probing”.")

# ============================== 5. 配置同步 ==============================
h1("5. 配置同步", "5. Configuration Sync")
zh("点击「自动获取现有配置」或按 F5，程序会重新读取 %APPDATA%\\SAP\\Common\\SAPUILandscape.xml"
   "（含 <Includes> 引用的文件；旧版安装自动回退读取 saplogon.ini），并与本地清单按下列规则合并：")
en("Click “Sync from SAP Logon” or press F5. The program re-reads %APPDATA%\\SAP\\Common\\SAPUILandscape.xml "
   "(including <Includes> references; older installations fall back to saplogon.ini) and merges it with the "
   "local list using these rules:")
fig("main-toolbar.png", "顶部工具栏的「自动获取现有配置」按钮（快捷键 F5）", "“Sync from SAP Logon” button on the top toolbar (F5)", 440)
kv([
    ("新系统 / New", "追加到列表并标注 NEW，保留你已有的分组与收藏 / Appended and tagged NEW; existing groups and favorites preserved"),
    ("连接参数变更 / Updated", "更新 host、端口、Router 与备注；凭据、收藏、分组、脚本绑定全部保留 / Connection parameters updated; credentials, favorites, groups and script bindings retained"),
    ("系统改名 / Renamed", "同步新名称并提示「已更名」，避免按名称定位失配 / Name synchronized with a notice; prevents name-based mismatch"),
    ("系统删除 / Removed", "标注「失效」并置灰置底，不删除条目；凭据仍在，可手动删除 / Marked invalid and greyed out; entries and credentials kept until deleted manually"),
    ("手工添加 / Manual", "自己手工添加的连接完全不受同步影响 / Manually added connections are never touched by sync"),
], key_width=125)
note("每次同步前自动创建快照，可在「设置 → 数据与诊断 → 回滚到最近快照」还原；回滚同样会自动完成老数据字段的迁移与兜底。配置文件读取异常时不会覆盖旧清单，"
     "只报错、不清空列表。程序启动时会静默同步一次；SAP Logon 配置变化时也会自动同步。",
     "A snapshot is taken before every sync and can be restored in Settings → Data & Diagnostics; restoring "
     "also migrates legacy fields automatically. If the configuration file cannot be parsed, the old list is "
     "kept and an error is reported — the list is never cleared. The program also syncs silently at startup "
     "and whenever SAP Logon configuration changes.")

# ============================== 6. 批量登录 ==============================
h1("6. 批量登录", "6. Batch Logon")
zh("用于掉线后一键拉起多个系统：")
ul([
    "在列表左侧勾选多个系统（可跨分组，配合搜索框快速筛选）。/ Tick multiple systems in the list (across groups; combine with search).",
    "点击底部「登录选中 (n)」或顶部「批量登录」。/ Click “Log on selected (n)” at the bottom or “Batch Logon” at the top.",
    "弹窗中点「开始登录」，逐条显示 成功 / 需手输 / 失败 / 跳过，可随时中止。/ Press “Start”; each item reports success / manual / failed / skipped; the run can be aborted at any time.",
], ordered=True)
ul([
    "默认顺序执行、间隔 3 秒（设置中 1–10 秒可调），避免会话争抢 / Sequential execution with a 3-second interval (adjustable 1–10 s) to avoid session contention",
    "勾选「跳过不可达系统」可自动跳过探测失败的条目 / Option “Skip unreachable systems”",
    "失败不会自动重试，避免账号被锁定 / Failed items are not retried automatically (prevents account lockout)",
    "结束后可「复制结果」留档 / Results can be copied for the record",
])
fig("batch.png", "批量登录窗口：执行前结果列表为空，开始后逐条显示结果", "Batch logon window: the result list is empty before the run", 300)

# ============================== 7. 凭据与账号管理 ==============================
h1("7. 凭据与账号管理", "7. Credentials & Account Management")

h2("7.1 多客户端 × 多账号（数量不限）", "7.1 Multiple Clients & Accounts (No Limit)")
zh("同一个连接下可保存任意多个客户端，每个客户端下又可保存任意多个账号，账号总数不设上限。"
   "例如客户端 100 存账号 1~4、客户端 300 存账号 1~4、客户端 500 存账号 1~2，凭据彼此独立（同名账号在不同客户端也互不冲突）。"
   "右键连接 →「编辑凭据…」管理；每个客户端的第一个账号自动成为该客户端的默认账号。")
en("Any number of clients can be stored under one connection, and any number of accounts under each client — "
   "there is no cap on the total. For example, client 100 with accounts 1–4, client 300 with accounts 1–4 and "
   "client 500 with accounts 1–2 are all independent (even identically named accounts stay separate across clients). "
   "Manage them via right-click → “Edit Credentials…”. The first account on each client becomes that client's default.")
kv([
    ("新增账号 / Add", "点「新增账号」，填写账号（可绑定姓名）与密码后保存；不限制数量 / Click “Add account”, fill in account (optionally a display name) and password; no limit"),
    ("设为默认 / Set default", "选中账号点「设为默认」，同客户端其它账号自动取消默认；各客户端各有一个默认 / Select an account and click “Set default”; each client keeps its own default"),
    ("删除账号 / Delete", "确认后立即写盘生效，无需再点保存；同一账号存在多条时只保留带姓名的那条并合并信息（都不带姓名才整条删除）；删除默认账号时自动提升剩余一个为默认 / Deletion takes effect immediately on confirm; if the same account has duplicates, only the named entry is kept (merged) — otherwise the whole entry is removed; deleting the default promotes another account automatically"),
    ("切换客户端 / Switch client", "客户端下拉列出该连接已保存过的全部客户端，也可直接输入新客户端号；切换时未保存的编辑不会丢失 / The client drop-down lists every stored client and accepts new values; unsaved edits survive switching"),
    ("保存 / Save", "一次保存同步所有已切换过的客户端，整库只加密写盘一次 / One save synchronises every touched client and writes the encrypted vault once"),
], key_width=140)
fig("editor-multi.png", "多账号列表、不限数量提示与登录过的客户端概览（示例账号）", "Multiple accounts, the “no limit” counter and the logged-on client overview (demo accounts)", 300)

h2("7.2 账号姓名字段", "7.2 Display Name")
zh("账号可绑定「姓名（可选）」。保存后，登录菜单、主列表「上次登录」等处统一显示为「姓名 (账号)」"
   "（无姓名时仅显示账号），便于区分同一客户端下的多个账号。")
en("An optional display name can be bound to each account. Wherever the account appears (logon menu, "
   "“last logon” column, etc.) it renders as “Name (Account)”, or just the account when no name is set.")

h2("7.3 登录时选客户端与账号", "7.3 Choosing a Client & Account at Logon")
ul([
    "右键连接：菜单平铺列出全部账号，每行显示「客户端 · 账号（姓名）」，客户端仅显示数字；带 Enter 标记的一行是默认账号，同一账号只出现一次。/ Right-click a connection: every account is listed flat as “Client · Account (Name)” with the client number only. The row marked Enter is the default account, and no account appears twice.",
    "鼠标悬停到账号文字右方的空白/箭头区域，展开语言子菜单 ZH / EN；点某个语言，即用该账号以所选语言登录。/ Hovering over the blank/arrow area to the right of the account text opens a ZH / EN language submenu; picking a language logs on with that account in the chosen language.",
    "直接点击账号文字 → 按该账号保存的语言登录。/ Clicking the account text itself logs on with the language saved on the account.",
    "双击行或按 Enter 键 → 使用默认账号按其配置语言一键登录。/ Double-click or the Enter key logs on with the default account in its configured language.",
    "批量登录始终使用各系统的默认账号。/ Batch logon always uses each system's default account.",
])
en("Saved passwords can also be updated here at any time; the change is written to the encrypted vault "
   "immediately.", space_before=4)

# ============================== 8. 安全机制 ==============================
h1("8. 安全机制", "8. Security Mechanisms")
kv([
    ("加密 / Encryption", "主密码经 PBKDF2-HMAC-SHA256（20 万次迭代）派生密钥，凭据以 AES-256-GCM 认证加密存储于 vault.dat / Credentials stored in vault.dat, encrypted with AES-256-GCM under a PBKDF2-HMAC-SHA256 (200,000 iterations) derived key"),
    ("记住主密码 / Remember", "可选。使用 Windows DPAPI 封装，仅当前 Windows 账户可解密；换电脑后需重新输入主密码 / Optional; wrapped with Windows DPAPI and bound to the current Windows account"),
    ("主密码 / Master password", "可选。默认不启用，打开即用；启用后凭据库需主密码才能解锁，忘记则无法恢复 / Optional. Disabled by default (opens directly); when enabled the vault requires the master password and cannot be recovered if forgotten"),
    ("闲置锁定 / Auto-lock", "默认 0（不自动锁定），可调 0–720 分钟 / Disabled by default (0 min); adjustable 0–720 min"),
    ("登录方式 / Logon path", "默认允许密码走命令行（sapshcut -pw），登录最直接；可在设置中关闭，改走「临时 .sap + 登录框自动填表」，此时密码不出现在命令行 / By default the password may appear in the sapshcut command line for a direct logon; disable it in Settings to use the temporary .sap + auto-fill path instead, where the password never reaches the command line"),
    ("日志 / Logging", "仅记录事件与错误码，从不记录密码 / Events and error codes only — passwords are never logged"),
], key_width=140)
fig("settings.png", "设置 → 安全：主密码可选、闲置锁定、命令行密码，以及 SAP GUI 检测", "Settings → Security: optional master password, idle lock, command-line password and SAP GUI detection", 320)

h2("8.1 自动填表安全底线", "8.1 Auto-Fill Safety Rules")
zh("密码仅在 SAP 登录框出现时注入，填入前执行三重校验，任一不满足即放弃填表：")
ul([
    "只认 SAP 进程：窗口必须属于 saplogon.exe / sapgui.exe / sapshcut.exe，且其所在目录属于可信目录集合——检测到的安装目录、手动指定的目录，以及本程序实际启动过的 SAP exe 目录。/ SAP processes only: the window must belong to saplogon.exe / sapgui.exe / sapshcut.exe located in a trusted directory — the detected install folder, the manually specified folder, and any SAP executable folder this program actually launched.",
    "只认本次目标：窗口标题中的 SID 与客户端必须与本次登录一致，防止把 PRD 的密码填进其它系统。/ Current target only: the SID and client in the window title must match this logon attempt.",
    "一次登录最多填一次：再次弹框通常意味着密码已被拒绝，重复填写只会增加锁号风险。/ At most one fill per logon: a repeated dialog means the password was rejected; retrying risks locking the account.",
], ordered=True)
en("The fill uses standard Win32 messages (WM_SETTEXT / BM_CLICK) with a read-back verification. No DLL "
   "injection, no keystroke simulation and no global hooks are involved.")
note("默认登录路径为「命令行带密码」（最直接）；关闭「允许密码出现在命令行」后改走「临时 .sap + 自动填表」——"
     "后者因 SAP GUI 7.40 PL1 起 .sap 的密码字段被官方禁用（SAP Note 146173），且命令行方式会把密码暴露在进程命令行中。",
     "The default logon path passes the password on the command line (most direct). Disabling “Allow password "
     "on the command line” switches to “temporary .sap + auto-fill”, because the .sap password field has been "
     "officially disabled since SAP GUI 7.40 PL1 (SAP Note 146173) and command-line passwords are exposed in "
     "the process command line.")

# ============================== 9. 便捷功能 ==============================
h1("9. 便捷功能", "9. Productivity Features")

h2("9.1 Windows Hello 解锁", "9.1 Windows Hello Unlock")
zh("在「设置」中启用 Windows Hello 后，解锁主密码可使用人脸、指纹或 PIN，无需键入主密码。")
en("With Windows Hello enabled in Settings, the master password can be unlocked by facial recognition, "
   "fingerprint or PIN.")

h2("9.2 Windows 账户密码恢复", "9.2 Windows Account Password Recovery")
zh("忘记主密码时，可在解锁界面使用当前 Windows 账户的登录密码完成验证解锁（需此前已成功保存过主密码）。")
en("If the master password is forgotten, unlock with the current Windows account password (requires a "
   "previously saved master password).")

h2("9.3 便携模式", "9.3 Portable Mode")
zh("在「设置 → 数据与诊断」点「切换为便携模式」，程序会把数据目录复制到 exe 同级的 data\\ 文件夹并重启；"
   "此后把「exe + data」整体拷贝到另一台装有 SAP GUI 的电脑即可直接使用。")
en("Click “Switch to portable mode” in Settings → Data & Diagnostics. Data is copied to a data\\ folder "
   "next to the executable and the program restarts. Copy the exe plus the data folder to another PC with "
   "SAP GUI installed and run directly.")

h2("9.4 密码可见性", "9.4 Password Visibility")
zh("所有密码框右侧均有小眼睛按钮：按住即显示明文，松开或移开鼠标立即隐藏，有效防止肩窥。")
en("Every password box has an eye button: hold it to reveal the plaintext, release (or move away) to hide "
   "it immediately — effective protection against shoulder surfing.")

h2("9.5 长按拖拽排序", "9.5 Drag-to-Reorder")
zh("在列表中长按某个系统或分组约 0.4 秒后拖动，即可调整顺序；程序会实时重排并写回排序值，非自定义排序模式下自动固化为自定义顺序。")
en("Press and hold a system or group for about 0.4 seconds, then drag to reorder. The new order is written "
   "back immediately and promoted to a custom order automatically.")

h2("9.6 单实例与占用提醒", "9.6 Single Instance & Occupancy Prompt")
zh("程序为单实例。若已有实例在运行，v1.6.1 起再次启动会直接把已有窗口唤到前台并退出本次启动；"
   "只有在旧版本实例不响应唤出指令时，才会提示：切换到已运行的窗口、或一键结束占用进程后重启、或退出。")
en("The program runs as a single instance. Since v1.6.1, launching it again brings the running window to the "
   "foreground and exits this launch; the prompt (switch to the running window / terminate the occupying "
   "process and restart / quit) only appears when an older instance does not respond to the request.")
note("从旧版本升级时，请先在托盘中退出旧实例再启动新版本，否则旧实例可能不响应唤出指令，表现为「双击无反应」。",
     "When upgrading from an older version, exit the old instance from the tray first — it may not respond to "
     "the request, which looks like “nothing happens on double-click”.")

h2("9.7 版本标识", "9.7 Version Tag")
zh("状态栏左下角显示当前构建版本，格式为 GURURU+YYYYMMDDHHMM（取自构建时间，精确到分钟），「关于」窗口中同步展示；"
   "「关于」中的数据目录路径可点击，直接在资源管理器中打开对应文件夹。")
en("The status bar (bottom-left) shows the build version in GURURU+YYYYMMDDHHMM format (build timestamp, "
   "minute precision), also displayed in the About window. In the About window the data-directory path is "
   "clickable and opens the folder directly in Explorer.")
zh("「关于」窗口下方新增「更多资讯」栏目，展示微信公众号二维码：微信扫码或搜一搜「SAP散修」即可关注，获取版本更新与使用技巧。")
en("The About window also has a More Info section with the WeChat official-account QR code: scan it or search "
   "“SAP散修” on WeChat to follow for release notes and tips.")
fig("about.png", "关于窗口中的版本标识与数据目录", "Version tag and data directory in the About window", 300)

h2("9.8 粘贴新建", "9.8 Paste to Create")
zh("右键连接 →「复制连接信息」会生成一段不含密码的文本卡片（含名称、系统 ID、连接方式、Router、常用客户端、备注）。"
   "点工具栏「粘贴新建」，程序解析该文本（或单行连接串）并预填一个新连接，保存后即为一条新记录。")
ul([
    "支持“复制连接信息”的分享文本。/ Supports the shared text produced by “Copy connection info”.",
    "支持单行连接串：/H/主机/S/3200、/H/路由/H/主机/S/3200、/M/消息服务器/S/3600、主机:端口、SID 主机 端口。/ Single-line connection strings: /H/host/S/3200, /H/router/H/host/S/3200, /M/mshost/S/3600, host:port, SID host port.",
], ordered=True)
zh("新连接默认保存在当前显示的分组；若当前处于「全部系统」视图，则落在未分组。解析失败时会提示支持的格式。")
en("The new connection is saved into the group currently displayed; in the “All systems” view it lands in "
   "“Ungrouped”. A parse failure shows the supported formats.")
fig("entry-editor.png", "新增连接窗口：粘贴新建后核对字段并保存", "New connection window: review the parsed fields and save", 300)

h2("9.9 三维唯一指向", "9.9 Unique System Targeting")
zh("同一台机器上可能存在系统标识（SID）相同的多套系统（例如两套都是 DM1）。仅用 SID 启动会被 SAP 随机解析到其中一套。"
   "程序按「应用服务器 + 实例编号 + 系统标识」三元组锁定端点：命令行追加 -guiparm 连接串，临时 .sap 写入 GuiParm，"
   "确保打开的一定是目标系统。")
en("One machine may host several systems sharing the same SID (e.g. two systems both called DM1). Starting by "
   "SID alone lets SAP resolve either one at random. The program pins the endpoint with the triple "
   "application server + instance number + system ID: -guiparm is appended to the command line and GuiParm "
   "is written into the temporary .sap file, so the intended system is always opened.")

h2("9.10 主题：跟随系统", "9.10 Theme: Follow System")
zh("「设置 → 通用 → 主题」提供三种模式：跟随系统、深色、浅色。选择「跟随系统」时，"
   "程序按 Windows 应用的深浅色设置自动选择界面主题；在 Windows 设置中切换颜色模式时，已打开的程序会即时跟随，无需重启。"
   "手动选择深色或浅色则固定，不随 Windows 设置变化。")
en("Settings → General → Theme offers three modes: Follow system, Dark and Light. In Follow system mode the app "
   "matches the Windows app color mode; changing the Windows color mode updates open windows immediately, no "
   "restart needed. Selecting Dark or Light pins the theme regardless of Windows settings.")
note("若系统颜色设置不可读取（例如旧系统或权限异常），程序按深色处理。此设置仅影响界面配色与窗口标题栏，不影响连接、登录或凭据。",
     "If the system color setting cannot be read (older Windows or restricted access), the app falls back to Dark. "
     "This setting only affects UI colors and window title bars — never connections, logon or credentials.")

h2("9.11 检查更新", "9.11 Check for Updates")
zh("两种方式：① 每天首次启动时程序在后台静默检查一次 GitHub 上的最新版本，只有发现新版本才弹出提示窗，"
   "没有新版本或网络失败时不会打扰你；② 随时可在「关于」窗口点击「查找更新」手动检查。")
en("Two ways: (1) on the first launch each day the app silently checks GitHub for the latest release in the "
   "background and only shows a prompt when a newer version exists — no pop-up when you are up to date or "
   "when the network fails; (2) use About → Check for Updates any time for a manual check.")
zh("提示窗显示最新版本号、发布时间和更新摘要，提供「查看新版本」与「稍后再说」。选择「查看新版本」后，"
   "程序按当前运行形态自动匹配安装包（zip 版下载 zip 包、单文件版下载单文件 exe），用默认浏览器打开下载链接；"
   "找不到对应附件时打开发布页由你自行选择。")
en("The prompt shows the latest version, publish date and release notes, with View new version and Later buttons. "
   "Choosing View new version opens the matching package in your default browser — zip builds get the zip archive, "
   "single-file builds get the single-file exe. If no matching asset exists, the releases page opens instead.")
note("检查更新需要联网，只读取 GitHub 公开发布信息，不上传任何本机数据（连接、账号、凭据均不会外传）。"
     "每日检查日期记录在数据目录的 update-check.txt 中；检查失败当天不再重试，可随时用「关于 → 查找更新」手动检查。",
     "Update checks require internet access and only read public GitHub release data — no local connections, "
     "accounts or credentials are ever uploaded. The daily check date is stored in update-check.txt in the data "
     "folder; a failed check is not retried that day, but About → Check for Updates remains available.")

h2("9.12 上次登录客户端", "9.12 Last Logon Client")
zh("主界面上方（竖向精简模式在顶部卡片）显示「上次登录客户端」快捷条，记录全局最近一次成功登录的"
   "系统、客户端号、账号与登录语言。点击「一键登录」，即按这四项参数直接登录，无需再选连接、客户端或语言。"
   "每次登录成功后自动刷新该记录；批量登录成功也会同步更新。")
en("A “Last Logon Client” bar at the top of the main window (a top card in compact vertical mode) keeps "
   "the system, client number, account and language of the most recent successful logon. Click “Log on now” "
   "to log on with those four parameters directly, without selecting the connection, client or language again. "
   "The record refreshes after every successful logon, including batch logons.")
zh("若还没有成功登录过，或该连接已被删除，按钮自动置灰并显示「暂无上次登录记录」。"
   "快照只保存账号名，不含密码；密码始终留在加密凭据库中，且仅记录在本机 manifest.json 内。")
en("If no logon has succeeded yet, or the recorded system has been deleted, the button is disabled and shows "
   "“No previous logon”. The snapshot stores only the account name, never the password — passwords stay in the "
   "encrypted local vault, and the snapshot is kept in the local manifest.json.")
note("点击「一键登录」时，若对应账号的凭据已被删除或凭据库处于锁定状态，程序会先提示解锁；"
     "仍无法解析凭据时会给出提示，需手动登录一次以重建记录。生产系统二次确认与不可达提示仍按原规则生效。",
     "When using “Log on now”, the app asks to unlock the vault if needed. If the credential no longer exists, "
     "a notice is shown and one manual logon is required to rebuild the record. Production confirmation and "
     "unreachable-host prompts still follow the normal rules.")

h2("9.13 界面模式：完整 / 竖向精简与贴边缩进",
   "9.13 Layout Modes: Full / Compact Vertical & Edge Docking")
zh("标题栏右上角、紧邻最小化按钮左侧的模式切换按钮可在两种界面间随时切换（悬停显示提示）。"
   "正常模式显示右箭头，点击后切换为竖向精简模式；精简模式显示左箭头，点击后回到正常模式。")
en("The mode toggle button in the title bar, right next to the Minimize button, switches between the two layouts "
   "at any time (hover for a tooltip). Normal mode shows a right arrow (click to switch to compact vertical mode); "
   "compact mode shows a left arrow (click to return to normal mode).")
ul([
    "完整模式（A）：保留侧边分组、工具栏、连接列表与状态栏，顶部显示「上次登录客户端」快捷条。/ Full mode: sidebar groups, toolbar, connection list and status bar, with the Last Logon Client bar at the top.",
    "竖向精简模式（D）：窗口收窄为 280px 竖向常驻条，顶部集成搜索框与「上次登录客户端」卡片，下方为精简系统列表。/ Compact vertical mode: a 280px vertical strip with search and the Last Logon Client card at the top, followed by a compact system list.",
], ordered=True)
zh("精简模式下不提供批量登录（底部不显示批量操作条）。精简模式没有最大化形态：在精简模式点击最大化会先切换为正常模式再最大化；"
   "若窗口正处于最大化状态，点击模式按钮切换到精简模式会自动还原为普通窗口并改为竖向精简显示。")
en("Batch logon is not available in compact mode (no batch action bar at the bottom). Compact mode has no "
   "maximized form: clicking Maximize in compact mode switches to normal mode first and then maximizes the "
   "window; switching to compact mode while the window is maximized restores it to a normal window and shows "
   "the compact vertical layout.")
zh("设置 → 窗口行为提供以下选项，设置后即时生效并记忆到下次启动：")
en("Settings → Window behavior offers the following options; changes apply immediately and are remembered:")
kv([
    ("靠近屏幕边缘自动缩进 / Auto-dock near screen edge",
     "开启后，精简模式下把窗口拖到屏幕左/右边缘或顶部边缘（约 20px 内）即自动隐藏到该边缘之外；鼠标移到对应屏幕边缘即缓缓滑出显示（滑出时置顶，不会被资源管理器等窗口遮挡），离开后缓缓收回（缓动动画）。精简模式拖动时不会触发 Windows 半屏吸附，拖到顶部也不会最大化 / In compact mode, dragging the window within ~20px of the left, right or top screen edge hides it just outside that edge; move the pointer to that screen edge to slide it back in smoothly (shown on top of other windows while revealed), and it slides back out after the pointer leaves (eased animation). Windows half-screen snapping is suppressed while dragging, and dragging to the top does not maximize the window"),
    ("启动时使用竖向精简模式 / Start in compact mode",
     "下次启动直接进入精简模式；关闭则进入完整模式 / Start in compact mode instead of full mode"),
], key_width=225)
note("「靠近屏幕边缘自动缩进」关闭后，精简模式窗口不会自动收起，仍可手动切换回完整模式。"
     "切换模式与贴边设置保存在 manifest.json，不影响连接或凭据；窗口靠近边缘判定以主显示器工作区为准（避开任务栏）。",
     "When auto-dock is off, the compact window stays expanded and you can still switch back to full mode "
     "manually. Layout settings are saved in manifest.json and never affect connections or credentials. Edge "
     "detection uses the primary monitor's working area (excluding the taskbar).")

# ============================== 10. 登录机制与故障排查 ==============================
h1("10. 登录机制与故障排查", "10. Logon Mechanism & Troubleshooting")

h2("10.1 登录链", "10.1 Logon Chain")
zh("默认路径（允许密码出现在命令行）：调用 sapshcut.exe 携带系统标识、连接串、客户端、语言、账号与密码，"
   "由 SAP 直接完成登录，不出现登录框。")
en("Default path (password on the command line): sapshcut.exe is invoked with the system ID, connection "
   "string, client, language, account and password, so SAP completes the logon without showing a dialog.")
zh("关闭该选项后的路径：")
ul([
    "生成临时 .sap 文件：含显示名、连接串与账号（不带密码）。/ Generate a temporary .sap file with description, connection parameters and account (no password).",
    "调用 sapshcut.exe -open，由 SAP 按显示名从本机 landscape 精确定位系统。/ sapshcut.exe -open lets SAP resolve the system by its display name in the local landscape.",
    "SAP 弹出登录框（标题即系统显示名）。/ SAP shows the logon dialog titled with the system display name.",
    "程序校验窗口来源后自动填入密码并点击「登录」；密码只进目标进程内存。/ After verifying the window, the program fills the password and clicks Log On; the password exists only in the target process memory.",
    "会话窗口出现即登录成功。/ The session window appearing means logon succeeded.",
], ordered=True)
bq("说明：自 SAP GUI 7.40 PL1 起，.sap 文件中的密码字段已被官方禁用（SAP Note 146173），因此密码必须在登录框阶段注入。"
   "/ Note: since SAP GUI 7.40 PL1 the password field inside .sap files has been officially disabled "
   "(SAP Note 146173); the password is therefore injected at the logon-dialog stage.")

h2("10.2 若仍弹出登录框", "10.2 If the Logon Dialog Still Appears")
zh("说明密码已送达但被 SAP 拒绝。按可能性排序：")
ul([
    "密码已过期（最常见）——右键连接 →「编辑凭据」更新密码。/ Password expired (most common) — update it via right-click → “Edit Credentials”.",
    "账号被锁定——连续输错触发，表现为「刚才还能登，突然全部不行」；请联系 BASIS 管理员解锁。/ Account locked after repeated failures; contact your BASIS administrator.",
    "选错了账号——右键菜单「以 XX 登录」可核对本次所用账号。/ Wrong account selected — check the “Log on as XX” entries.",
    "客户端不对——同一账号在不同客户端是独立存在的。/ Wrong client — the same account name may exist independently in other clients.",
], ordered=True)
zh("原因确认：日志位于 %LOCALAPPDATA%\\SapLauncher\\logs\\，失败时会记录当时屏幕上的对话框标题——出现「修改密码」即密码到期；"
   "仅有系统名则为密码错误或账号锁定。状态栏提示条也会直接给出结论。")
en("To confirm the cause, check the logs in %LOCALAPPDATA%\\SapLauncher\\logs\\. Dialog titles are recorded "
   "on failure: “Change Password” indicates expiry; a bare system name indicates a wrong password or a "
   "locked account. The status bar also reports the conclusion.")

h2("10.3 常见问题", "10.3 Frequently Asked Questions")
kv([
    ("未检测到 SAP GUI / Not detected", "未安装 SAP GUI 或安装在被裁剪的非标准目录。程序已覆盖注册表、卸载项、PATH 与各盘符常见路径；仍失败请在「设置 → SAP GUI」中手动指定含 saplogon.exe 的目录 / SAP GUI is not installed or is in a non-standard directory; the program checks registry, uninstall entries, PATH and common paths on every drive — otherwise specify the folder containing saplogon.exe in Settings → SAP GUI"),
    ("列表里没有系统 / Empty list", "点「自动获取现有配置」（F5）；确认 SAP Logon 里能看到条目；查看 logs 中的同步警告 / Press F5; verify entries exist in SAP Logon; check sync warnings in logs"),
    ("连到另一套系统 / Wrong system", "SAP Logon 中存在同名显示名。本程序按显示名精确定位，请勿手工改乱名称 / Duplicate display names in SAP Logon; keep display names unique"),
    ("点击登录没反应 / No reaction", "查看状态栏与日志。常见原因：服务器不可达、账号被锁、需要先改密码 / Check the status bar and logs; typical causes: unreachable server, locked account, password change required"),
    ("热键无反应 / Hotkey dead", "被其它程序占用；在设置中更换组合后重启程序 / The hotkey is taken by another program; reassign it in Settings and restart"),
    ("关闭窗口后找不到程序 / Window lost", "默认最小化到托盘；双击托盘图标或按热键呼出，可在设置中关闭该行为 / The window minimizes to the tray by default; reopen via tray icon or hotkey"),
    ("杀软报警 / AV alert", "程序会调用 SAP 官方程序并写临时文件；请加入信任，或在设置中关闭「允许密码出现在命令行」/ The program invokes official SAP binaries and writes temporary files; add it to the trust list"),
], key_width=170)

h2("10.4 分发与部署", "10.4 Distribution and Deployment")
zh("本程序为 .NET 8 单文件发布，但 WPF 原生渲染库以旁置文件形式随 exe 发布。转发给同事时必须整包发送：")
ul([
    "SAP登录管理器.exe（旁置 DLL 版）：与同目录的 5 个 DLL（D3DCompiler_47_cor3、PenImc_cor3、PresentationNative_cor3、vcruntime140_cor3、wpfgfx_cor3）必须保持在同一目录。/ The exe with the five side-by-side DLLs — all files must stay in the same folder.",
    "单文件版：原生库在首次运行时自解压到临时目录，可单独发送；若被本机安全策略禁止从 %TEMP% 加载，改用旁置 DLL 版。/ The single-file build extracts the native libraries to a temporary folder on first run; if that is blocked by policy, use the folder-based package.",
], ordered=True)
note("只发送 exe 会出现「双击后一直转圈、进程存在但没有界面」的现象——这是缺少原生库导致 WPF 无法初始化，并非程序逻辑问题。",
     "Sending only the exe results in an endless spinner with no window: the WPF native libraries are missing, "
     "not a program logic issue.")

# ============================== 11. 导出、导入与分享 ==============================
h1("11. 导出、导入与分享", "11. Export, Import & Sharing")
ul([
    "导出：设置 → 数据与诊断，生成 JSON。默认仅含连接信息；勾选「包含凭据」时需设置导出密码，凭据单独加密后写入。/ Export: Settings → Data & Diagnostics produces JSON. Connection data only by default; enabling “include credentials” requires an export password and encrypts credentials separately.",
    "导入：先预览（新增 / 覆盖 / 跳过），可勾选「覆盖同名连接」「同时导入分组」；导错可在设置里回滚快照。/ Import: preview first (add / overwrite / skip), with options to overwrite same-name connections and import groups; a snapshot rollback is available if something goes wrong.",
    "分享：右键连接 →「复制连接信息」，生成不含密码的文本卡片，可直接粘贴到即时通讯工具。/ Share: right-click → “Copy connection info” produces a password-free text card ready to paste into a chat tool.",
])
fig("import.png", "导入窗口：预览、覆盖同名连接与含凭据文件的导入密码", "Import window: preview, overwrite and the password for credential-bearing files", 300)

# ============================== 12. 脚本管理 ==============================
h1("12. 脚本管理", "12. Script Management")
zh("登录成功后可自动执行 SAP GUI 脚本（VBScript）：右键连接 →「绑定脚本…」→「新建脚本」或「导入 .vbs」；"
   "编辑器内可「试运行」，保存后点「绑定到当前连接」。下次登录检测到会话窗口后，按绑定顺序用 cscript 执行。")
en("SAP GUI scripts (VBScript) can run automatically after a successful logon: right-click a connection → "
   "“Bind Script…”, then create a new script or import a .vbs file. Scripts can be trial-run in the editor "
   "and bound to the connection; they execute via cscript once the session window appears.")
note("需要服务器端启用 sapgui/user_scripting = TRUE，且客户端勾选「启用脚本」。不满足时脚本会失败并提示，但不影响正常登录。",
     "Requires sapgui/user_scripting = TRUE on the server and “Enable scripting” on the client. If not "
     "satisfied the script fails with a notice but normal logon is unaffected.")
fig("scripts.png", "脚本管理：新建脚本、试运行与绑定到当前连接", "Script manager: create, trial-run and bind scripts", 380)

# ============================== 13. 快捷键 ==============================
h1("13. 快捷键", "13. Keyboard Shortcuts")
tbl(["快捷键 / Key", "功能 / Action"],
    [["F5", "自动获取现有配置 / Sync from SAP Logon"],
     ["Ctrl + F", "聚焦搜索框 / Focus the search box"],
     ["Enter", "登录当前选中项 / Log on the selected item"],
     ["Ctrl + Alt + S", "全局快速搜索窗 / Global quick-search window"],
     ["Esc", "清空搜索或关闭快速搜索 / Clear search or close quick search"]],
    col_widths=[125, 325])
fig("quicksearch.png", "全局快速搜索窗（Ctrl+Alt+S）：输入名称或 SID 后回车即登录", "Global quick-search window (Ctrl+Alt+S): type a name or SID and press Enter to log on", 300)
zh("快速搜索窗：输入名称或 SID，↑↓ 选择，Enter 立即登录，Esc 关闭。全局热键可在设置中修改。",
   space_before=4)
en("Quick search: type a name or SID, choose with ↑↓, press Enter to log on, Esc to close. The global "
   "hotkey is configurable in Settings.")

# ============================== 14. 数据存储与迁移 ==============================
h1("14. 数据存储与迁移", "14. Data Storage & Migration")

h2("14.1 数据位置", "14.1 Data Location")
zh("默认数据目录：%LOCALAPPDATA%\\SapLauncher（便携模式下为 exe 同级的 data\\ 目录）。")
en("Default data directory: %LOCALAPPDATA%\\SapLauncher (the data\\ folder next to the executable in "
   "portable mode).")
kv([
    ("manifest.json", "连接清单、分组与设置（不含密码）/ Connections, groups and settings (no passwords)"),
    ("vault.dat", "AES-256-GCM 加密的凭据库 / AES-256-GCM encrypted credential vault"),
    ("autologin.bin", "DPAPI 封装的「记住主密码」（不可跨机使用）/ DPAPI-wrapped “remember master password” (not transferable)"),
    ("scripts/", "VBS 脚本库 / VBScript library"),
    ("logs/", "日志，按日轮转保留 7 天 / Logs, rotated daily and kept for 7 days"),
    ("backup/", "同步快照，保留最近 5 份 / Sync snapshots (last 5 kept)"),
], key_width=125)

h2("14.2 换电脑迁移", "14.2 Migrating to Another PC")
ul([
    "整包便携（推荐）：启用便携模式后，把「exe + data」文件夹整体拷到新电脑。/ Portable (recommended): after enabling portable mode, copy the exe plus data folder.",
    "复制数据目录：把 %LOCALAPPDATA%\\SapLauncher 整个文件夹复制到新电脑同一路径。/ Copy the data directory to the same path on the new PC.",
    "导出 / 导入：在程序里导出（可勾选包含凭据）→ 拷到新电脑 → 导入。/ Export (optionally with credentials) and import on the new PC.",
], ordered=True)
note("凭据用主密码加密；「记住主密码」绑定当前 Windows 账户（DPAPI），换电脑后首次需重新输入一次主密码。"
     "迁移后如连接列表不对，先在设置里点「自动获取现有配置」同步本机 SAP Logon。",
     "Credentials are encrypted with the master password. “Remember master password” is bound to the "
     "Windows account (DPAPI); the master password must be entered once on the new PC. If the list looks "
     "wrong after migration, run “Sync from SAP Logon” in Settings first.")

# ============================== 15. 隐私与免责声明 ==============================
h1("15. 隐私与免责声明", "15. Privacy & Disclaimer")
ul([
    "所有数据保存在本机，不上传、不联网校验。/ All data is stored locally; nothing is uploaded or verified online.",
    "本工具为独立开发的第三方软件，与 SAP SE 无任何关联；SAP、SAP GUI 为 SAP SE 的商标。/ This is an independently developed third-party tool, not affiliated with SAP SE. SAP and SAP GUI are trademarks of SAP SE.",
    "请遵守你所在企业的信息安全规定；如需更高合规级别，可关闭「记住密码」，改为每次由 SAP 弹出登录框。/ Comply with your organization's security policies. For stricter compliance, disable “remember passwords” and let SAP show the logon dialog each time.",
])

# ============================== 16. 从源码构建 ==============================
h1("16. 从源码构建", "16. Build from Source")
zh("需要 .NET 8 SDK。在项目根目录执行：")
bq("powershell -ExecutionPolicy Bypass -File build\\publish.ps1")
zh("产物输出至 dist\\SAP登录管理器.exe（自包含单文件，原生库与 exe 同目录）。也可双击「一键打包.bat」自动完成清理与打包。")
en("Requires the .NET 8 SDK. Run the command above in the project root; output goes to "
   "dist\\SAP登录管理器.exe (self-contained single file with native libraries alongside). Alternatively, "
   "double-click “一键打包.bat” for a one-shot clean build.")

# ============================== 17. 版本迭代 ==============================
h1("17. 版本迭代", "17. Version History")
zh("按时间倒序列出的版本更新摘要：")
en("Release notes in reverse chronological order:")
tbl(["版本 / Ver", "日期 / Date", "更新摘要 / Summary"],
    [
     ["v1.8.0", DOC_DATE,
      "登录方式严格二选一；取消排队；150ms 同手势重复入口去重；登录稳定性与界面细节修订。"],
     ["v1.7.0", "2026-12-24",
      "新增「上次登录客户端」一键登录；完整/竖向精简双模式与贴边缩进。"],
     ["v1.6.5", "2026-11-25",
      "新增「查找更新」与每日启动检查；快速搜索右击选账号/语言。"],
     ["v1.6.4", "2026-11-24",
      "新增「跟随系统」主题，随 Windows 深浅色实时切换并同步标题栏。"],
     ["v1.6.3", "2026-11-18",
      "多客户端 × 多账号、右键选语言登录、删除即时落盘、数据目录可点击。"],
     ["v1.6.2", "2026-11-14",
      "修复快速搜索窗关闭异常；错误日志记录完整堆栈。"],
     ["v1.6.1", "2026-11-10",
      "第二实例启动直接唤出已有窗口；操作手册新增 13 张演示截图。"],
     ["v1.6.0", "2026-11-10",
      "前台/操作时即时刷新连通状态；主密码改为可选。"],
     ["v1.5.3", "2026-11-05",
      "SAP GUI 全路径探测/手动指定；登录框自动填表；默认配置调整。"],
     ["v1.5.0", "2026-11-02",
      "首个发布版：连接同步、凭据加密、一键登录、分组、脚本与便携模式。"],
    ],
    col_widths=[58, 70, 339])  # 合计 467pt = A4 宽度 595 - 左右边距 64×2，避免摘要列溢出裁切

hr()
p("SAP 登录管理器 · 操作使用手册  |  SAP Logon Manager · User Manual — " + BUILD_TAG,
  font_size=9, alignment="center", font_color="#888888")

# ============================== 输出配置 ==============================
config = {
    "output": OUT_PDF,
    "page_size": "A4",
    "orientation": "portrait",
    "font_path": FONT,
    "margins": {"left": 64, "right": 64, "top": 60, "bottom": 66},
    "default_style": {"font_size": 10.5, "font_color": "#333333", "line_spacing": 1.35, "alignment": "left"},
    "footer": {
        "text": "SAP 登录管理器 · User Manual",
        "font_size": 8,
        "font_color": "#999999",
        "show_page_number": True,
        "page_number_format": "第 {page} 页 / Page {page}",
    },
    "title": "SAP 登录管理器 操作使用手册 / SAP Logon Manager User Manual",
    "author": "Gururu Nick",
    "subject": "SAP Logon Manager bilingual user manual",
    "elements": E,
}

with open(r"E:\WorkBuddy\SAP 登陆器\build\manual_config.json", "w", encoding="utf-8") as f:
    json.dump(config, f, ensure_ascii=False, indent=1)

print(f"OK elements={len(E)} figs={_FIG_NO} -> build/manual_config.json")

# 加 --build 时直接调用 pdfkit 生成 PDF；不带参数时仅输出排版配置 JSON
if "--build" in sys.argv:
    sys.path.insert(0, r"C:\Users\camyo\.workbuddy\skills\pdfkit-py\scripts")
    from pdfkit.commands.pdf_create import handler
    result = handler(config)
    print("PDF:", result["output"], "bytes:", result["file_size_bytes"])
