using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using TNYERP.Models;
using TNYERP.Services;

namespace TNYERP.Data
{
    /// <summary>
    /// 系统设置仓储：员工、打印模板、经营参数、系统参数、单据号规则、权限矩阵与操作日志。
    /// 全部落 data\tnyerp.db；旧 config/*.json 只在首次升级时导入一次，之后运行期不再读写这些 JSON。
    /// </summary>
    public static class SettingsDb
    {
        private const string Schema = @"
CREATE TABLE IF NOT EXISTS app_meta (
  key         TEXT PRIMARY KEY,
  value       TEXT NOT NULL,
  updated_at  TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS employees (
  id            TEXT PRIMARY KEY,
  name          TEXT NOT NULL,
  role          TEXT NOT NULL,
  phone         TEXT,
  active        INTEGER NOT NULL DEFAULT 1,
  joined        TEXT,
  is_admin      INTEGER NOT NULL DEFAULT 0,
  password_hash TEXT,
  password_salt TEXT,
  sort          INTEGER NOT NULL DEFAULT 0,
  updated_at    TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS print_template (
  id              INTEGER PRIMARY KEY CHECK (id = 1),
  shop_name       TEXT,
  shop_line       TEXT,
  receipt_thanks  TEXT,
  receipt_footer  TEXT,
  delivery_terms  TEXT,
  delivery_footer TEXT,
  pickup_message  TEXT,
  updated_at      TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS shop_options (
  id              INTEGER PRIMARY KEY CHECK (id = 1),
  rush_rate       REAL NOT NULL DEFAULT 30,
  default_deposit REAL NOT NULL DEFAULT 500,
  lead_hours      INTEGER NOT NULL DEFAULT 8,
  pickup_days     INTEGER NOT NULL DEFAULT 30,
  demo_mode       INTEGER NOT NULL DEFAULT 0,
  updated_at      TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS system_params (
  key         TEXT PRIMARY KEY,
  group_key   TEXT NOT NULL,
  name        TEXT NOT NULL,
  value       TEXT,
  suffix      TEXT,
  description TEXT,
  kind        TEXT NOT NULL,
  sort        INTEGER NOT NULL DEFAULT 0,
  updated_at  TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS numbering_rules (
  key         TEXT PRIMARY KEY,
  name        TEXT NOT NULL,
  prefix      TEXT NOT NULL,
  seq_width   INTEGER NOT NULL DEFAULT 4,
  start_at    INTEGER NOT NULL DEFAULT 1,
  date_format TEXT NOT NULL DEFAULT 'yyMM',
  updated_at  TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS permission_rules (
  perm        TEXT NOT NULL,
  role        TEXT NOT NULL,
  allowed     INTEGER NOT NULL DEFAULT 1,
  updated_at  TEXT NOT NULL,
  PRIMARY KEY(perm, role)
);

CREATE TABLE IF NOT EXISTS audit_entries (
  seq         INTEGER PRIMARY KEY AUTOINCREMENT,
  id          TEXT NOT NULL UNIQUE,
  at          TEXT NOT NULL,
  actor       TEXT,
  role        TEXT,
  module      TEXT,
  action      TEXT,
  target      TEXT,
  detail      TEXT
);

CREATE INDEX IF NOT EXISTS ix_audit_seq ON audit_entries(seq DESC);
";

        private static readonly object Gate = new();
        private static bool _ready;

        public static void Initialize()
        {
            if (_ready) return;
            lock (Gate)
            {
                if (_ready) return;
                Directory.CreateDirectory(AppPaths.DataDir);
                using var conn = Open();
                Exec(conn, Schema);
                // 旧库的 app_meta 只有 key/value；补 updated_at，避免迁移标记写入失败。
                if (!HasColumn(conn, "app_meta", "updated_at"))
                    Exec(conn, "ALTER TABLE app_meta ADD COLUMN updated_at TEXT NOT NULL DEFAULT ''");
                _ready = true;
            }
        }

        // ───────────────────────── 元数据（迁移标记 / 一次性种子标记） ─────────────────────────

        public static string Meta(string key)
        {
            Initialize();
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT value FROM app_meta WHERE key=$key";
            cmd.Parameters.AddWithValue("$key", key ?? "");
            return cmd.ExecuteScalar() as string;
        }

        public static bool HasMeta(string key)
        {
            string value = Meta(key);
            return value != null;
        }

        public static void SetMeta(string key, string value)
        {
            Initialize();
            using var conn = Open();
            UpsertMeta(conn, null, key, value);
        }

        private static void UpsertMeta(SqliteConnection conn, SqliteTransaction tx, string key, string value)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO app_meta(key, value, updated_at) VALUES($key, $value, $updated)
                                ON CONFLICT(key) DO UPDATE SET value=excluded.value, updated_at=excluded.updated_at";
            cmd.Parameters.AddWithValue("$key", key ?? "");
            cmd.Parameters.AddWithValue("$value", value ?? "");
            cmd.Parameters.AddWithValue("$updated", NowText());
            cmd.ExecuteNonQuery();
        }

        // ───────────────────────── 员工 ─────────────────────────

        public static List<Employee> LoadEmployees()
        {
            Initialize();
            var list = new List<Employee>();
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT id, name, role, phone, active, joined, is_admin, password_hash, password_salt
                                FROM employees ORDER BY sort, id";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new Employee
                {
                    Id = Text(r, 0),
                    Name = Text(r, 1),
                    Role = Text(r, 2),
                    Phone = Text(r, 3),
                    Active = Int(r, 4) != 0,
                    Joined = Text(r, 5),
                    IsAdmin = Int(r, 6) != 0,
                    PasswordHash = Text(r, 7),
                    PasswordSalt = Text(r, 8)
                });
            }
            return list;
        }

        public static void SaveEmployees(IEnumerable<Employee> employees)
        {
            Initialize();
            var list = employees?.ToList() ?? new List<Employee>();
            using var conn = Open();
            using var tx = conn.BeginTransaction();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM employees";
                cmd.ExecuteNonQuery();
            }
            int sort = 0;
            foreach (var e in list)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = @"INSERT INTO employees
                    (id, name, role, phone, active, joined, is_admin, password_hash, password_salt, sort, updated_at)
                    VALUES($id, $name, $role, $phone, $active, $joined, $admin, $hash, $salt, $sort, $updated)";
                cmd.Parameters.AddWithValue("$id", string.IsNullOrWhiteSpace(e.Id) ? Guid.NewGuid().ToString("N") : e.Id);
                cmd.Parameters.AddWithValue("$name", e.Name ?? "");
                cmd.Parameters.AddWithValue("$role", e.Role ?? "");
                cmd.Parameters.AddWithValue("$phone", e.Phone ?? "");
                cmd.Parameters.AddWithValue("$active", e.Active ? 1 : 0);
                cmd.Parameters.AddWithValue("$joined", e.Joined ?? "");
                cmd.Parameters.AddWithValue("$admin", e.IsAdmin ? 1 : 0);
                cmd.Parameters.AddWithValue("$hash", e.PasswordHash ?? "");
                cmd.Parameters.AddWithValue("$salt", e.PasswordSalt ?? "");
                cmd.Parameters.AddWithValue("$sort", sort++);
                cmd.Parameters.AddWithValue("$updated", NowText());
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }

        // ───────────────────────── 打印模板 ─────────────────────────

        public static PrintTemplate LoadTemplate()
        {
            Initialize();
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT shop_name, shop_line, receipt_thanks, receipt_footer,
                                       delivery_terms, delivery_footer, pickup_message
                                FROM print_template WHERE id=1";
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            return new PrintTemplate
            {
                ShopName = Text(r, 0),
                ShopLine = Text(r, 1),
                ReceiptThanks = Text(r, 2),
                ReceiptFooter = Text(r, 3),
                DeliveryTerms = Text(r, 4),
                DeliveryFooter = Text(r, 5),
                PickupMessage = Text(r, 6)
            };
        }

        public static void SaveTemplate(PrintTemplate t)
        {
            Initialize();
            t ??= new PrintTemplate();
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"INSERT INTO print_template
                (id, shop_name, shop_line, receipt_thanks, receipt_footer, delivery_terms, delivery_footer, pickup_message, updated_at)
                VALUES(1, $shop, $line, $thanks, $footer, $terms, $dfooter, $pickup, $updated)
                ON CONFLICT(id) DO UPDATE SET
                    shop_name=excluded.shop_name, shop_line=excluded.shop_line,
                    receipt_thanks=excluded.receipt_thanks, receipt_footer=excluded.receipt_footer,
                    delivery_terms=excluded.delivery_terms, delivery_footer=excluded.delivery_footer,
                    pickup_message=excluded.pickup_message, updated_at=excluded.updated_at";
            cmd.Parameters.AddWithValue("$shop", t.ShopName ?? "");
            cmd.Parameters.AddWithValue("$line", t.ShopLine ?? "");
            cmd.Parameters.AddWithValue("$thanks", t.ReceiptThanks ?? "");
            cmd.Parameters.AddWithValue("$footer", t.ReceiptFooter ?? "");
            cmd.Parameters.AddWithValue("$terms", t.DeliveryTerms ?? "");
            cmd.Parameters.AddWithValue("$dfooter", t.DeliveryFooter ?? "");
            cmd.Parameters.AddWithValue("$pickup", t.PickupMessage ?? "");
            cmd.Parameters.AddWithValue("$updated", NowText());
            cmd.ExecuteNonQuery();
        }

        // ───────────────────────── 经营参数 ─────────────────────────

        public static ShopOptions LoadShop()
        {
            Initialize();
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT rush_rate, default_deposit, lead_hours, pickup_days, demo_mode
                                FROM shop_options WHERE id=1";
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            return new ShopOptions
            {
                RushRate = Money(r, 0),
                DefaultDeposit = Money(r, 1),
                LeadHours = Int(r, 2),
                PickupDays = Int(r, 3),
                DemoMode = Int(r, 4) != 0
            };
        }

        public static void SaveShop(ShopOptions shop)
        {
            Initialize();
            shop ??= new ShopOptions();
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"INSERT INTO shop_options
                (id, rush_rate, default_deposit, lead_hours, pickup_days, demo_mode, updated_at)
                VALUES(1, $rush, $deposit, $lead, $pickup, $demo, $updated)
                ON CONFLICT(id) DO UPDATE SET
                    rush_rate=excluded.rush_rate, default_deposit=excluded.default_deposit,
                    lead_hours=excluded.lead_hours, pickup_days=excluded.pickup_days,
                    demo_mode=excluded.demo_mode, updated_at=excluded.updated_at";
            cmd.Parameters.AddWithValue("$rush", (double)shop.RushRate);
            cmd.Parameters.AddWithValue("$deposit", (double)shop.DefaultDeposit);
            cmd.Parameters.AddWithValue("$lead", shop.LeadHours);
            cmd.Parameters.AddWithValue("$pickup", shop.PickupDays);
            cmd.Parameters.AddWithValue("$demo", shop.DemoMode ? 1 : 0);
            cmd.Parameters.AddWithValue("$updated", NowText());
            cmd.ExecuteNonQuery();
        }

        // ───────────────────────── 系统参数 ─────────────────────────

        public static List<SystemParam> LoadSystemParams()
        {
            Initialize();
            var list = new List<SystemParam>();
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT key, group_key, name, value, suffix, description, kind
                                FROM system_params ORDER BY sort, key";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new SystemParam
                {
                    Key = Text(r, 0),
                    GroupKey = Text(r, 1),
                    Name = Text(r, 2),
                    Value = Text(r, 3),
                    Suffix = Text(r, 4),
                    Description = Text(r, 5),
                    Kind = Text(r, 6)
                });
            }
            return list;
        }

