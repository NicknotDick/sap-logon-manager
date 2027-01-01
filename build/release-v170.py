# -*- coding: utf-8 -*-
"""创建 GitHub Release v1.7.0 并上传 4 个 ASCII 名附件（幂等）。

Token 读取顺序：环境变量 GITHUB_TOKEN -> git credential fill -> 本地私有 token 文件。
不在脚本中硬编码或打印任何令牌。
"""
import os
import pathlib
import subprocess

import requests

REPO = "NicknotDick/sap-logon-manager"
API = "https://api.github.com"
TAG = "v1.7.0"
ROOT = pathlib.Path(r"E:\WorkBuddy\SAP 登陆器")
FALLBACK_TOKEN_FILE = pathlib.Path.home() / ".workbuddy" / "secrets" / "github_pat.txt"

# (附件名, 本地路径, Content-Type) —— 前两个命名与 UpdateChecker 精确匹配
ASSETS = [
    ("SAPLogonManager-v1.7.0.zip",
     ROOT / "release" / "SAP登录管理器-v1.7.0.zip", "application/zip"),
    ("SAPLogonManager-v1.7.0-SingleFile.exe",
     ROOT / "release" / "SAP登录管理器-v1.7.0-单文件版.exe", "application/octet-stream"),
    ("SAPLogonManager-User-Manual-v1.7.0.pdf",
     ROOT / "SAP登录管理器-操作使用手册-User-Manual.pdf", "application/pdf"),
    ("SAPLogonManager-Distribution-Notes-v1.7.0.txt",
     ROOT / "release" / "SAP登录管理器-v1.7.0" / "分发说明-必读.txt", "text/plain"),
]

BODY = """## SAP 登录管理器 v1.7.0

本版新增「上次登录客户端」一键登录、完整 / 竖向精简双模式与贴边自动缩进，并完成英文界面（**SAP Launcher**）全面本地化。操作手册同步更新至 v1.7.0。

### 主要更新

**上次登录客户端一键直达**
- 主界面上方（精简模式在顶部卡片）显示全局最近一次成功登录的「系统、客户端、账号、语言」，点「一键登录」直接进系统
- 卡片主文本在窄窗口下自动换行完整显示；参数说明默认隐藏，鼠标悬停到该区域时才显示
- 快照只保存账号名，密码仍保存在加密凭据库中；无记录或连接已删除时按钮置灰

**完整 / 竖向精简双模式与贴边缩进**
- 标题栏模式按钮（紧邻最小化左侧）随时切换完整布局与 280px 竖向常驻条
- 完整模式保留分组侧边栏、工具栏、连接列表与状态栏；精简模式集成搜索与上次登录卡片
- 设置 → 窗口行为可开启「靠近屏幕边缘自动缩进」：窗口贴到屏幕左/右/上边缘自动隐藏，鼠标移到边缘即平滑滑出，离开收回；精简模式自绘拖拽不触发 Windows 半屏吸附

**英文界面升级为 SAP Launcher 与全面中英文分离**
- 英文软件名统一为 **SAP Launcher**（窗口标题、托盘提示、单实例提示、桌面快捷方式）
- 系统托盘菜单与气泡通知、上次登录标签（Client / Last）、批量登录状态、同步摘要、连接描述与各类弹窗提示全部随中英文切换
- 列表行「上次登录时间」、自动识别下拉项、便携模式与回滚提示等剩余硬编码中文一并接入本地化资源

**细节与稳定性**
- 标题栏左上角显示 SAP 高清图标（从 256×256 母图按当前屏幕物理像素 1:1 解码，避免 16×16 拉伸模糊）与软件名
- 精简模式收紧图标与标题间距、隐藏不可用的最大化按钮，软件名完整显示不省略
- 单实例被占用提示、主密码引导、Windows Hello 提示等文案本地化完善

**登录可靠性修订（2026-12-24 晚间同步，2027-01-01 更新）**
- 「允许密码出现在命令行」严格二选一：默认勾选时**只用 `-pw` 静默登录**（不弹登录框、失败不自动改走填框，一次点击只发一个 sapshcut 请求）；取消勾选后才使用「弹登录框 + 自动填密码」
- 新增全局 FIFO 登录队列，手工双击、回车、右键与批量登录统一串行，连续点击多个相同或不同系统不再被拒绝，相邻请求间隔 1.0 秒
- 按本机实测耗时收紧超时：静默 5 秒、守护 12 秒；多次登录许可证确认框仍自动顺延等待人工确认
- 修复密码框跨进程读回误判、临时 `.sap` 过早删除、跨进程消息阻塞等问题；自检 58/58 通过

### 下载与使用

| 附件 | 说明 |
|---|---|
| `SAPLogonManager-v1.7.0.zip` | **推荐**。解压后运行 `SAP登录管理器.exe`；WPF 原生 DLL 必须与 exe 同目录 |
| `SAPLogonManager-v1.7.0-SingleFile.exe` | 单文件版，原生库首次运行时自解压到临时目录；受安全策略限制时改用 zip |
| `SAPLogonManager-User-Manual-v1.7.0.pdf` | 操作使用手册（v1.7.0，含新增功能章节、中英双语说明与纯演示数据截图） |
| `SAPLogonManager-Distribution-Notes-v1.7.0.txt` | 分发说明（必读）：升级步骤与整包分发要求 |

> 附件名使用 ASCII 是 GitHub Release 对非 ASCII 文件名过滤所致；zip 内文件仍为中文名。

### 升级提示

1. 先在**系统托盘退出旧实例**（旧实例可能不响应唤出指令，表现为「双击无反应」）。
2. 用新文件**整体替换**原目录，不要只拷 exe。
3. 保留原有数据目录 `%LOCALAPPDATA%\\SapLauncher`，连接与凭据不会丢失。

环境要求：Windows 10/11 x64、SAP GUI for Windows 7.40+（8.0 已实测）。

### 安全说明

- 未启用主密码时，安全性依赖 Windows 账户登录与文件权限；共享电脑建议启用主密码
- 日志只记录事件、错误码与异常堆栈，**从不记录密码**
"""


