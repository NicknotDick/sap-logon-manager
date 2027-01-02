# -*- coding: utf-8 -*-
"""创建/更新 GitHub Release 并上传 4 个 ASCII 名附件（幂等，支持参数化版本）。

用法：
  python build/release-v180.py            # 默认发布 v1.8.0
  python build/release-v180.py v1.8.1     # 发布指定版本（例如后续签名版）

同时修正 v1.7.0 Release 正文中已过时的「全局 FIFO 登录队列」描述。
Token 读取顺序：环境变量 GITHUB_TOKEN -> git credential fill -> 本地私有 token 文件。
不在脚本中硬编码或打印任何令牌。
"""
import os
import pathlib
import subprocess
import sys

import requests

REPO = "NicknotDick/sap-logon-manager"
API = "https://api.github.com"
ROOT = pathlib.Path(r"E:\WorkBuddy\SAP 登陆器")
FALLBACK_TOKEN_FILE = pathlib.Path.home() / ".workbuddy" / "secrets" / "github_pat.txt"

TAG = (sys.argv[1].strip() if len(sys.argv) > 1 else "v1.8.0")
if not TAG.startswith("v"):
    TAG = "v" + TAG


def build_assets(tag: str):
    """附件名规则与 UpdateChecker.ZipAssetName / SingleAssetName 保持一致。"""
    return [
        (f"SAPLogonManager-{tag}.zip",
         ROOT / "release" / f"SAP登录管理器-{tag}.zip", "application/zip"),
        (f"SAPLogonManager-{tag}-SingleFile.exe",
         ROOT / "release" / f"SAP登录管理器-{tag}-单文件版.exe", "application/octet-stream"),
        (f"SAPLogonManager-User-Manual-{tag}.pdf",
         ROOT / "SAP登录管理器-操作使用手册-User-Manual.pdf", "application/pdf"),
        (f"SAPLogonManager-Distribution-Notes-{tag}.txt",
         ROOT / "release" / f"SAP登录管理器-{tag}" / "分发说明-必读.txt", "text/plain"),
    ]


def build_body(tag: str) -> str:
    """Release 正文。历史增量描述固定保留 v1.8.0 起点；标题、附件表与当前版本随 tag 变化。"""
    return f"""## SAP 登录管理器 {tag}

本版聚焦登录链路：登录方式改为严格二选一、取消全局排队、新增同手势重复入口去重，同时完成一轮稳定性与界面细节修订。操作手册与分发说明同步更新至 {tag}。

### 主要更新

**1. 登录方式严格二选一（恢复 v1.6.5 不弹框手感）**
- 设置「允许密码出现在命令行」**默认勾选**：仅走 `-pw` 静默登录，SAP 直接建会话、**不弹登录框**；失败也不自动改走填框，一次点击只发一个 `sapshcut` 请求
- **取消勾选**：才改用「不传密码 + 登录框自动填密码」，密码不进命令行，适合对命令行密码有安全要求的环境
- 多次登录许可证确认框仍置顶提示，不自动点选

**2. 取消登录排队，即点即登**
- 移除 v1.7.0 的全局 FIFO 登录队列：双击、回车、右键菜单、快速搜索均**立即发起登录**，不排队、不等待间隔、不再出现「已加入登录队列」提示
- 批量登录仍按设置中的「批量登录间隔」逐条执行

**3. 同手势重复入口去重（防止一次点击登录两个会话）**
- 同一系统 150ms 内被重复投递到登录入口时自动忽略，避免一次手势发出两个 `sapshcut`、在 SAP 里开出两个会话
- 这不是排队也不是点击冷却：超过 150ms 的每次点击仍立即登录，不影响有意连续多开会话

**4. 稳定性与界面细节**
- 登录弹框守护排除旧弹框、密码框不再跨进程读回、跨进程消息加超时保护，临时 `.sap` 文件延迟清理
- 精简模式换行与悬停提示、英文软件名统一为 **SAP Launcher**、高清 SAP 标题栏图标
- 默认勾选 / 按最近登录排序 / 启动进入精简模式；仅角标把手可长按拖拽排序；提示条显示在列表框内
- 内置自检 **57/57 通过**

### 下载与使用

| 附件 | 说明 |
|---|---|
| `SAPLogonManager-{tag}.zip` | **推荐**。解压后运行 `SAP登录管理器.exe`；WPF 原生 DLL 必须与 exe 同目录 |
| `SAPLogonManager-{tag}-SingleFile.exe` | 单文件版，原生库首次运行时自解压到临时目录；受安全策略限制时改用 zip |
| `SAPLogonManager-User-Manual-{tag}.pdf` | 操作使用手册（中英双语，纯演示数据截图） |
| `SAPLogonManager-Distribution-Notes-{tag}.txt` | 分发说明（必读）：升级步骤与整包分发要求 |

> 附件名使用 ASCII 是 GitHub Release 对非 ASCII 文件名过滤所致；zip 内文件仍为中文名。

### 升级提示

1. 先在**系统托盘退出旧实例**（旧实例可能不响应唤出指令，表现为「双击无反应」）。
2. 用新文件**整体替换**原目录，不要只拷 exe。
3. 保留原有数据目录 `%LOCALAPPDATA%\\SapLauncher`，连接与凭据不会丢失。

环境要求：Windows 10/11 x64、SAP GUI for Windows 7.40+（8.0 已实测）。

### 安全说明

- 勾选「允许密码出现在命令行」时，密码会短暂出现在启动进程的命令行里，同机进程列表可见；介意请取消勾选改用自动填框
- 未启用主密码时，安全性依赖 Windows 账户登录与文件权限；共享电脑建议启用主密码
- 日志只记录事件、错误码与异常堆栈，**从不记录密码**
"""


