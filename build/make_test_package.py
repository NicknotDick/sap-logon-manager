# -*- coding: utf-8 -*-
"""组装 v1.7.0 本地测试包（不提交 GitHub）。

产物：
  release/SAP登录管理器-v1.7.0/          zip 目录版（exe + 5 原生 DLL + 分发说明）
  release/SAP登录管理器-v1.7.0.zip
  release/SAP登录管理器-v1.7.0-单文件版.exe  （含 5 个原生 DLL 的自解压单文件）
"""
import pathlib
import shutil
import zipfile

ROOT = pathlib.Path(r"E:\WorkBuddy\SAP 登陆器")
DIST = ROOT / "dist"
REL = ROOT / "release"
VER = "v1.7.0"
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

NOTES = """SAP 登录管理器 v1.7.0 —— 分发说明（本地测试包）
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

【二、本版更新（v1.7.0，2026-12-24）】

1. 「上次登录客户端」：主界面上方（竖向精简模式为顶部卡片）显示全局最近一次
   成功登录的系统 + 客户端号 + 账号 + 语言，点「一键登录」即按该参数直接登录。
   无记录或对应系统已删除时按钮置灰；快照只存账号名，密码仍在加密凭据库。
2. 界面双模式：标题栏右上角、紧邻最小化按钮左侧的模式按钮（悬停有提示）
   在「完整模式 A」与「竖向精简模式 D」间随时切换；默认进入竖向精简模式，
   窗口收窄为 280px 竖向常驻条。
3. 贴边隐藏：精简模式下窗口拖到屏幕左/右边缘或顶部边缘（约 20px 内）自动隐藏到该边缘之外，
   鼠标移到对应屏幕边缘缓缓滑出（滑出时置顶不被遮挡），离开后缓缓收回（缓动动画）；精简模式自绘拖拽，拖动时不触发
   Windows 半屏吸附，拖到顶部也不会最大化。最大化/还原图标改为矢量方框，与其它标题栏图标风格统一。
   最大化状态下切换为精简模式会自动还原为普通窗口并竖向精简显示（精简模式无最大化形态）。
4. 设置 → 窗口行为：新增「靠近屏幕边缘自动缩进」开关（默认开）、
   「启动时使用竖向精简模式」，均记忆到下次启动。
5. 列表行去除「登录」文字按钮，统一改为联通状态指示灯（在线绿 / 离线红 / 检测中黄 / 未检测灰）；
   上次登录账号显示为「姓名(账号)」，无姓名时直接显示账号。
6. 关于窗口新增「更多资讯」栏目，展示微信公众号二维码（微信搜一搜「SAP散修」）。
7. 精简模式优化：搜索框与下方列表容器同宽，列表滚动条调细为默认的一半，
   移除搜索框右侧不需要的符号按钮。
8. 操作手册同步更新至 v1.7.0，新增 9.12 / 9.13 两节。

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
        "-o", str(tmp), "--nologo",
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
