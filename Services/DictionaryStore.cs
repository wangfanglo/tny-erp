using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TNYERP.Data;
using TNYERP.Models;

namespace TNYERP.Services
{
    /// <summary>
    /// 基础字典仓储：分类固定，字典项可维护，落 %LOCALAPPDATA%\TNYERP\data\tnyerp.db 的 dictionary_entries 表。
    /// 新增/编辑/删除后立即写库；外协页、开单页等通过 Values(category) 统一取值。
    /// 旧 config\dictionaries.json 仅在首次迁移时导入，成功后改名归档，不再作为运行期数据源。
    /// </summary>
    public static class DictionaryStore
    {
        public static readonly string DbPath = AppPaths.DbPath;

        /// <summary>旧版 JSON 路径：只用于首次迁移与坏库兜底。</summary>
        public static readonly string LegacyFilePath = Path.Combine(AppPaths.ConfigDir, "dictionaries.json");

        private const string MigrationMetaKey = "dictionary.migrated";
        private const string UnitSeedMetaKey = "dictionary.unit_seed";
        private const string EmployeeRoleSeedMetaKey = "dictionary.employee_role_seed";
        private const string ProcessStageMetaKey = "dictionary.process_stage";

        private const string TableSchema = @"
CREATE TABLE IF NOT EXISTS dictionary_entries (
  id           INTEGER PRIMARY KEY AUTOINCREMENT,
  category     TEXT NOT NULL,
  code         TEXT NOT NULL,
  name         TEXT NOT NULL,
  value        TEXT,
  sort         INTEGER NOT NULL DEFAULT 0,
  enabled      INTEGER NOT NULL DEFAULT 1,
  algorithm    TEXT,
  note         TEXT,
  updated_at   TEXT NOT NULL,
  UNIQUE(category, code)
);
CREATE INDEX IF NOT EXISTS ix_dictionary_category ON dictionary_entries(category, sort);
";

        /// <summary>默认单位只迁移一次；打完标记后，用户删掉的默认单位不会在重启时被补回来。</summary>
        private const string LegacyUnitSeedFile = "unit-seed.done";
        /// <summary>默认员工角色同样只补一次，之后以字典页的增删为准。</summary>
        private const string LegacyEmployeeRoleSeedFile = "employee-role-seed.done";
        /// <summary>工艺工序改生产阶段，老库替换一次。</summary>
        private const string LegacyProcessStageSeedFile = "process-stage-seed.done";

        private static readonly JsonSerializerOptions Json = new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        /// <summary>固定分类：顺序即左侧列表顺序。</summary>
        public static readonly (string Key, string Name, string Hint)[] CategoryDefs =
        {
            ("unit",         "计量单位",   "工单/报价/外协数量单位"),
            ("paper",        "纸张类型",   "开单与库存常用纸名"),
            ("process",      "状态及工序", "生产阶段（工单状态），驱动看板泳道与工单流转"),
            ("outsource",    "外协厂商",   "装订/烫金/覆膜等外部厂"),
            ("settlement",   "结算方式",   "客户账期与收款方式"),
            ("customerTier", "客户等级",   "客户分层与跟进优先级"),
            ("employeeRole", "员工角色设置", "员工账号可选角色来源")
        };

        public static ObservableCollection<DictionaryEntry> Items { get; private set; } = new();
        public static event Action Changed;

        static DictionaryStore() => Load();

        public static void Load()
        {
            Directory.CreateDirectory(AppPaths.ConfigDir);
            try
            {
                SettingsDb.Initialize();
                EnsureTable();
                var dbItems = ReadAllFromDb();

                // 空表才迁移/补默认：旧 JSON 只在首次导入时读取；之后以 SQLite 为唯一运行期数据源。
                if (dbItems.Count == 0)
                {
                    var seed = (HasMarker(MigrationMetaKey, "dictionaries-sqlite.done")
                        ? null : ReadLegacyJson()) ?? DefaultEntries();
                    ReplaceAllInDb(seed);
                    SetMarker(MigrationMetaKey);
                    ArchiveLegacyJson();
                    dbItems = seed;
                }

                Items = new ObservableCollection<DictionaryEntry>(dbItems);
                EnsureUnitRules();
                EnsureEmployeeRoles();
                EnsureProcessStages();
                StageFlow.Apply(Values("process"));
            }
            catch (Exception ex)
            {
                // 数据库暂时不可读时退回旧 JSON/默认字典供本次会话使用，但绝不回写，避免覆盖坏库。
                StorageAlert.Report("读取基础字典", ex);
                var fallback = ReadLegacyJson() ?? DefaultEntries();
                Items = new ObservableCollection<DictionaryEntry>(fallback);
            }
        }