        public static void SaveSystemParams(IEnumerable<SystemParam> items)
        {
            Initialize();
            var list = items?.ToList() ?? new List<SystemParam>();
            using var conn = Open();
            using var tx = conn.BeginTransaction();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM system_params";
                cmd.ExecuteNonQuery();
            }
            int sort = 0;
            foreach (var p in list)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = @"INSERT INTO system_params
                    (key, group_key, name, value, suffix, description, kind, sort, updated_at)
                    VALUES($key, $group, $name, $value, $suffix, $desc, $kind, $sort, $updated)";
                cmd.Parameters.AddWithValue("$key", p.Key ?? "");
                cmd.Parameters.AddWithValue("$group", p.GroupKey ?? "");
                cmd.Parameters.AddWithValue("$name", p.Name ?? "");
                cmd.Parameters.AddWithValue("$value", p.Value ?? "");
                cmd.Parameters.AddWithValue("$suffix", p.Suffix ?? "");
                cmd.Parameters.AddWithValue("$desc", p.Description ?? "");
                cmd.Parameters.AddWithValue("$kind", p.Kind ?? "text");
                cmd.Parameters.AddWithValue("$sort", sort++);
                cmd.Parameters.AddWithValue("$updated", NowText());
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }

        // ───────────────────────── 单据号规则 ─────────────────────────