V170_OLD_LINE = "- 新增全局 FIFO 登录队列，手工双击、回车、右键与批量登录统一串行，连续点击多个相同或不同系统不再被拒绝，相邻请求间隔 1.0 秒"
V170_NEW_LINE = "- （v1.8.0 已取消全局 FIFO 登录队列，改为即点即登 + 150ms 同手势重复入口去重；请升级至 v1.8.0 及以上版本获取新行为）"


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


def fix_old_release_body(s: requests.Session, base: str):
    """把 v1.7.0 正文里已过时的队列描述改为指向 v1.8.0。"""
    r = s.get(f"{base}/tags/v1.7.0", timeout=60)
    if r.status_code != 200:
        print("跳过 v1.7.0 正文修正：HTTP", r.status_code)
        return
    rel = r.json()
    body = rel.get("body") or ""
    if V170_OLD_LINE not in body:
        print("v1.7.0 正文无需修正（未命中旧队列描述）")
        return
    patched = body.replace(V170_OLD_LINE, V170_NEW_LINE)
    u = s.patch(f"{base}/{rel['id']}", json={"body": patched}, timeout=60)
    print("v1.7.0 正文修正：HTTP", u.status_code)


def main():
    assets = build_assets(TAG)
    missing = [str(p) for _, p, _ in assets if not p.exists()]
    if missing:
        raise SystemExit("缺少发布产物，请先运行打包脚本：\n  " + "\n  ".join(missing))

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
            "name": f"SAP 登录管理器 {TAG}",
            "body": build_body(TAG),
            "target_commitish": "main",
        }, timeout=60)
        if u.status_code != 200:
            raise SystemExit(f"更新 Release 失败: HTTP {u.status_code} {u.text[:200]}")
    elif r.status_code == 404:
        r = s.post(base, json={
            "tag_name": TAG,
            "target_commitish": "main",
            "name": f"SAP 登录管理器 {TAG}",
            "body": build_body(TAG),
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
    for name, _, _ in assets:
        for a in existing:
            if a["name"] == name:
                rr = s.delete(f"{base}/{rid}/assets/{a['id']}", timeout=60)
                print("删除同名旧附件", name, "HTTP", rr.status_code)

    for name, path, ctype in assets:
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

    fix_old_release_body(s, base)
    print("Release 地址:", rel["html_url"])


if __name__ == "__main__":
    main()