        public static void Save()
        {
            try
            {
                ReplaceAllInDb(Items.ToList());
            }
            catch (Exception ex)
            {
                // 字典写库失败不打断业务；内存中仍可继续使用，但状态栏要能看到。
                StorageAlert.Report("保存基础字典", ex);
            }
            try { Changed?.Invoke(); } catch { }
        }

        /// <summary>新增一条字典项：先直接 INSERT 落库，成功后再进内存。</summary>
        public static bool InsertEntry(DictionaryEntry entry)
        {
            if (entry == null) return false;
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                InsertOne(conn, tx, entry);
                tx.Commit();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("新增字典项", ex);
                return false;
            }

            Items.Add(entry);
            NotifyChanged();
            return true;
        }

        /// <summary>修改一条字典项：按原编码定位并 UPDATE，成功后同步内存；编码可改。</summary>
        public static bool UpdateEntry(DictionaryEntry updated, string originalCode)
        {
            if (updated == null) return false;
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = @"UPDATE dictionary_entries SET
                        code=$code, name=$name, value=$value, sort=$sort, enabled=$enabled,
                        algorithm=$algorithm, note=$note, updated_at=$updated
                        WHERE category=$category AND code=$oldCode";
                    cmd.Parameters.AddWithValue("$category", updated.Category ?? "");
                    cmd.Parameters.AddWithValue("$oldCode", originalCode ?? "");
                    cmd.Parameters.AddWithValue("$code", updated.Code ?? "");
                    cmd.Parameters.AddWithValue("$name", updated.Name ?? "");
                    cmd.Parameters.AddWithValue("$value", updated.Value ?? "");
                    cmd.Parameters.AddWithValue("$sort", updated.Sort);
                    cmd.Parameters.AddWithValue("$enabled", updated.Enabled ? 1 : 0);
                    cmd.Parameters.AddWithValue("$algorithm", updated.Algorithm ?? "");
                    cmd.Parameters.AddWithValue("$note", updated.Note ?? "");
                    cmd.Parameters.AddWithValue("$updated", NowText());
                    if (cmd.ExecuteNonQuery() != 1)
                        throw new InvalidOperationException("字典项不存在，或原编码已被其他操作修改。");
                }
                tx.Commit();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("修改字典项", ex);
                return false;
            }

            var existing = Items.FirstOrDefault(x => x.Category == updated.Category
                && string.Equals(x.Code, originalCode, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
            {
                Items.Add(updated);
            }
            else
            {
                existing.Code = updated.Code;
                existing.Name = updated.Name;
                existing.Value = updated.Value;
                existing.Sort = updated.Sort;
                existing.Enabled = updated.Enabled;
                existing.Algorithm = updated.Algorithm;
                existing.Note = updated.Note;
            }
            NotifyChanged();
            return true;
        }

        /// <summary>删除一条字典项：先 DELETE 落库，成功后再移出内存。</summary>
        public static bool DeleteEntry(DictionaryEntry entry)
        {
            if (entry == null) return false;
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = "DELETE FROM dictionary_entries WHERE category=$category AND code=$code";
                    cmd.Parameters.AddWithValue("$category", entry.Category ?? "");
                    cmd.Parameters.AddWithValue("$code", entry.Code ?? "");
                    if (cmd.ExecuteNonQuery() != 1)
                        throw new InvalidOperationException("字典项不存在，或已被其他操作删除。");
                }
                tx.Commit();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("删除字典项", ex);
                return false;
            }

            var existing = Items.FirstOrDefault(x => x.Category == entry.Category
                && string.Equals(x.Code, entry.Code, StringComparison.OrdinalIgnoreCase));
            if (existing != null) Items.Remove(existing);
            NotifyChanged();
            return true;
        }

        /// <summary>启停一条字典项：只 UPDATE enabled，成功后同步内存。</summary>
        public static bool SetEnabled(DictionaryEntry entry, bool enabled)
        {
            if (entry == null) return false;
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = @"UPDATE dictionary_entries SET enabled=$enabled, updated_at=$updated
                        WHERE category=$category AND code=$code";
                    cmd.Parameters.AddWithValue("$category", entry.Category ?? "");
                    cmd.Parameters.AddWithValue("$code", entry.Code ?? "");
                    cmd.Parameters.AddWithValue("$enabled", enabled ? 1 : 0);
                    cmd.Parameters.AddWithValue("$updated", NowText());
                    if (cmd.ExecuteNonQuery() != 1)
                        throw new InvalidOperationException("字典项不存在，或已被其他操作修改。");
                }
                tx.Commit();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("启停字典项", ex);
                return false;
            }

            entry.Enabled = enabled;
            NotifyChanged();
            return true;
        }

        private static void NotifyChanged()
        {
            // 工艺工序改名 / 换顺序后，看板泳道与工单状态要立刻跟着换
            if (Items.Any(x => x.Category == "process"))
            {
                try { StageFlow.Apply(Values("process")); } catch { }
            }
            try { Changed?.Invoke(); } catch { }
        }

        private static string NowText() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

        private static List<DictionaryEntry> ReadLegacyJson()
        {
            try
            {
                if (!File.Exists(LegacyFilePath)) return null;
                var saved = JsonSerializer.Deserialize<List<DictionaryEntry>>(
                    File.ReadAllText(LegacyFilePath, Encoding.UTF8), Json);
                return saved != null && saved.Count > 0 ? saved : null;
            }
            catch
            {
                return null;
            }
        }

        private static void EnsureTable()
        {
            using var conn = Open();
            Exec(conn, TableSchema);
            // v0.9.7：长度口径已由产品价目判断，字典不再保存 length_rule。
            if (HasColumn(conn, "dictionary_entries", "length_rule"))
                Exec(conn, "ALTER TABLE dictionary_entries DROP COLUMN length_rule");
        }

        private static bool HasColumn(SqliteConnection conn, string table, string column)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA table_info(" + table + ")";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (string.Equals(Text(r, 1), column, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static List<DictionaryEntry> ReadAllFromDb()
        {
            var list = new List<DictionaryEntry>();
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT category, code, name, value, sort, enabled, algorithm, note
                                FROM dictionary_entries
                                ORDER BY category, sort, name";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new DictionaryEntry
                {
                    Category = Text(r, 0),
                    Code = Text(r, 1),
                    Name = Text(r, 2),
                    Value = Text(r, 3),
                    Sort = Int(r, 4),
                    Enabled = Int(r, 5) != 0,
                    Algorithm = Text(r, 6),
                    Note = Text(r, 7)
                });
            }
            return list;
        }

        private static void ReplaceAllInDb(IEnumerable<DictionaryEntry> entries)
        {
            var list = entries?.ToList() ?? new List<DictionaryEntry>();
            using var conn = Open();
            using var tx = conn.BeginTransaction();

            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM dictionary_entries";
                cmd.ExecuteNonQuery();
            }

            foreach (var entry in list)
            {
                InsertOne(conn, tx, entry);
            }

            tx.Commit();
        }

        private static void InsertOne(SqliteConnection conn, SqliteTransaction tx, DictionaryEntry entry)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO dictionary_entries
                (category, code, name, value, sort, enabled, algorithm, note, updated_at)
                VALUES($category, $code, $name, $value, $sort, $enabled, $algorithm, $note, $updated)";
            cmd.Parameters.AddWithValue("$category", entry.Category ?? "");
            cmd.Parameters.AddWithValue("$code", entry.Code ?? "");
            cmd.Parameters.AddWithValue("$name", entry.Name ?? "");
            cmd.Parameters.AddWithValue("$value", entry.Value ?? "");
            cmd.Parameters.AddWithValue("$sort", entry.Sort);
            cmd.Parameters.AddWithValue("$enabled", entry.Enabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$algorithm", entry.Algorithm ?? "");
            cmd.Parameters.AddWithValue("$note", entry.Note ?? "");
            cmd.Parameters.AddWithValue("$updated", NowText());
            cmd.ExecuteNonQuery();
        }

        /// <summary>一次性标记统一存 app_meta；旧 .done 文件仅用于升级时把已有标记搬进数据库。</summary>
        private static bool HasMarker(string metaKey, string legacyFileName)
        {
            if (SettingsDb.HasMeta(metaKey)) return true;
            string legacy = Path.Combine(AppPaths.ConfigDir, legacyFileName);
            if (!File.Exists(legacy)) return false;
            SetMarker(metaKey);
            return true;
        }

        private static void SetMarker(string metaKey)
        {
            try
            {
                SettingsDb.SetMeta(metaKey, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            }
            catch
            {
                // 标记写库失败只影响“空表/删后是否补默认”的判断，不阻断字典使用。
            }
        }

        private static void ArchiveLegacyJson()
        {
            try
            {
                if (!File.Exists(LegacyFilePath)) return;
                string backup = Path.Combine(AppPaths.ConfigDir,
                    "dictionaries.json.migrated-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                File.Move(LegacyFilePath, backup);
            }
            catch
            {
                // 归档失败不阻断迁移；主数据已经在 SQLite 中。
            }
        }

        private static SqliteConnection Open()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DbPath));
            var conn = new SqliteConnection("Data Source=" + DbPath + ";Mode=ReadWriteCreate;Cache=Shared");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=3000;";
            cmd.ExecuteNonQuery();
            return conn;
        }

        private static void Exec(SqliteConnection conn, string sql)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        private static string Text(SqliteDataReader r, int i) => r.IsDBNull(i) ? "" : r.GetString(i);
        private static int Int(SqliteDataReader r, int i) => r.IsDBNull(i) ? 0 : Convert.ToInt32(r.GetValue(i));

        public static void ResetDefaults()
        {
            Items = new ObservableCollection<DictionaryEntry>(DefaultEntries());
            EnsureUnitRules();
            Save();
        }

        /// <summary>计量单位可选列表：启用、按排序。</summary>
        public static List<DictionaryEntry> Units()
        {
            return Items
                .Where(x => x.Category == "unit" && x.Enabled)
                .OrderBy(x => x.Sort)
                .ThenBy(x => x.Name)
                .ToList();
        }

        /// <summary>按标准符号/编码/名称找单位，包含停用项，供历史价目解释使用。</summary>
        public static DictionaryEntry FindUnit(string unit)
        {
            string key = UnitRules.Normalize(unit);
            if (key.Length == 0) return null;
            return Items.FirstOrDefault(x =>
                x.Category == "unit"
                && (string.Equals(UnitRules.Normalize(x.Value), key, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(UnitRules.Normalize(x.Name), key, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(x.Code, key, StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>
        /// 旧 dictionaries.json 没有算法字段，启动时补齐；同时补上业务必需的单位。
        /// 只补缺，不覆盖用户已经配置的单位和算法。
        /// </summary>
        private static void EnsureUnitRules()
        {
            var algorithmUpdates = new List<DictionaryEntry>();

            foreach (var entry in Items.Where(x => x.Category == "unit").ToList())
            {
                if (string.IsNullOrWhiteSpace(entry.Algorithm))
                {
                    entry.Algorithm = UnitRules.GuessAlgorithm(entry.Value + " " + entry.Name + " " + entry.Code);
                    algorithmUpdates.Add(entry);
                }
            }

            // 默认单位只在首次迁移时补齐；之后用户删除的单位保持删除，不在每次启动时“复活”。
            if (!HasMarker(UnitSeedMetaKey, LegacyUnitSeedFile))
            {
                bool seedOk = true;
                foreach (var defaultEntry in DefaultEntries().Where(x => x.Category == "unit"))
                {
                    bool exists = Items.Any(x => x.Category == "unit"
                        && (string.Equals(x.Code, defaultEntry.Code, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(x.Name, defaultEntry.Name, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(x.Value, defaultEntry.Value, StringComparison.OrdinalIgnoreCase)));
                    if (!exists && !InsertEntry(defaultEntry)) seedOk = false;
                }
                if (seedOk) SetMarker(UnitSeedMetaKey);
            }

            if (algorithmUpdates.Count > 0) SaveUnitAlgorithms(algorithmUpdates);
        }

        /// <summary>只 UPDATE 需要补算法的单位，不重写整张字典表。</summary>
        private static bool SaveUnitAlgorithms(IEnumerable<DictionaryEntry> entries)
        {
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                foreach (var entry in entries)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = @"UPDATE dictionary_entries SET algorithm=$algorithm, updated_at=$updated
                                        WHERE category='unit' AND code=$code";
                    cmd.Parameters.AddWithValue("$algorithm", entry.Algorithm ?? "");
                    cmd.Parameters.AddWithValue("$code", entry.Code ?? "");
                    cmd.Parameters.AddWithValue("$updated", NowText());
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
                NotifyChanged();
                return true;
            }
            catch (Exception ex)
            {
                StorageAlert.Report("补写单位算法", ex);
                return false;
            }
        }

        /// <summary>首次出现员工角色分类时补一套默认角色；之后用户在字典里增删，不再自动复活。</summary>
        private static void EnsureEmployeeRoles()
        {
            if (HasMarker(EmployeeRoleSeedMetaKey, LegacyEmployeeRoleSeedFile)) return;

            bool seedOk = true;
            foreach (var defaultEntry in DefaultEntries().Where(x => x.Category == "employeeRole"))
            {
                bool exists = Items.Any(x => x.Category == "employeeRole"
                    && (string.Equals(x.Name, defaultEntry.Name, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(x.Code, defaultEntry.Code, StringComparison.OrdinalIgnoreCase)));
                if (!exists && !InsertEntry(defaultEntry)) seedOk = false;
            }
            if (seedOk) SetMarker(EmployeeRoleSeedMetaKey);
        }

        /// <summary>
        /// 工艺工序从「胶装/骑马钉…」这批加工工艺改成 5 个生产阶段（印前/印中/印后/待取件/已完成）。
        /// 只迁一次：老库里那批工艺已经没有下拉消费方（外协不再分工序），直接换掉。
        /// </summary>
        private static void EnsureProcessStages()
        {
            if (HasMarker(ProcessStageMetaKey, LegacyProcessStageSeedFile)) return;

            var stages = DefaultEntries().Where(x => x.Category == "process").ToList();
            var codes = new HashSet<string>(stages.Select(x => x.Code), StringComparer.OrdinalIgnoreCase);
            bool ok = true;

            foreach (var stale in Items.Where(x => x.Category == "process" && !codes.Contains(x.Code)).ToList())
                ok &= DeleteEntry(stale);

            foreach (var stage in stages)
            {
                bool exists = Items.Any(x => x.Category == "process" && string.Equals(x.Code, stage.Code, StringComparison.OrdinalIgnoreCase));
                if (!exists) ok &= InsertEntry(stage);
            }

            if (ok) SetMarker(ProcessStageMetaKey);
        }

        /// <summary>新增员工时可选的角色：只取启用的「员工角色设置」，按排序显示。</summary>
        public static List<string> EmployeeRoles()
        {
            return Items
                .Where(x => x.Category == "employeeRole" && x.Enabled)
                .OrderBy(x => x.Sort)
                .ThenBy(x => x.Name)
                .Select(x => x.Name)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct()
                .ToList();
        }

        public static List<DictionaryCategory> Categories()
        {
            var list = new List<DictionaryCategory>();
            foreach (var def in CategoryDefs)
            {
                list.Add(new DictionaryCategory
                {
                    Key = def.Key,
                    Name = def.Name,
                    Hint = def.Hint,
                    Count = Items.Count(x => x.Category == def.Key)
                });
            }
            return list;
        }

        public static string CategoryName(string key)
        {
            foreach (var def in CategoryDefs)
            {
                if (def.Key == key) return def.Name;
            }
            return key;
        }

        private static DictionaryEntry E(string category, string code, string name, string value,
            int sort, string note = "", string algorithm = "")
        {
            return new DictionaryEntry
            {
                Category = category,
                Code = code,
                Name = name,
                Value = value,
                Sort = sort,
                Enabled = true,
                Note = note,
                Algorithm = algorithm
            };
        }

        private static DictionaryEntry U(string code, string name, string value, int sort,
            string algorithm, string note = "") =>
            E("unit", code, name, value, sort, note, algorithm);

        private static List<DictionaryEntry> DefaultEntries() => new()
        {
            U("ZHANG", "张", "张", 10, UnitRules.Count),
            U("BEN", "本", "本", 20, UnitRules.Count),
            U("FEN", "份", "份", 30, UnitRules.Count),
            U("MIAN", "面", "面", 40, UnitRules.Count),
            U("HE", "盒", "盒", 50, UnitRules.Count),
            U("JIAN", "件", "件", 60, UnitRules.Count),
            U("CI", "次", "次", 70, UnitRules.Count),
            U("M2", "平方米", "m²", 80, UnitRules.Area),
            U("MI", "米", "米", 90, UnitRules.Length),
            U("CM", "厘米", "厘米", 100, UnitRules.Length),
            U("BAO", "包", "包", 110, UnitRules.Count, "整包售卖"),
            U("XIANG", "箱", "箱", 120, UnitRules.Count, "整箱售卖"),
            U("ZHI", "支", "支", 130, UnitRules.Count, "单支售卖"),
            U("JUAN", "卷", "卷", 140, UnitRules.Count, "整卷售卖"),
            U("DAI", "袋", "袋", 150, UnitRules.Count, "整袋售卖"),
            U("PING", "瓶", "瓶", 160, UnitRules.Count, "单瓶售卖"),
            U("LING", "令", "令", 170, UnitRules.Count, "纸张整令"),
            U("TIAO", "条", "条", 180, UnitRules.Count),
            U("GEN", "根", "根", 190, UnitRules.Count, "单根售卖"),
            U("KUAI", "块", "块", 200, UnitRules.Count),
            U("ZU", "组", "组", 210, UnitRules.Count),
            U("PI", "批", "批", 220, UnitRules.Count),
            U("XIANGMU", "项", "项", 230, UnitRules.Count),


            E("paper", "SJ70", "双胶纸 70g", "双胶纸 70g", 10, "试卷/内页常用"),
            E("paper", "SJ80", "双胶纸 80g", "双胶纸 80g", 20, "内页常用"),
            E("paper", "TB128", "铜版纸 128g", "铜版纸 128g", 30, "彩页/画册"),
            E("paper", "TB157", "铜版纸 157g", "铜版纸 157g", 40, "折页/海报"),
            E("paper", "YM250", "哑粉纸 250g", "哑粉纸 250g", 50, "封面"),
            E("paper", "BK250", "白卡纸 250g", "白卡纸 250g", 60, "封面/名片"),
            E("paper", "PW", "皮纹纸", "皮纹纸", 70, "高档封面"),
            E("paper", "BJG", "不干胶", "不干胶", 80, "标签/贴纸"),

            // 工艺工序 = 生产阶段（不是加工工艺）：工单状态与生产看板泳道都按这 5 个阶段走。
            E("process", "YQ",  "印前",   "印前",   10, "设计/排版"),
            E("process", "YZ",  "印中",   "印中",   20, "制作/印刷"),
            E("process", "YH",  "印后",   "印后",   30, "后加工/安装"),
            E("process", "DQJ", "待取件", "待取件", 40, "自取/送货/快递"),
            E("process", "YWC", "已完成", "已完成", 50, "结单归档"),

            E("outsource", "HMZD", "恒美装订厂（外协）", "恒美装订厂（外协）", 10, "胶装/骑马钉"),
            E("outsource", "XYTJ", "鑫源烫金（外协）", "鑫源烫金（外协）", 20, "烫金/压痕"),
            E("outsource", "CRFM", "长荣覆膜（外协）", "长荣覆膜（外协）", 30, "覆膜/上光"),
            E("outsource", "XJPS", "湘江源配送（外协）", "湘江源配送（外协）", 40, "城外配送"),

            E("settlement", "XJ", "现结", "现结", 10),
            E("settlement", "YJ30", "月结 30 天", "月结 30 天", 20),
            E("settlement", "YF50", "预付 50%", "预付 50%", 30),
            E("settlement", "NB", "内部", "内部", 40, "自用/内部结算"),

            E("customerTier", "GJZ", "高价值", "高价值", 10, "月消费 2 万以上"),
            E("customerTier", "PT", "普通", "普通", 20),
            E("customerTier", "CJ", "沉睡", "沉睡", 30, "90 天未下单"),

            E("employeeRole", "ADMIN", "管理员", "管理员", 10, "系统默认管理员使用"),
            E("employeeRole", "CASHIER", "前台收银", "前台收银", 20, "接待、开单与收银"),
            E("employeeRole", "WORKSHOP", "车间生产", "车间生产", 30, "排版、印刷与后道"),
            E("employeeRole", "FINANCE", "财务", "财务", 40, "对账、收款与结算")
        };

        /// <summary>取某分类下启用的值（按排序、名称），供下拉/工序/厂商选择。</summary>
        public static List<string> Values(string category, bool onlyEnabled = true)
        {
            return Items
                .Where(x => x.Category == category && (!onlyEnabled || x.Enabled))
                .OrderBy(x => x.Sort)
                .ThenBy(x => x.Name)
                .Select(x => x.DisplayValue)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct()
                .ToList();
        }
    }
}
