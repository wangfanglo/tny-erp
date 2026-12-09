using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using TNYERP.Data;
using TNYERP.Models;

namespace TNYERP.Services
{
    /// <summary>
    /// 操作日志与审计。关键动作（开单、收款、打印、导出、库存、财务、设置变更）统一写这里；
    /// 运行期落 data\tnyerp.db 的 audit_entries 表，保留最近 500 条；旧 audit\audit.json 只首次导入。
    /// </summary>
    public static class Audit
    {
        private static readonly string LegacyFilePath = Path.Combine(AppPaths.AuditDir, "audit.json");
        private static readonly JsonSerializerOptions Json = new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static ObservableCollection<AuditEntry> Entries { get; private set; } = new();
        public static event Action Changed;

        static Audit() => Load();

        public static void Log(string module, string action, string target, string detail)
        {
            try
            {
                var actor = AppConfig.Employees.FirstOrDefault(e => e.Active && e.Role == Perm.RoleName);
                var entry = new AuditEntry
                {
                    At = DateTime.Now,
                    Actor = actor?.Name ?? "系统",
                    Role = Perm.RoleName,
                    Module = module,
                    Action = action,
                    Target = target,
                    Detail = detail
                };
                Entries.Insert(0, entry);
                while (Entries.Count > 500) Entries.RemoveAt(Entries.Count - 1);
                SettingsDb.InsertAudit(entry);
                SettingsDb.TrimAudit(500);
                Changed?.Invoke();
            }
            catch (Exception ex)
            {
                // 审计不能拖垮业务，但写库失败必须让前台知道。
                StorageAlert.Report("写入操作日志", ex);
                Changed?.Invoke();
            }
        }

        public static List<AuditEntry> Query(string keyword, string module)
        {
            string kw = (keyword ?? "").Trim().ToLowerInvariant();
            return Entries.Where(e =>
                    (string.IsNullOrEmpty(module) || module == "全部模块" || e.Module == module) &&
                    (kw.Length == 0 || e.SearchText.Contains(kw)))
                .ToList();
        }

        public static string ExportCsv(IEnumerable<AuditEntry> rows)
        {
            string file = Path.Combine(Export.Dir, "操作日志_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".csv");
            var sb = new StringBuilder();
            sb.AppendLine("时间,操作人,角色,模块,动作,对象,详情");
            foreach (var e in rows)
            {
                sb.AppendLine(Export.Row(
                    e.At.ToString("yyyy-MM-dd HH:mm:ss"), e.Actor, e.Role, e.Module,
                    e.Action, e.Target ?? "", e.Detail ?? ""));
            }
            File.WriteAllText(file, sb.ToString(), new UTF8Encoding(true));
            return file;
        }

        private static void Load()
        {
            try
            {
                SettingsDb.Initialize();
                var saved = SettingsDb.LoadAudit(500);
                if (saved.Count > 0)
                {
                    Entries = new ObservableCollection<AuditEntry>(saved);
                    return;
                }

                var legacy = ReadLegacy();
                if (legacy != null && legacy.Count > 0)
                {
                    Entries = new ObservableCollection<AuditEntry>(legacy.Take(500));
                    SettingsDb.SaveAudit(Entries);
                    ArchiveLegacy();
                    return;
                }

                // 新装账套不种演示审计：列表里只留用户真实操作产生的记录。
                Entries = new ObservableCollection<AuditEntry>();
                SettingsDb.SaveAudit(Entries);
            }
            catch
            {
                // 数据库不可用时也不伪造日志：宁可列表空着，登录后的真实操作仍会继续记录。
                Entries = new ObservableCollection<AuditEntry>();
            }
        }

        private static List<AuditEntry> ReadLegacy()
        {
            try
            {
                if (!File.Exists(LegacyFilePath)) return null;
                return JsonSerializer.Deserialize<List<AuditEntry>>(
                    File.ReadAllText(LegacyFilePath, Encoding.UTF8), Json);
            }
            catch
            {
                return null;
            }
        }

        private static void ArchiveLegacy()
        {
            try
            {
                if (!File.Exists(LegacyFilePath)) return;
                string backup = LegacyFilePath + ".migrated-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Move(LegacyFilePath, backup, false);
            }
            catch
            {
                // 归档失败不阻断启动；数据库已经接管日志。
            }
        }
    }
}