def get_token() -> str:
    env = os.environ.get("GITHUB_TOKEN", "").strip()
    if env:
        return env
    try:
        p = subprocess.run(
            ["git", "credential", "fill"],
            input="protocol=https\nhost=github.com\n\n",
            capture_output=True, text=True, timeout=20,
        )
        kv = dict(line.split("=", 1) for line in p.stdout.splitlines() if "=" in line)
        tok = kv.get("password", "").strip()
        if tok:
            return tok
    except Exception:
        pass
    if FALLBACK_TOKEN_FILE.exists():
        return FALLBACK_TOKEN_FILE.read_text(encoding="utf-8").strip()
    raise SystemExit("未找到 GitHub Token（请设置 GITHUB_TOKEN 或配置 git credential）")


def main():
    token = get_token()
    h = {
        "Authorization": "Bearer " + token,
        "Accept": "application/vnd.github+json",
        "X-GitHub-Api-Version": "2022-11-28",
        "User-Agent": "sap-launcher-release",
    }
    s = requests.Session()
    s.headers.update(h)
    base = f"{API}/repos/{REPO}/releases"

    r = s.get(f"{base}/tags/{TAG}", timeout=60)
    if r.status_code == 200:
        rel = r.json()
        print("Release 已存在，复用并更新说明:", rel["id"])
        u = s.patch(f"{base}/{rel['id']}", json={
            "name": "SAP 登录管理器 v1.7.0",
            "body": BODY,
            "target_commitish": "main",
        }, timeout=60)
        if u.status_code != 200:
            raise SystemExit(f"更新 Release 失败: HTTP {u.status_code} {u.text[:200]}")
    elif r.status_code == 404:
        r = s.post(base, json={
            "tag_name": TAG,
            "target_commitish": "main",
            "name": "SAP 登录管理器 v1.7.0",
            "body": BODY,
            "draft": False,
            "prerelease": False,
        }, timeout=120)
        if r.status_code not in (201, 204):
            raise SystemExit(f"创建 Release 失败: HTTP {r.status_code} {r.text[:300]}")
        if r.status_code == 201:
            rel = r.json()
            print("Release 已创建:", rel["id"])
        else:
            r = s.get(f"{base}/tags/{TAG}", timeout=60)
            rel = r.json()
            print("Release 已创建(204):", rel["id"])
    else:
        raise SystemExit(f"查询 Release 失败: HTTP {r.status_code}")

    rid = rel["id"]
    existing = s.get(f"{base}/{rid}/assets", timeout=60).json()
    for name, _, _ in ASSETS:
        for a in existing:
            if a["name"] == name:
                rr = s.delete(f"{base}/assets/{a['id']}", timeout=60)
                print("删除同名旧附件", name, "HTTP", rr.status_code)

    for name, path, ctype in ASSETS:
        with path.open("rb") as f:
            up = dict(h)
            up["Content-Type"] = ctype
            rr = requests.post(
                f"https://uploads.github.com/repos/{REPO}/releases/{rid}/assets",
                params={"name": name}, data=f, headers=up, timeout=600,
            )
        if rr.status_code not in (200, 201):
            raise SystemExit(f"上传附件失败 {name}: HTTP {rr.status_code} {rr.text[:200]}")
        j = rr.json()
        print(f"上传完成 {j['name']}: {j['size']} B  {j['browser_download_url']}")

    print("Release 地址:", rel["html_url"])


if __name__ == "__main__":
    main()
