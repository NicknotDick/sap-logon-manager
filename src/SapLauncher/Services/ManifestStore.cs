using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using SapLauncher.Models;

namespace SapLauncher.Services;

/// <summary>manifest.json 读写：系统清单、分组、脚本登记与设置（不含任何密钥）。</summary>
public sealed class ManifestStore
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public ManifestData Data { get; private set; } = new();

    public void Load()
    {
        AppPaths.EnsureAll();
        Data = new ManifestData();   // 目标目录没有 manifest 时重置，避免沿用上一次加载的数据
        try
        {
            if (File.Exists(AppPaths.Manifest))
            {
                var json = File.ReadAllText(AppPaths.Manifest);
                var data = JsonSerializer.Deserialize<ManifestData>(json, Options);
                if (data is not null) Data = data;
            }
        }
        catch (Exception ex)
        {
            Log.Error("读取 manifest.json 失败，使用空清单", ex);
            Data = new ManifestData();
        }

        Normalize();
    }

    /// <summary>
    /// 载入/回滚后的统一规范化：容器集合兜底 + 老数据迁移。
    /// Load 与 RestoreLatestBackup 都必须经过此步骤，保证快照回滚后
    /// 「登录过的客户端」等新字段与首次加载行为一致。
    /// </summary>
    private void Normalize()
    {
        Data.Settings ??= new AppSettings();
        Data.Systems ??= new List<SapSystem>();
        Data.Groups ??= new List<GroupDef>();
        Data.Scripts ??= new List<ScriptDef>();
        // 界面模式与停靠侧只接受已知取值，异常值回退默认（默认竖向精简模式）
        if (Data.Settings.UiMode != "Full" && Data.Settings.UiMode != "Compact")
            Data.Settings.UiMode = "Compact";
        if (Data.Settings.DockEdge != "Left") Data.Settings.DockEdge = "Right";

        // 老数据兼容：新字段「登录过的客户端」在旧 manifest / 旧快照里不存在。
        // 用原有 LastClient（登录成功时记录的最后客户端）作为种子迁移一次，
        // 之后每次登录成功由 AccountService.MarkLoggedInClient 继续累积。
        foreach (var s in Data.Systems)
        {
            s.LoggedInClients ??= new List<string>();
            if (s.LoggedInClients.Count == 0 && !string.IsNullOrWhiteSpace(s.LastClient))
                s.LoggedInClients.Add(s.LastClient.Trim());
        }
    }

    public void Save()
    {
        AppPaths.EnsureAll();
        try
        {
            var json = JsonSerializer.Serialize(Data, Options);
            var tmp = AppPaths.Manifest + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, AppPaths.Manifest, true);
        }
        catch (Exception ex)
        {
            Log.Error("保存 manifest.json 失败", ex);
        }
    }

    /// <summary>同步前快照，保留最近 5 份，可回滚。</summary>
    public void Snapshot()
    {
        try
        {
            AppPaths.EnsureAll();
            if (!File.Exists(AppPaths.Manifest)) return;
            var target = Path.Combine(AppPaths.Backups, $"manifest-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            File.Copy(AppPaths.Manifest, target, true);

            var old = Directory.GetFiles(AppPaths.Backups, "manifest-*.json")
                .OrderByDescending(File.GetLastWriteTime).Skip(5).ToList();
            foreach (var f in old)
            {
                try { File.Delete(f); } catch { }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("创建同步快照失败：" + ex.Message);
        }
    }

    public IEnumerable<string> BackupFiles => Directory.Exists(AppPaths.Backups)
        ? Directory.GetFiles(AppPaths.Backups, "manifest-*.json").OrderByDescending(File.GetLastWriteTime)
        : Enumerable.Empty<string>();

    public bool RestoreLatestBackup(out string message)
    {
        var latest = BackupFiles.FirstOrDefault();
        if (latest is null)
        {
            message = Localizer.Get("Manifest.NoSnapshot");
            return false;
        }

        try
        {
            var json = File.ReadAllText(latest);
            var data = JsonSerializer.Deserialize<ManifestData>(json, Options);
            if (data is null) { message = Localizer.Get("Manifest.InvalidSnapshot"); return false; }
            Data = data;
            Normalize(); // 与 Load 相同的兜底与老数据迁移，保证回滚后行为一致
            Save();
            message = string.Format(Localizer.Get("Manifest.RolledBack"), Path.GetFileName(latest));
            return true;
        }
        catch (Exception ex)
        {
            message = string.Format(Localizer.Get("Manifest.RollbackFailed"), ex.Message);
            return false;
        }
    }
}
