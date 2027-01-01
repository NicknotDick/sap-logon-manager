# -*- coding: utf-8 -*-
"""组装 v1.8.0 本地测试包（不提交 GitHub）。

产物：
  release/SAP登录管理器-v1.8.0/          zip 目录版（exe + 5 原生 DLL + 分发说明）
  release/SAP登录管理器-v1.8.0.zip
  release/SAP登录管理器-v1.8.0-单文件版.exe  （含 5 个原生 DLL 的自解压单文件）
"""
import pathlib
import shutil
import zipfile

ROOT = pathlib.Path(r"E:\WorkBuddy\SAP 登陆器")
DIST = ROOT / "dist"
REL = ROOT / "release"
VER = "v1.8.0"
PKG_DIR = REL / f"SAP登录管理器-{VER}"
ZIP_OUT = REL / f"SAP登录管理器-{VER}.zip"
SINGLE_OUT = REL / f"SAP登录管理器-{VER}-单文件版.exe"

NATIVE = [
    "D3DCompiler_47_cor3.dll",
    "PenImc_cor3.dll",
    "PresentationNative_cor3.dll",
    "vcruntime140_cor3.dll",
    "wpfgfx_cor3.dll",
]

NOTES = """SAP 登录管理器 v1.8.0 —— 分发说明（本地测试包）
====================================

【零、升级前必做一步】

程序是「单实例」的：若旧版本还在后台（托盘里）运行，双击新版本不会弹第二个窗口。
升级步骤：
  1. 右下角托盘图标 → 右键 → 「退出」（或任务管理器结束 SAP登录管理器.exe）
  2. 再双击新版本

【一、必须整包分发，不能只发 exe】

本程序是 .NET 8 单文件版，但 WPF 的原生渲染库以旁置文件形式放在 exe 同目录：
    D3DCompiler_47_cor3.dll
    PenImc_cor3.dll
    PresentationNative_cor3.dll
    vcruntime140_cor3.dll
    wpfgfx_cor3.dll

只发 exe 会导致界面不出现。请整个文件夹解压后双击 SAP登录管理器.exe。

【二、本版更新（v1.8.0，2027-01-01）】

1. 登录方式严格二选一：「允许密码出现在命令行」默认勾选，勾选时仅走 `-pw` 静默登录
   （恢复 v1.6.5 手感，SAP 不弹登录框）；取消勾选才改用「不传密码 + 登录框自动填密码」，
   一次点击只发一个 sapshcut 请求，不再静默失败后回退重发。
2. 取消登录排队：双击 / 回车 / 右键菜单 / 快速搜索均立即发起登录，不排队、不等待间隔；
   批量登录仍按设置中的批量间隔逐条执行。
3. 同手势重复入口去重：同一系统 150ms 内被重复投递的登录入口自动忽略，防止一次手势
   发出两个 sapshcut、开出两个会话；不排队、不延迟，超过 150ms 的连续点击仍立即登录，
   不影响有意多开会话。
4. 登录可靠性修订：登录弹框守护排除旧弹框、密码框不再跨进程读回、跨进程消息加超时保护；
   临时 .sap 文件延迟清理；多次登录许可证确认框置顶提示且不自动点选。
5. 界面与本地化细节：精简模式换行与提示语悬停显示、英文界面名称统一为 SAP Launcher、
   高清标题栏图标、默认勾选/最近登录排序/启动进入精简模式、仅角标把手可长按拖拽排序、
   登录提示显示在列表框内。
6. 沿用 v1.7.0 功能：「上次登录客户端」一键登录、完整 / 竖向精简双模式与贴边缩进、
   多客户端 × 多账号右键选账号与语言、微信公众号「SAP散修」二维码。

升级：请先在托盘退出旧实例，再用本目录文件整体替换
（exe 与 5 个 DLL 必须同目录）。
"""


def main():
    exe = DIST / "SAP登录管理器.exe"
    if not exe.exists():
        raise SystemExit(f"缺少打包产物: {exe}")
    for n in NATIVE:
        if not (DIST / n).exists():
            raise SystemExit(f"缺少原生库: {n}")

    REL.mkdir(parents=True, exist_ok=True)
    if PKG_DIR.exists():
        shutil.rmtree(PKG_DIR)
    PKG_DIR.mkdir()

    shutil.copy2(exe, PKG_DIR / exe.name)
    for n in NATIVE:
        shutil.copy2(DIST / n, PKG_DIR / n)
    (PKG_DIR / "分发说明-必读.txt").write_text(NOTES, encoding="utf-8-sig")

    if ZIP_OUT.exists():
        ZIP_OUT.unlink()
    with zipfile.ZipFile(ZIP_OUT, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as z:
        for f in sorted(PKG_DIR.iterdir()):
            z.write(f, arcname=f"{PKG_DIR.name}/{f.name}")

    # 单文件版：把原生库自解压进 exe（本版以 zip 目录版为推荐，单文件版供对照测试）
    import subprocess
    sdk = pathlib.Path.home() / ".workbuddy/binaries/dotnet-sdk-8/dotnet.exe"
    tmp = REL / "_single_tmp"
    if tmp.exists():
        shutil.rmtree(tmp)
    tmp.mkdir()
    cmd = [
        str(sdk), "publish", str(ROOT / "src/SapLauncher/SapLauncher.csproj"),
        "-c", "Release", "-r", "win-x64", "--self-contained", "true",
        "-p:PublishSingleFile=true",
        "-p:IncludeNativeLibrariesForSelfExtract=true",
        "-p:EnableCompressionInSingleFile=true",
        "-p:DebugType=none",
        "-p:SatelliteResourceLanguages=zh-Hans",
        "-o", str(tmp), "--no-restore", "--nologo",
    ]
    r = subprocess.run(cmd, capture_output=True, text=True)
    if r.returncode != 0:
        raise SystemExit("单文件版发布失败:\n" + r.stdout[-1500:] + r.stderr[-1500:])
    built = tmp / "SapLauncher.exe"
    if not built.exists():
        raise SystemExit("单文件版未生成 exe")
    shutil.copy2(built, SINGLE_OUT)
    shutil.rmtree(tmp)

    for p in [ZIP_OUT, SINGLE_OUT, PKG_DIR / exe.name]:
        print(f"{p.name}: {p.stat().st_size} B")


if __name__ == "__main__":
    main()