        public static List<NumberRule> LoadNumberingRules()
        {
            Initialize();
            var list = new List<NumberRule>();
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT key, name, prefix, seq_width, start_at, date_format
                                FROM numbering_rules ORDER BY rowid";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new NumberRule
                {
                    Key = Text(r, 0),
                    Name = Text(r, 1),
                    Prefix = Text(r, 2),
                    SeqWidth = Int(r, 3),
                    StartAt = Int(r, 4),
                    DateFormat = Text(r, 5)
                });
            }
            return list;
        }

        public static void SaveNumberingRules(IEnumerable<NumberRule> rules)
        {
            Initialize();
            var list = rules?.ToList() ?? new List<NumberRule>();
            using var conn = Open();
            using var tx = conn.BeginTransaction();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM numbering_rules";
                cmd.ExecuteNonQuery();
            }
            foreach (var rule in list)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = @"INSERT INTO numbering_rules
                    (key, name, prefix, seq_width, start_at, date_format, updated_at)
                    VALUES($key, $name, $prefix, $width, $start, $format, $updated)";
                cmd.Parameters.AddWithValue("$key", rule.Key ?? "");
                cmd.Parameters.AddWithValue("$name", rule.Name ?? "");
                cmd.Parameters.AddWithValue("$prefix", rule.Prefix ?? "");
                cmd.Parameters.AddWithValue("$width", rule.SeqWidth);
                cmd.Parameters.AddWithValue("$start", rule.StartAt);
                cmd.Parameters.AddWithValue("$format", rule.DateFormat ?? "yyMM");
                cmd.Parameters.AddWithValue("$updated", NowText());
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }

        // ───────────────────────── 权限矩阵 ─────────────────────────

        public static Dictionary<string, string[]> LoadPermissions()
        {
            Initialize();
            var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT perm, role FROM permission_rules WHERE allowed=1 ORDER BY perm, role";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                string perm = Text(r, 0);
                if (!map.TryGetValue(perm, out var roles))
                {
                    roles = new List<string>();
                    map[perm] = roles;
                }
                roles.Add(Text(r, 1));
            }
            return map.ToDictionary(x => x.Key, x => x.Value.ToArray(), StringComparer.OrdinalIgnoreCase);
        }

        public static void SavePermissions(IReadOnlyDictionary<string, string[]> rules)
        {
            Initialize();
            using var conn = Open();
            using var tx = conn.BeginTransaction();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM permission_rules";
                cmd.ExecuteNonQuery();
            }
            foreach (var kv in rules)
            {
                foreach (var role in kv.Value ?? Array.Empty<string>())
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = @"INSERT INTO permission_rules(perm, role, allowed, updated_at)
                                        VALUES($perm, $role, 1, $updated)";
                    cmd.Parameters.AddWithValue("$perm", kv.Key ?? "");
                    cmd.Parameters.AddWithValue("$role", role ?? "");
                    cmd.Parameters.AddWithValue("$updated", NowText());
                    cmd.ExecuteNonQuery();
                }
            }
            tx.Commit();
        }

        // ───────────────────────── 操作日志 ─────────────────────────

        public static List<AuditEntry> LoadAudit(int limit = 500)
        {
            Initialize();
            var list = new List<AuditEntry>();
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT id, at, actor, role, module, action, target, detail
                                FROM audit_entries ORDER BY seq DESC LIMIT $limit";
            cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new AuditEntry
                {
                    Id = Text(r, 0),
                    At = ParseTime(Text(r, 1)),
                    Actor = Text(r, 2),
                    Role = Text(r, 3),
                    Module = Text(r, 4),
                    Action = Text(r, 5),
                    Target = Text(r, 6),
                    Detail = Text(r, 7)
                });
            }
            return list;
        }

        public static void InsertAudit(AuditEntry entry)
        {
            if (entry == null) return;
            Initialize();
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"INSERT INTO audit_entries(id, at, actor, role, module, action, target, detail)
                                VALUES($id, $at, $actor, $role, $module, $action, $target, $detail)";
            cmd.Parameters.AddWithValue("$id", string.IsNullOrWhiteSpace(entry.Id) ? Guid.NewGuid().ToString("N") : entry.Id);
            cmd.Parameters.AddWithValue("$at", entry.At.ToString("o", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$actor", entry.Actor ?? "");
            cmd.Parameters.AddWithValue("$role", entry.Role ?? "");
            cmd.Parameters.AddWithValue("$module", entry.Module ?? "");
            cmd.Parameters.AddWithValue("$action", entry.Action ?? "");
            cmd.Parameters.AddWithValue("$target", entry.Target ?? "");
            cmd.Parameters.AddWithValue("$detail", entry.Detail ?? "");
            cmd.ExecuteNonQuery();
        }

        public static void SaveAudit(IEnumerable<AuditEntry> entries)
        {
            Initialize();
            var list = (entries ?? Enumerable.Empty<AuditEntry>()).ToList();
            using var conn = Open();
            using var tx = conn.BeginTransaction();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM audit_entries";
                cmd.ExecuteNonQuery();
            }
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var entry = list[i];
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = @"INSERT INTO audit_entries(id, at, actor, role, module, action, target, detail)
                                    VALUES($id, $at, $actor, $role, $module, $action, $target, $detail)";
                cmd.Parameters.AddWithValue("$id", string.IsNullOrWhiteSpace(entry.Id) ? Guid.NewGuid().ToString("N") : entry.Id);
                cmd.Parameters.AddWithValue("$at", entry.At.ToString("o", CultureInfo.InvariantCulture));
                cmd.Parameters.AddWithValue("$actor", entry.Actor ?? "");
                cmd.Parameters.AddWithValue("$role", entry.Role ?? "");
                cmd.Parameters.AddWithValue("$module", entry.Module ?? "");
                cmd.Parameters.AddWithValue("$action", entry.Action ?? "");
                cmd.Parameters.AddWithValue("$target", entry.Target ?? "");
                cmd.Parameters.AddWithValue("$detail", entry.Detail ?? "");
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }

        public static void TrimAudit(int keep)
        {
            Initialize();
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"DELETE FROM audit_entries
                                WHERE seq NOT IN (SELECT seq FROM audit_entries ORDER BY seq DESC LIMIT $keep)";
            cmd.Parameters.AddWithValue("$keep", Math.Max(1, keep));
            cmd.ExecuteNonQuery();
        }

        // ───────────────────────── 基础连接与工具 ─────────────────────────

        private static SqliteConnection Open()
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            var conn = new SqliteConnection("Data Source=" + AppPaths.DbPath + ";Mode=ReadWriteCreate;Cache=Shared");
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

        private static bool HasColumn(SqliteConnection conn, string table, string column)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA table_info(" + table + ")";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (string.Equals(r.GetString(1), column, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static string NowText() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

        private static string Text(SqliteDataReader r, int i) => r.IsDBNull(i) ? "" : r.GetString(i);
        private static int Int(SqliteDataReader r, int i) => r.IsDBNull(i) ? 0 : Convert.ToInt32(r.GetValue(i), CultureInfo.InvariantCulture);
        private static decimal Money(SqliteDataReader r, int i) => r.IsDBNull(i) ? 0m : Convert.ToDecimal(r.GetValue(i), CultureInfo.InvariantCulture);

        private static DateTime ParseTime(string value)
        {
            return DateTime.TryParse(value, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out DateTime parsed) ? parsed : DateTime.Now;
        }
    }
}
