using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using TNYERP.Models;
using TNYERP.Services;

namespace TNYERP.Data
{
    /// <summary>
    /// QW-P0-1a 本地账套库：工单头 / 明细 / 客户 / 应收台账 / 收款流水。
    /// 只负责持久化，不反向依赖 SampleData，避免启动时静态初始化互相等待。
    /// </summary>
    public static partial class TnyerpDb
    {
        public static readonly string DataDir = AppPaths.DataDir;
        public static readonly string FilePath = AppPaths.DbPath;

        private const string Schema = @"
PRAGMA foreign_keys = ON;

CREATE TABLE IF NOT EXISTS customers (
  id          INTEGER PRIMARY KEY AUTOINCREMENT,
  name        TEXT NOT NULL COLLATE NOCASE UNIQUE,
  contact     TEXT,
  phone       TEXT,
  settlement  TEXT,
  group_name  TEXT,
  tier        TEXT,
  manual_tier INTEGER NOT NULL DEFAULT 0,
  spend       REAL NOT NULL DEFAULT 0,
  stored      REAL NOT NULL DEFAULT 0,
  last_order  TEXT,
  last_order_at TEXT,
  enabled     INTEGER NOT NULL DEFAULT 1,
  -- 审计字段统一放末尾
  created_at  TEXT NOT NULL
);

-- 客户分组（v0.9.45）：协议价按组继承，组内客户不必逐家维护
CREATE TABLE IF NOT EXISTS customer_groups (
  name        TEXT PRIMARY KEY COLLATE NOCASE,
  note        TEXT,
  created_at  TEXT NOT NULL
);

-- 协议价（v0.9.45）：客户级或分组级对「项目 + 规格 + 单位」的单价覆盖
CREATE TABLE IF NOT EXISTS price_agreements (
  id           INTEGER PRIMARY KEY AUTOINCREMENT,
  owner_type   TEXT NOT NULL,                      -- 客户 / 分组
  owner        TEXT NOT NULL COLLATE NOCASE,       -- 客户名或分组名
  item         TEXT NOT NULL,                      -- 项目，如「户外写真」
  spec         TEXT,                               -- 规格，空 = 不限规格
  unit         TEXT NOT NULL,                      -- 计价单位
  price        REAL NOT NULL DEFAULT 0,
  note         TEXT,
  created_at   TEXT NOT NULL,
  -- 有效期（v0.9.70）：空 = 立即生效 / 长期有效；取价时跳过已失效的行
  valid_from   TEXT,
  valid_until  TEXT,
  -- 审计字段统一放末尾
  updated_at   TEXT,
  UNIQUE(owner_type, owner, item, spec, unit)
);

CREATE TABLE IF NOT EXISTS customer_contacts (
  id            INTEGER PRIMARY KEY AUTOINCREMENT,
  customer_name TEXT NOT NULL COLLATE NOCASE,
  name          TEXT NOT NULL,
  role          TEXT,
  phone         TEXT,
  email         TEXT,
  is_primary    INTEGER NOT NULL DEFAULT 0,
  note          TEXT,
  created_at    TEXT NOT NULL,
  UNIQUE(customer_name, name, phone)
);

CREATE TABLE IF NOT EXISTS job_orders (
  seq         INTEGER PRIMARY KEY AUTOINCREMENT,
  no          TEXT NOT NULL UNIQUE,
  -- 客户与结算口径
  customer    TEXT,
  contact     TEXT,
  phone       TEXT,
  settlement  TEXT,
  -- 业务摘要
  item        TEXT,
  spec        TEXT,
  qty         INTEGER NOT NULL DEFAULT 0,
  unit        TEXT,
  -- 金额簇
  amount      REAL NOT NULL DEFAULT 0,
  discount    REAL NOT NULL DEFAULT 0,
  rush_fee    REAL NOT NULL DEFAULT 0,
  is_rush     INTEGER NOT NULL DEFAULT 0,
  paid        REAL NOT NULL DEFAULT 0,
  -- 状态与交付
  status      TEXT,
  done_at     TEXT,                            -- 结单时间（v0.9.44）：转成「已完成」时写入，看板据此归档
  notified_at TEXT,                            -- 取件通知时间（v0.9.44）
  delivery    TEXT,
  pickup      TEXT,
  owner       TEXT,
  store       TEXT,
  -- 关联单号（报价转单、作废重开）
  quote_no    TEXT,
  reissue_of  TEXT,                            -- 作废并重开出来的单，记原单号
  -- 作废簇
  voided_at   TEXT,                            -- 作废时间（v0.9.39），为空表示未作废
  void_reason TEXT,                            -- 作废原因/去向
  void_from   TEXT,                            -- 作废前状态，反作废按它恢复
  note        TEXT,
  -- 审计字段统一放末尾
  created_at  TEXT,
  updated_at  TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS job_lines (
  id                 INTEGER PRIMARY KEY AUTOINCREMENT,
  order_no           TEXT NOT NULL,
  seq                INTEGER NOT NULL,
  -- 品名、计量
  item               TEXT,
  spec               TEXT,
  measure            TEXT,
  unit               TEXT,                      -- 实物单位（张/块）
  qty                INTEGER NOT NULL DEFAULT 0,
  piece_unit         TEXT,
  bill_unit          TEXT,                      -- 计价单位（㎡/米/厘米/张）；unit 列存实物单位（张/块）
  -- 尺寸簇：厘米是唯一真源，米与面积由厘米换算
  len_cm             REAL NOT NULL DEFAULT 0,   -- 长边 cm（面积/长度算法的计价依据）
  wid_cm             REAL NOT NULL DEFAULT 0,   -- 短边 cm（数量算法为 0）
  len_m              REAL NOT NULL DEFAULT 0,   -- 长边 米（由 len_cm 换算，备用）
  wid_m              REAL NOT NULL DEFAULT 0,   -- 短边 米（由 wid_cm 换算，备用）
  area_m2            REAL NOT NULL DEFAULT 0,   -- 单件面积 ㎡（len_m × wid_m，备用；缺一边为 0）
  -- 金额簇
  price              REAL NOT NULL DEFAULT 0,
  min_price          REAL NOT NULL DEFAULT 0,   -- 最低单价：单价低于它时按它算（v0.9.33）
  min_charge         REAL NOT NULL DEFAULT 0,
  cost_amount        REAL NOT NULL DEFAULT 0,
  faces              INTEGER NOT NULL DEFAULT 2,
  -- 计价来源与说明
  pricing_plan_code  TEXT,
  price_source       TEXT,
  pricing_note       TEXT,
  -- 覆盖簇（人工改写后的值）
  amount_override    REAL,
  qty_text_override  TEXT,
  calc_qty_override  TEXT,
  tier_text_override TEXT,
  sheet_text_override TEXT,
  requirement        TEXT,                      -- 制作要求（缝筒、折页、出血…）
  line_note          TEXT,                      -- 明细行备注
  preset_json        TEXT,
  FOREIGN KEY(order_no) REFERENCES job_orders(no) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS receivables (
  no           TEXT PRIMARY KEY,
  date         TEXT,
  partner      TEXT,
  direction    TEXT NOT NULL DEFAULT '应收',
  amount       REAL NOT NULL DEFAULT 0,
  balance      REAL NOT NULL DEFAULT 0,
  due          TEXT,
  status       TEXT NOT NULL DEFAULT '正常',
  remind_count INTEGER NOT NULL DEFAULT 0,
  last_note    TEXT
);

CREATE TABLE IF NOT EXISTS payment_records (
  id       INTEGER PRIMARY KEY AUTOINCREMENT,
  order_no TEXT NOT NULL,
  amount   REAL NOT NULL,
  method   TEXT,
  at       TEXT NOT NULL,
  note     TEXT
);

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

CREATE INDEX IF NOT EXISTS ix_job_lines_order ON job_lines(order_no);
CREATE INDEX IF NOT EXISTS ix_receivables_balance ON receivables(balance);
CREATE INDEX IF NOT EXISTS ix_payment_order ON payment_records(order_no);
CREATE INDEX IF NOT EXISTS ix_dictionary_category ON dictionary_entries(category, sort);
CREATE INDEX IF NOT EXISTS ix_customer_contacts_customer ON customer_contacts(customer_name);
";

        public static void Initialize()
        {
            Directory.CreateDirectory(DataDir);
            SettingsDb.Initialize();
            using var conn = Open();
            Exec(conn, Schema);
            Exec(conn, BusinessSchema);
            EnsureCustomerColumns();
            EnsureJobLineColumns();
            EnsureJobOrderColumns();
            EnsureQuoteLineColumns();
            EnsureQuoteColumns();
            EnsureOutsourceLines();
            EnsureAgreementColumns();
            BackfillPrimaryContacts();
        }

        /// <summary>旧库补协议价有效期（v0.9.70）：空值＝不限，与原来「永久有效」的行为一致。</summary>
        private static void EnsureAgreementColumns()
        {
            try
            {
                using var conn = Open();
                var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "PRAGMA table_info(price_agreements)";
                    using var r = cmd.ExecuteReader();
                    while (r.Read()) columns.Add(r.GetString(1));
                }

                if (!columns.Contains("valid_from"))
                    Exec(conn, "ALTER TABLE price_agreements ADD COLUMN valid_from TEXT");
                if (!columns.Contains("valid_until"))
                    Exec(conn, "ALTER TABLE price_agreements ADD COLUMN valid_until TEXT");
            }
            catch (Exception ex)
            {
                StorageAlert.Report("补协议价有效期列", ex);
            }
        }

        /// <summary>旧库补明细可追溯字段：实物单位、计价方案码、价格来源、预设快照。</summary>
        private static void EnsureJobLineColumns()
        {
            try
            {
                using var conn = Open();
                var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "PRAGMA table_info(job_lines)";
                    using var r = cmd.ExecuteReader();
                    while (r.Read()) columns.Add(r.GetString(1));
                }

                if (!columns.Contains("piece_unit"))
                    Exec(conn, "ALTER TABLE job_lines ADD COLUMN piece_unit TEXT");
                if (!columns.Contains("pricing_plan_code"))
                    Exec(conn, "ALTER TABLE job_lines ADD COLUMN pricing_plan_code TEXT");
                if (!columns.Contains("price_source"))
                    Exec(conn, "ALTER TABLE job_lines ADD COLUMN price_source TEXT");
                if (!columns.Contains("preset_json"))
                    Exec(conn, "ALTER TABLE job_lines ADD COLUMN preset_json TEXT");
                if (!columns.Contains("len_cm"))
                    Exec(conn, "ALTER TABLE job_lines ADD COLUMN len_cm REAL NOT NULL DEFAULT 0");
                if (!columns.Contains("wid_cm"))
                    Exec(conn, "ALTER TABLE job_lines ADD COLUMN wid_cm REAL NOT NULL DEFAULT 0");
                // v0.9.43：米与面积由厘米换算后一并落库，老库补列时顺手把已有尺寸回填一次
                bool sizeAdded = false;
                if (!columns.Contains("len_m"))
                {
                    Exec(conn, "ALTER TABLE job_lines ADD COLUMN len_m REAL NOT NULL DEFAULT 0");
                    sizeAdded = true;
                }
                if (!columns.Contains("wid_m"))
                {
                    Exec(conn, "ALTER TABLE job_lines ADD COLUMN wid_m REAL NOT NULL DEFAULT 0");
                    sizeAdded = true;
                }
                if (!columns.Contains("area_m2"))
                {
                    Exec(conn, "ALTER TABLE job_lines ADD COLUMN area_m2 REAL NOT NULL DEFAULT 0");
                    sizeAdded = true;
                }
                if (sizeAdded) BackfillLineSize(conn, "job_lines");
                if (!columns.Contains("min_price"))
                    Exec(conn, "ALTER TABLE job_lines ADD COLUMN min_price REAL NOT NULL DEFAULT 0");
                if (!columns.Contains("requirement"))
                    Exec(conn, "ALTER TABLE job_lines ADD COLUMN requirement TEXT");
                if (!columns.Contains("line_note"))
                    Exec(conn, "ALTER TABLE job_lines ADD COLUMN line_note TEXT");
                if (!columns.Contains("bill_unit"))
                {
                    // v0.9.41：新库建表就带这列，这里只处理老库。加完立刻翻一次语义，只翻这一次。
                    Exec(conn, "ALTER TABLE job_lines ADD COLUMN bill_unit TEXT");
                    MigrateLineUnitSemantics(conn, "job_lines");
                }
            }
            catch (Exception ex)
            {
                StorageAlert.Report("补齐明细可追溯字段", ex);
            }
        }

        /// <summary>
        /// v0.9.43 补 len_m / wid_m / area_m2 后回填一次：老行只有厘米，
        /// 按厘米换算成米与单件面积。已经是 0 的（数量型明细）保持 0。
        /// </summary>
        private static void BackfillLineSize(SqliteConnection conn, string table)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"UPDATE " + table + @"
                                SET len_m = round(len_cm / 100.0, 3),
                                    wid_m = round(wid_cm / 100.0, 3),
                                    area_m2 = CASE WHEN len_cm > 0 AND wid_cm > 0
                                                   THEN round(len_cm * wid_cm / 10000.0, 4) ELSE 0 END
                                WHERE ifnull(len_m, 0) = 0 AND ifnull(wid_m, 0) = 0 AND ifnull(area_m2, 0) = 0";
            cmd.ExecuteNonQuery();
        }

        /// <summary>旧库补工单头字段：加急标记（不再计费）、来源报价单号。</summary>
        private static void EnsureJobOrderColumns()
        {
            try
            {
                using var conn = Open();
                var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "PRAGMA table_info(job_orders)";
                    using var r = cmd.ExecuteReader();
                    while (r.Read()) columns.Add(r.GetString(1));
                }

                if (!columns.Contains("is_rush"))
                    Exec(conn, "ALTER TABLE job_orders ADD COLUMN is_rush INTEGER NOT NULL DEFAULT 0");
                if (!columns.Contains("quote_no"))
                    Exec(conn, "ALTER TABLE job_orders ADD COLUMN quote_no TEXT");
                // 作废四件套（v0.9.39）：只追加在末尾，读取映射也按追加顺序对，别再插到中间
                if (!columns.Contains("voided_at"))
                    Exec(conn, "ALTER TABLE job_orders ADD COLUMN voided_at TEXT");
                if (!columns.Contains("void_reason"))
                    Exec(conn, "ALTER TABLE job_orders ADD COLUMN void_reason TEXT");
                if (!columns.Contains("void_from"))
                    Exec(conn, "ALTER TABLE job_orders ADD COLUMN void_from TEXT");
                if (!columns.Contains("reissue_of"))
                    Exec(conn, "ALTER TABLE job_orders ADD COLUMN reissue_of TEXT");
                // 结转时间（v0.9.44）：老库补两列，历史完成单留空＝「更早」，看板默认折叠
                if (!columns.Contains("done_at"))
                    Exec(conn, "ALTER TABLE job_orders ADD COLUMN done_at TEXT");
                if (!columns.Contains("notified_at"))
                    Exec(conn, "ALTER TABLE job_orders ADD COLUMN notified_at TEXT");
                // 老数据补结单时间：历史「已完成」单没有 done_at，用最后一次更新时间兜底，
                // 否则迁移后看板「已完成」泳道会一夜之间全空（全被当成更早折叠）。
                if (!columns.Contains("done_at"))
                {
                    Exec(conn, "UPDATE job_orders SET done_at = updated_at " +
                               "WHERE ifnull(done_at, '') = '' AND status = '已完成' AND ifnull(updated_at, '') <> ''");
                }
            }
            catch (Exception ex)
            {
                StorageAlert.Report("补齐工单头字段", ex);
            }
        }

        /// <summary>旧库补报价明细字段：长边/短边/最低单价，保证报价转工单时尺寸不丢。</summary>
        private static void EnsureQuoteLineColumns()
        {
            try
            {
                using var conn = Open();
                var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "PRAGMA table_info(quote_lines)";
                    using var r = cmd.ExecuteReader();
                    while (r.Read()) columns.Add(r.GetString(1));
                }

                if (!columns.Contains("len_cm"))
                    Exec(conn, "ALTER TABLE quote_lines ADD COLUMN len_cm REAL NOT NULL DEFAULT 0");
                if (!columns.Contains("wid_cm"))
                    Exec(conn, "ALTER TABLE quote_lines ADD COLUMN wid_cm REAL NOT NULL DEFAULT 0");
                // v0.9.43：报价明细与工单明细同一套尺寸口径，米与面积由厘米换算落库
                bool sizeAdded = false;
                if (!columns.Contains("len_m"))
                {
                    Exec(conn, "ALTER TABLE quote_lines ADD COLUMN len_m REAL NOT NULL DEFAULT 0");
                    sizeAdded = true;
                }
                if (!columns.Contains("wid_m"))
                {
                    Exec(conn, "ALTER TABLE quote_lines ADD COLUMN wid_m REAL NOT NULL DEFAULT 0");
                    sizeAdded = true;
                }
                if (!columns.Contains("area_m2"))
                {
                    Exec(conn, "ALTER TABLE quote_lines ADD COLUMN area_m2 REAL NOT NULL DEFAULT 0");
                    sizeAdded = true;
                }
                if (sizeAdded) BackfillLineSize(conn, "quote_lines");
                if (!columns.Contains("min_price"))
                    Exec(conn, "ALTER TABLE quote_lines ADD COLUMN min_price REAL NOT NULL DEFAULT 0");
                // 报价明细也要存全套快照，否则转工单只能抄到价和尺寸，实物单位、方案码、制作要求会丢
                if (!columns.Contains("piece_unit"))
                    Exec(conn, "ALTER TABLE quote_lines ADD COLUMN piece_unit TEXT");
                if (!columns.Contains("pricing_plan_code"))
                    Exec(conn, "ALTER TABLE quote_lines ADD COLUMN pricing_plan_code TEXT");
                if (!columns.Contains("price_source"))
                    Exec(conn, "ALTER TABLE quote_lines ADD COLUMN price_source TEXT");
                if (!columns.Contains("preset_json"))
                    Exec(conn, "ALTER TABLE quote_lines ADD COLUMN preset_json TEXT");
                if (!columns.Contains("requirement"))
                    Exec(conn, "ALTER TABLE quote_lines ADD COLUMN requirement TEXT");
                if (!columns.Contains("line_note"))
                    Exec(conn, "ALTER TABLE quote_lines ADD COLUMN line_note TEXT");
                if (!columns.Contains("bill_unit"))
                {
                    Exec(conn, "ALTER TABLE quote_lines ADD COLUMN bill_unit TEXT");
                    MigrateLineUnitSemantics(conn, "quote_lines");
                }
            }
            catch (Exception ex)
            {
                StorageAlert.Report("补齐报价明细字段", ex);
            }
        }

        /// <summary>
        /// v0.9.41 单位语义翻转：老库里 unit 存的是计价单位（㎡/米/张），piece_unit 才是实物单位。
        /// 先把旧 unit 挪进 bill_unit，再把 unit 换成实物单位。只在加列那一次执行，之后不再动用户改过的值。
        /// </summary>
        private static void MigrateLineUnitSemantics(SqliteConnection conn, string table)
        {
            using var tx = conn.BeginTransaction();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE " + table
                    + " SET bill_unit = unit WHERE bill_unit IS NULL OR trim(ifnull(bill_unit,'')) = ''";
                cmd.ExecuteNonQuery();
            }
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE " + table + @" SET unit = CASE
                        WHEN trim(ifnull(piece_unit,'')) <> '' THEN trim(piece_unit)
                        WHEN ifnull(measure,'') LIKE '%面积%' THEN '张'
                        WHEN ifnull(measure,'') LIKE '%长边%' THEN '字'
                        WHEN ifnull(measure,'') LIKE '%长度%' THEN '条'
                        ELSE unit END";
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }

        /// <summary>旧库补报价单据头字段：门店 / 取件 / 结算 / 期望交期 / 加急标记。转工单时按它带过去。</summary>
        private static void EnsureQuoteColumns()
        {
            try
            {
                using var conn = Open();
                var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "PRAGMA table_info(quotes)";
                    using var r = cmd.ExecuteReader();
                    while (r.Read()) columns.Add(r.GetString(1));
                }

                if (!columns.Contains("store"))
                    Exec(conn, "ALTER TABLE quotes ADD COLUMN store TEXT");
                if (!columns.Contains("pickup"))
                    Exec(conn, "ALTER TABLE quotes ADD COLUMN pickup TEXT");
                if (!columns.Contains("settlement"))
                    Exec(conn, "ALTER TABLE quotes ADD COLUMN settlement TEXT");
                if (!columns.Contains("delivery"))
                    Exec(conn, "ALTER TABLE quotes ADD COLUMN delivery TEXT");
                if (!columns.Contains("is_rush"))
                    Exec(conn, "ALTER TABLE quotes ADD COLUMN is_rush INTEGER NOT NULL DEFAULT 0");
            }
            catch (Exception ex)
            {
                StorageAlert.Report("补齐报价单据头字段", ex);
            }
        }

        /// <summary>旧客户只有主档联系人与电话；联系人表首次启用时，为尚无联系人的客户补一条主联系人。</summary>
        public static int BackfillPrimaryContacts()
        {
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                using (var normalize = conn.CreateCommand())
                {
                    normalize.Transaction = tx;
                    normalize.CommandText = "UPDATE customer_contacts SET role='负责人' WHERE is_primary=1 AND role='主联系人'";
                    normalize.ExecuteNonQuery();
                }
                int inserted = 0;
                var customers = new List<(string Name, string Contact, string Phone, string Created)>();
                using (var read = conn.CreateCommand())
                {
                    read.Transaction = tx;
                    read.CommandText = @"SELECT name, COALESCE(contact,''), COALESCE(phone,''), COALESCE(created_at,'')
                                         FROM customers
                                         WHERE TRIM(COALESCE(contact,'')) <> '' OR TRIM(COALESCE(phone,'')) <> ''";
                    using var r = read.ExecuteReader();
                    while (r.Read())
                        customers.Add((Text(r, 0), Text(r, 1), Text(r, 2), Text(r, 3)));
                }

                foreach (var c in customers)
                {
                    using var probe = conn.CreateCommand();
                    probe.Transaction = tx;
                    probe.CommandText = "SELECT COUNT(*) FROM customer_contacts WHERE customer_name=$customer";
                    probe.Parameters.AddWithValue("$customer", c.Name);
                    if (Convert.ToInt64(probe.ExecuteScalar() ?? 0L, CultureInfo.InvariantCulture) > 0) continue;

                    using var insert = conn.CreateCommand();
                    insert.Transaction = tx;
                    insert.CommandText = @"INSERT INTO customer_contacts
                                        (customer_name, name, role, phone, email, is_primary, note, created_at)
                                        VALUES($customer, $name, '负责人', $phone, '', 1, '由客户主档联系人自动带入', $created)";
                    string displayName = string.IsNullOrWhiteSpace(c.Contact) ? "联系人" : c.Contact.Trim();
                    string created = string.IsNullOrWhiteSpace(c.Created)
                        ? DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") : c.Created;
                    insert.Parameters.AddWithValue("$customer", c.Name);
                    insert.Parameters.AddWithValue("$name", displayName);
                    insert.Parameters.AddWithValue("$phone", c.Phone.Trim());
                    insert.Parameters.AddWithValue("$created", created);
                    inserted += insert.ExecuteNonQuery();
                }
                tx.Commit();
                return inserted;
            }
            catch (Exception ex)
            {
                StorageAlert.Report("迁移客户主档联系人", ex);
                return 0;
            }
        }

        /// <summary>旧库补客户字段；旧 tier 值先原样保留并标为人工覆盖，避免直接丢弃历史标注。</summary>
        private static void EnsureCustomerColumns()
        {
            try
            {
                using var conn = Open();
                var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "PRAGMA table_info(customers)";
                    using var r = cmd.ExecuteReader();
                    while (r.Read()) columns.Add(r.GetString(1));
                }

                bool manualAdded = false;
                if (!columns.Contains("manual_tier"))
                {
                    Exec(conn, "ALTER TABLE customers ADD COLUMN manual_tier INTEGER NOT NULL DEFAULT 0");
                    manualAdded = true;
                }
                if (!columns.Contains("last_order_at"))
                    Exec(conn, "ALTER TABLE customers ADD COLUMN last_order_at TEXT");
                if (!columns.Contains("enabled"))
                    Exec(conn, "ALTER TABLE customers ADD COLUMN enabled INTEGER NOT NULL DEFAULT 1");
                if (!columns.Contains("group_name"))
                    Exec(conn, "ALTER TABLE customers ADD COLUMN group_name TEXT");

                if (manualAdded)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = @"UPDATE customers SET manual_tier = 1
                                        WHERE tier IS NOT NULL AND trim(tier) <> ''";
                    cmd.ExecuteNonQuery();
                }
            }
            catch (Exception ex)
            {
                StorageAlert.Report("补齐客户字段", ex);
            }
        }

        public static bool HasBusinessData()
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT (SELECT COUNT(*) FROM job_orders)
                                      + (SELECT COUNT(*) FROM customers)
                                      + (SELECT COUNT(*) FROM quotes)
                                      + (SELECT COUNT(*) FROM stock_items)
                                      + (SELECT COUNT(*) FROM purchase_orders)
                                      + (SELECT COUNT(*) FROM outsources)
                                      + (SELECT COUNT(*) FROM receivables)";
            return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
        }

        public static List<string> OrderNumbers()
        {
            var list = new List<string>();
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT no FROM job_orders ORDER BY seq DESC";
                using var r = cmd.ExecuteReader();
                while (r.Read()) list.Add(r.GetString(0));
            }
            catch (Exception ex)
            {
                StorageAlert.Report("读取单据号", ex);
            }
            return list;
        }

        /// <summary>启动时读回 1a 范围的四类数据；空库返回空集合，不自动补种子。</summary>
        public static void LoadAll(ObservableCollection<JobOrder> orders,
            ObservableCollection<Customer> customers,
            ObservableCollection<LedgerItem> receivables)
        {
            orders.Clear();
            customers.Clear();
            receivables.Clear();

            using var conn = Open();

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"SELECT id, name, contact, phone, settlement, tier, manual_tier, spend, stored,
                                           last_order, last_order_at, created_at, enabled, group_name
                                    FROM customers ORDER BY name";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    customers.Add(new Customer
                    {
                        Id = r.IsDBNull(0) ? 0 : Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture),
                        Name = Text(r, 1),
                        Contact = Text(r, 2),
                        Phone = Text(r, 3),
                        Settlement = Text(r, 4),
                        Tier = Text(r, 5),
                        ManualTier = Int(r, 6) != 0,
                        Spend = Money(r, 7),
                        Stored = Money(r, 8),
                        LastOrder = NormalizeCustomerDate(Text(r, 10), Text(r, 9)),
                        CreatedAt = ParseCustomerDate(Text(r, 11)),
                        Enabled = Int(r, 12) != 0,
                        GroupName = Text(r, 13)
                    });
                }
            }

            var byNo = new Dictionary<string, JobOrder>(StringComparer.OrdinalIgnoreCase);
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"SELECT no, customer, contact, phone, item, spec, qty, unit, amount, paid,
                                           status, delivery, owner, store, pickup, settlement, note,
                                           created_at, discount, rush_fee, is_rush, quote_no,
                                           voided_at, void_reason, void_from, reissue_of, done_at, notified_at
                                    FROM job_orders ORDER BY seq DESC";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var o = new JobOrder
                    {
                        No = Text(r, 0),
                        Customer = Text(r, 1),
                        Contact = Text(r, 2),
                        Phone = Text(r, 3),
                        Item = Text(r, 4),
                        Spec = Text(r, 5),
                        Qty = Int(r, 6),
                        Unit = Text(r, 7),
                        Amount = Money(r, 8),
                        Paid = Money(r, 9),
                        Status = Text(r, 10),
                        Delivery = Text(r, 11),
                        Owner = Text(r, 12),
                        Store = Text(r, 13),
                        Pickup = Text(r, 14),
                        Settlement = Text(r, 15),
                        Note = Text(r, 16),
                        CreatedAt = Text(r, 17),
                        Discount = Money(r, 18),
                        RushFee = Money(r, 19),
                        IsRush = Int(r, 20) != 0,
                        QuoteNo = Text(r, 21),
                        VoidedAt = NullText(r, 22),
                        VoidReason = NullText(r, 23),
                        VoidFrom = NullText(r, 24),
                        ReissueOf = NullText(r, 25),
                        DoneAt = NullText(r, 26),
                        NotifiedAt = NullText(r, 27)
                    };
                    orders.Add(o);
                    byNo[o.No] = o;
                }
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"SELECT order_no, item, spec, measure, unit, qty, price, faces, min_charge,
                                           amount_override, qty_text_override, calc_qty_override,
                                           tier_text_override, sheet_text_override, pricing_note, cost_amount,
                                           piece_unit, pricing_plan_code, price_source, preset_json,
                                           len_cm, wid_cm, min_price, requirement, line_note, bill_unit,
                                           id
                                    FROM job_lines ORDER BY order_no, seq";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var o = byNo.TryGetValue(Text(r, 0), out var hit) ? hit : null;
                    if (o == null) continue;
                    o.Lines.Add(new JobLine
                    {
                        Item = Text(r, 1),
                        Spec = Text(r, 2),
                        Measure = Text(r, 3),
                        Unit = Text(r, 4),
                        Qty = Int(r, 5),
                        Price = Money(r, 6),
                        Faces = Int(r, 7),
                        MinCharge = Money(r, 8),
                        AmountOverride = NullableMoney(r, 9),
                        QtyTextOverride = NullText(r, 10),
                        CalcQtyTextOverride = NullText(r, 11),
                        TierTextOverride = NullText(r, 12),
                        SheetTextOverride = NullText(r, 13),
                        PricingNote = NullText(r, 14),
                        CostAmount = Money(r, 15),
                        PieceUnit = NullText(r, 16),
                        PricingPlanCode = NullText(r, 17),
                        PriceSource = NullText(r, 18),
                        PresetJson = NullText(r, 19),
                        LenCm = Money(r, 20),
                        WidCm = Money(r, 21),
                        MinPrice = Money(r, 22),
                        Requirement = NullText(r, 23),
                        LineNote = NullText(r, 24),
                        BillUnit = NullText(r, 25),
                        Id = r.IsDBNull(26) ? 0L : r.GetInt64(26)
                    });
                }
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"SELECT date, no, partner, direction, amount, balance, due, status,
                                           remind_count, last_note
                                    FROM receivables WHERE direction='应收' ORDER BY date, no";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    receivables.Add(new LedgerItem
                    {
                        Date = Text(r, 0),
                        No = Text(r, 1),
                        Partner = Text(r, 2),
                        Direction = Text(r, 3),
                        Amount = Money(r, 4),
                        Balance = Money(r, 5),
                        Due = Text(r, 6),
                        Status = Text(r, 7),
                        RemindCount = Int(r, 8),
                        LastNote = Text(r, 9)
                    });
                }
            }

            CustomerTier.RefreshAll(customers);
        }

        /// <summary>演示模式首次启用：把当前内存种子一次性写进空库，不重复叠加。</summary>
        public static void SaveSeed(IEnumerable<JobOrder> orders, IEnumerable<Customer> customers,
            IEnumerable<LedgerItem> receivables, IEnumerable<Quote> quotes, IEnumerable<StockItem> stock,
            IEnumerable<PurchaseOrder> purchases, IEnumerable<OutsourceOrder> outsources,
            IEnumerable<LedgerItem> payables)
        {
            if (HasBusinessData()) return;

            using var conn = Open();
            using var tx = conn.BeginTransaction();
            foreach (var c in customers) InsertCustomerCore(conn, tx, c);
            foreach (var o in orders)
            {
                SaveOrderCore(conn, tx, o, true);
                UpsertReceivableCore(conn, tx, o);
            }
            foreach (var row in receivables) UpsertReceivableCore(conn, tx, row);
            foreach (var q in quotes) SaveQuoteCore(conn, tx, q);
            foreach (var s in stock) UpsertStockCore(conn, tx, s);
            foreach (var p in purchases) UpsertPurchaseCore(conn, tx, p);
            foreach (var x in outsources) UpsertOutsourceCore(conn, tx, x);
            foreach (var row in payables) UpsertReceivableCore(conn, tx, row);
            tx.Commit();
        }

        public static void SaveOrder(JobOrder order)
        {
            if (order == null || string.IsNullOrWhiteSpace(order.No)) return;
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                SaveOrderCore(conn, tx, order, true);
                UpsertReceivableCore(conn, tx, order);
                tx.Commit();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("保存工单 " + order.No, ex);
                throw new InvalidOperationException("工单保存到数据库失败：" + ex.Message, ex);
            }
        }

        /// <summary>只回写头（状态、已收），不动明细，供看板推进 / 收银 / 财务收款调用。</summary>
        public static void UpdateOrderHeader(JobOrder order)
        {
            if (order == null || string.IsNullOrWhiteSpace(order.No)) return;
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                SaveOrderCore(conn, tx, order, false);
                tx.Commit();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("更新工单 " + order.No, ex);
                throw new InvalidOperationException("工单状态保存到数据库失败：" + ex.Message, ex);
            }
        }

        public static void InsertCustomer(Customer customer)
        {
            if (customer == null || string.IsNullOrWhiteSpace(customer.Name)) return;
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                InsertCustomerCore(conn, tx, customer);
                tx.Commit();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("新增客户 " + customer.Name, ex);
                throw new InvalidOperationException("客户保存到数据库失败：" + ex.Message, ex);
            }
        }

        public static bool UpdateCustomer(Customer customer, string oldName = null)
        {
            if (customer == null || string.IsNullOrWhiteSpace(customer.Name)) return false;
            string previous = string.IsNullOrWhiteSpace(oldName) ? customer.Name : oldName.Trim();
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = @"UPDATE customers SET name=$newname, contact=$contact, phone=$phone,
                                               settlement=$settlement, group_name=$group,
                                               tier=$tier, manual_tier=$manual,
                                               spend=$spend, stored=$stored, last_order=$last, last_order_at=$last,
                                               created_at=$created, enabled=$enabled
                                        WHERE name=$old";
                    BindCustomer(cmd, customer);
                    cmd.Parameters.AddWithValue("$newname", customer.Name.Trim());
                    cmd.Parameters.AddWithValue("$old", previous);
                    cmd.Parameters.AddWithValue("$manual", customer.ManualTier ? 1 : 0);
                    cmd.Parameters.AddWithValue("$created", (customer.CreatedAt ?? DateTime.Now).ToString("yyyy-MM-dd HH:mm:ss"));
                    cmd.Parameters.AddWithValue("$enabled", customer.Enabled ? 1 : 0);
                    cmd.ExecuteNonQuery();
                }

                if (!string.Equals(previous, customer.Name.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    foreach (string table in new[] { "job_orders", "quotes" })
                    {
                        using var rename = conn.CreateCommand();
                        rename.Transaction = tx;
                        rename.CommandText = $"UPDATE {table} SET customer=$newname WHERE customer=$old";
                        rename.Parameters.AddWithValue("$newname", customer.Name.Trim());
                        rename.Parameters.AddWithValue("$old", previous);
                        rename.ExecuteNonQuery();
                    }
                    using (var rename = conn.CreateCommand())
                    {
                        rename.Transaction = tx;
                        rename.CommandText = @"UPDATE receivables SET partner=$newname
                                               WHERE partner=$old AND direction='应收'";
                        rename.Parameters.AddWithValue("$newname", customer.Name.Trim());
                        rename.Parameters.AddWithValue("$old", previous);
                        rename.ExecuteNonQuery();
                    }
                    using (var rename = conn.CreateCommand())
                    {
                        rename.Transaction = tx;
                        rename.CommandText = @"UPDATE customer_contacts SET customer_name=$newname
                                               WHERE customer_name=$old";
                        rename.Parameters.AddWithValue("$newname", customer.Name.Trim());
                        rename.Parameters.AddWithValue("$old", previous);
                        rename.ExecuteNonQuery();
                    }
                    // v0.9.69：客户改名要带上它的专属价，否则 price_agreements 里留着一批找不到主人的行 ——
                    // 客户页按现存客户名过滤，界面看不到也删不掉；开单按客户名取价，协议价静默失效。
                    using (var rename = conn.CreateCommand())
                    {
                        rename.Transaction = tx;
                        rename.CommandText = @"UPDATE price_agreements SET owner=$newname, updated_at=$now
                                               WHERE owner_type='客户' AND owner=$old";
                        rename.Parameters.AddWithValue("$newname", customer.Name.Trim());
                        rename.Parameters.AddWithValue("$old", previous);
                        rename.Parameters.AddWithValue("$now", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                        rename.ExecuteNonQuery();
                    }
                }
                tx.Commit();
                return true;
            }
            catch (Exception ex)
            {
                StorageAlert.Report("更新客户 " + customer.Name, ex);
                return false;
            }
        }

        /// <summary>客户档案直连读取；页面和联系簿都以此为准，不再依赖内存缓存。</summary>
        public static List<Customer> LoadCustomers()
        {
            var list = new List<Customer>();
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"SELECT id, name, contact, phone, settlement, tier, manual_tier, spend, stored,
                                           last_order, last_order_at, created_at, enabled, group_name
                                    FROM customers ORDER BY name";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    list.Add(new Customer
                    {
                        Id = r.IsDBNull(0) ? 0 : Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture),
                        Name = Text(r, 1),
                        Contact = Text(r, 2),
                        Phone = Text(r, 3),
                        Settlement = Text(r, 4),
                        Tier = Text(r, 5),
                        ManualTier = Int(r, 6) != 0,
                        Spend = Money(r, 7),
                        Stored = Money(r, 8),
                        LastOrder = NormalizeCustomerDate(Text(r, 10), Text(r, 9)),
                        CreatedAt = ParseCustomerDate(Text(r, 11)),
                        Enabled = Int(r, 12) != 0,
                        GroupName = Text(r, 13)
                    });
                }
            }
            catch (Exception ex)
            {
                StorageAlert.Report("读取客户档案", ex);
            }
            return list;
        }

        /// <summary>按客户加载联系人；customerName 为空时返回全部。</summary>
        public static List<CustomerContact> LoadContacts(string customerName = null)
        {
            var list = new List<CustomerContact>();
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"SELECT id, customer_name, name, role, phone, email, is_primary, note, created_at
                                    FROM customer_contacts";
                if (!string.IsNullOrWhiteSpace(customerName))
                {
                    cmd.CommandText += " WHERE customer_name=$customer";
                    cmd.Parameters.AddWithValue("$customer", customerName.Trim());
                }
                cmd.CommandText += " ORDER BY customer_name, is_primary DESC, name";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    list.Add(new CustomerContact
                    {
                        Id = r.IsDBNull(0) ? 0 : Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture),
                        CustomerName = Text(r, 1),
                        Name = Text(r, 2),
                        Role = Text(r, 3),
                        Phone = Text(r, 4),
                        Email = Text(r, 5),
                        IsPrimary = Int(r, 6) != 0,
                        Note = Text(r, 7),
                        CreatedAt = ParseCustomerDate(Text(r, 8))
                    });
                }
            }
            catch (Exception ex)
            {
                StorageAlert.Report("读取客户联系人", ex);
            }
            return list;
        }

        public static bool InsertContact(CustomerContact contact)
        {
            if (contact == null || string.IsNullOrWhiteSpace(contact.CustomerName)
                || string.IsNullOrWhiteSpace(contact.Name)) return false;
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                if (contact.IsPrimary) ClearPrimaryFlag(conn, tx, contact.CustomerName, 0);
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = @"INSERT INTO customer_contacts(customer_name, name, role, phone, email, is_primary, note, created_at)
                                    VALUES($customer, $name, $role, $phone, $email, $primary, $note, $created)";
                BindContact(cmd, contact);
                cmd.Parameters.AddWithValue("$created", (contact.CreatedAt ?? DateTime.Now).ToString("yyyy-MM-dd HH:mm:ss"));
                cmd.ExecuteNonQuery();
                using var idCmd = conn.CreateCommand();
                idCmd.Transaction = tx;
                idCmd.CommandText = "SELECT last_insert_rowid()";
                contact.Id = Convert.ToInt64(idCmd.ExecuteScalar() ?? 0L, CultureInfo.InvariantCulture);
                tx.Commit();
                return true;
            }
            catch (Exception ex)
            {
                StorageAlert.Report("新增联系人 " + contact.Name, ex);
                return false;
            }
        }

        public static bool UpdateContact(CustomerContact contact)
        {
            if (contact == null || contact.Id <= 0 || string.IsNullOrWhiteSpace(contact.Name)) return false;
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                if (contact.IsPrimary) ClearPrimaryFlag(conn, tx, contact.CustomerName, contact.Id);
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = @"UPDATE customer_contacts SET customer_name=$customer, name=$name, role=$role,
                                           phone=$phone, email=$email, is_primary=$primary, note=$note
                                    WHERE id=$id";
                BindContact(cmd, contact);
                cmd.Parameters.AddWithValue("$id", contact.Id);
                bool updated = cmd.ExecuteNonQuery() > 0;
                tx.Commit();
                return updated;
            }
            catch (Exception ex)
            {
                StorageAlert.Report("修改联系人 " + contact.Name, ex);
                return false;
            }
        }

        public static bool DeleteContact(long id)
        {
            if (id <= 0) return false;
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "DELETE FROM customer_contacts WHERE id=$id";
                cmd.Parameters.AddWithValue("$id", id);
                return cmd.ExecuteNonQuery() > 0;
            }
            catch (Exception ex)
            {
                StorageAlert.Report("删除联系人 " + id, ex);
                return false;
            }
        }

        /// <summary>把某客户名下的联系人整体改挂到另一个客户名（新增客户改名时用）。</summary>
        public static int MoveContactsToCustomer(string fromName, string toName)
        {
            fromName = (fromName ?? "").Trim();
            toName = (toName ?? "").Trim();
            if (fromName.Length == 0 || toName.Length == 0
                || string.Equals(fromName, toName, StringComparison.OrdinalIgnoreCase)) return 0;
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "UPDATE customer_contacts SET customer_name=$new WHERE customer_name=$old";
                cmd.Parameters.AddWithValue("$new", toName);
                cmd.Parameters.AddWithValue("$old", fromName);
                return cmd.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("迁移联系人归属 " + fromName, ex);
                return 0;
            }
        }

        /// <summary>删除某客户名下的全部联系人；新增客户取消时清理草稿联系人。</summary>
        public static int DeleteContactsForCustomer(string customerName)
        {
            customerName = (customerName ?? "").Trim();
            if (customerName.Length == 0) return 0;
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "DELETE FROM customer_contacts WHERE customer_name=$customer";
                cmd.Parameters.AddWithValue("$customer", customerName);
                return cmd.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("清理联系人归属 " + customerName, ex);
                return 0;
            }
        }

        /// <summary>联系人表为空时补种子，已有真实数据不覆盖。</summary>
        public static void EnsureContacts(IEnumerable<CustomerContact> contacts)
        {
            if (contacts == null) return;
            try
            {
                using var conn = Open();
                using (var countCmd = conn.CreateCommand())
                {
                    countCmd.CommandText = "SELECT COUNT(*) FROM customer_contacts";
                    if (Convert.ToInt64(countCmd.ExecuteScalar() ?? 0L, CultureInfo.InvariantCulture) > 0) return;
                }
                using var tx = conn.BeginTransaction();
                foreach (var c in contacts)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = @"INSERT OR IGNORE INTO customer_contacts
                                        (customer_name, name, role, phone, email, is_primary, note, created_at)
                                        VALUES($customer, $name, $role, $phone, $email, $primary, $note, $created)";
                    BindContact(cmd, c);
                    cmd.Parameters.AddWithValue("$created", (c.CreatedAt ?? DateTime.Now).ToString("yyyy-MM-dd HH:mm:ss"));
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("补种客户联系人", ex);
            }
        }

        private static void ClearPrimaryFlag(SqliteConnection conn, SqliteTransaction tx, string customerName, long exceptId)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"UPDATE customer_contacts SET is_primary=0
                                WHERE customer_name=$customer AND is_primary=1 AND id<>$id";
            cmd.Parameters.AddWithValue("$customer", customerName.Trim());
            cmd.Parameters.AddWithValue("$id", exceptId);
            cmd.ExecuteNonQuery();
        }

        private static void BindContact(SqliteCommand cmd, CustomerContact c)
        {
            cmd.Parameters.AddWithValue("$customer", c.CustomerName.Trim());
            cmd.Parameters.AddWithValue("$name", c.Name.Trim());
            cmd.Parameters.AddWithValue("$role", N(c.Role));
            cmd.Parameters.AddWithValue("$phone", N(c.Phone));
            cmd.Parameters.AddWithValue("$email", N(c.Email));
            cmd.Parameters.AddWithValue("$primary", c.IsPrimary ? 1 : 0);
            cmd.Parameters.AddWithValue("$note", N(c.Note));
        }

        public static void UpsertReceivable(JobOrder order)
        {
            if (order == null || string.IsNullOrWhiteSpace(order.No)) return;
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                UpsertReceivableCore(conn, tx, order);
                tx.Commit();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("更新应收 " + order.No, ex);
                throw new InvalidOperationException("应收台账保存失败：" + ex.Message, ex);
            }
        }

        public static void UpdateReceivable(LedgerItem row)
        {
            if (row == null || string.IsNullOrWhiteSpace(row.No)) return;
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                UpsertReceivableCore(conn, tx, row);
                tx.Commit();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("更新应收 " + row.No, ex);
            }
        }

        /// <summary>读某张单据的收付款流水（新的在前），详情浮层用来展示往来。</summary>
        public static List<PaymentRecord> LoadPayments(string orderNo, int limit = 6)
        {
            var list = new List<PaymentRecord>();
            if (string.IsNullOrWhiteSpace(orderNo)) return list;

            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"SELECT order_no, amount, COALESCE(method,''), COALESCE(at,''), COALESCE(note,'')
                                    FROM payment_records WHERE order_no = $no
                                    ORDER BY at DESC, rowid DESC LIMIT $lim";
                cmd.Parameters.AddWithValue("$no", orderNo);
                cmd.Parameters.AddWithValue("$lim", limit);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    list.Add(new PaymentRecord
                    {
                        OrderNo = reader.GetString(0),
                        Amount = (decimal)reader.GetDouble(1),
                        Method = reader.GetString(2),
                        At = reader.GetString(3),
                        Note = reader.GetString(4)
                    });
                }
            }
            catch (Exception ex)
            {
                StorageAlert.Report("读收款流水 " + orderNo, ex);
            }

            return list;
        }

        public static void LogPayment(string orderNo, decimal amount, string method, string note)
        {
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                InsertPaymentCore(conn, tx, orderNo, amount, method, note);
                tx.Commit();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("写收款流水 " + orderNo, ex);
            }
        }

        /// <summary>收款流水写入（复用调用方事务）：转单补录定金时和工单同一个事务，账才不会漏。</summary>
        private static void InsertPaymentCore(SqliteConnection conn, SqliteTransaction tx,
            string orderNo, decimal amount, string method, string note)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO payment_records(order_no, amount, method, at, note)
                                VALUES($no, $amount, $method, $at, $note)";
            cmd.Parameters.AddWithValue("$no", orderNo ?? "");
            cmd.Parameters.AddWithValue("$amount", (double)amount);
            cmd.Parameters.AddWithValue("$method", method ?? "");
            cmd.Parameters.AddWithValue("$at", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            cmd.Parameters.AddWithValue("$note", note ?? "");
            cmd.ExecuteNonQuery();
        }

        // ───────────────────────── internal SQL ─────────────────────────

        private static SqliteConnection Open()
        {
            Directory.CreateDirectory(DataDir);
            var conn = new SqliteConnection("Data Source=" + FilePath + ";Mode=ReadWriteCreate;Cache=Shared");
            conn.Open();
            Exec(conn, "PRAGMA foreign_keys=ON; PRAGMA journal_mode=WAL; PRAGMA busy_timeout=3000;");
            return conn;
        }

        private static void Exec(SqliteConnection conn, string sql)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        private static void SaveOrderCore(SqliteConnection conn, SqliteTransaction tx,
            JobOrder order, bool withLines)
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"INSERT INTO job_orders
                    (no, customer, contact, phone, settlement, item, spec, qty, unit,
                     amount, discount, rush_fee, is_rush, paid, status, delivery, pickup, owner, store,
                     quote_no, reissue_of, voided_at, void_reason, void_from, note, created_at, done_at, notified_at, updated_at)
                    VALUES
                    ($no, $customer, $contact, $phone, $settlement, $item, $spec, $qty, $unit,
                     $amount, $discount, $rush, $is_rush, $paid, $status, $delivery, $pickup, $owner, $store,
                     $quote_no, $reissue_of, $voided, $void_reason, $void_from, $note, $created, $done_at, $notified_at, $updated)
                    ON CONFLICT(no) DO UPDATE SET
                     customer=excluded.customer, contact=excluded.contact, phone=excluded.phone,
                     item=excluded.item, spec=excluded.spec, qty=excluded.qty, unit=excluded.unit,
                     amount=excluded.amount, paid=excluded.paid, status=excluded.status,
                     delivery=excluded.delivery, owner=excluded.owner, store=excluded.store,
                     pickup=excluded.pickup, settlement=excluded.settlement, note=excluded.note,
                     created_at=excluded.created_at, discount=excluded.discount,
                     rush_fee=excluded.rush_fee, is_rush=excluded.is_rush,
                     quote_no=excluded.quote_no, voided_at=excluded.voided_at,
                     void_reason=excluded.void_reason, void_from=excluded.void_from,
                     reissue_of=excluded.reissue_of, done_at=excluded.done_at,
                     notified_at=excluded.notified_at, updated_at=excluded.updated_at";
                cmd.Parameters.AddWithValue("$no", order.No);
                cmd.Parameters.AddWithValue("$customer", N(order.Customer));
                cmd.Parameters.AddWithValue("$contact", N(order.Contact));
                cmd.Parameters.AddWithValue("$phone", N(order.Phone));
                cmd.Parameters.AddWithValue("$item", N(order.Item));
                cmd.Parameters.AddWithValue("$spec", N(order.Spec));
                cmd.Parameters.AddWithValue("$qty", order.Qty);
                cmd.Parameters.AddWithValue("$unit", N(order.Unit));
                cmd.Parameters.AddWithValue("$amount", (double)order.Amount);
                cmd.Parameters.AddWithValue("$paid", (double)order.Paid);
                cmd.Parameters.AddWithValue("$status", N(order.Status));
                cmd.Parameters.AddWithValue("$delivery", N(Services.OrderText.EnsureAbsolute(order.Delivery)));
                cmd.Parameters.AddWithValue("$owner", N(order.Owner));
                cmd.Parameters.AddWithValue("$store", N(order.Store));
                cmd.Parameters.AddWithValue("$pickup", N(order.Pickup));
                cmd.Parameters.AddWithValue("$settlement", N(order.Settlement));
                cmd.Parameters.AddWithValue("$note", N(order.Note));
                cmd.Parameters.AddWithValue("$created", N(Services.OrderText.EnsureAbsolute(order.CreatedAt)));
                cmd.Parameters.AddWithValue("$discount", (double)order.Discount);
                cmd.Parameters.AddWithValue("$rush", (double)order.RushFee);
                cmd.Parameters.AddWithValue("$is_rush", order.IsRush ? 1 : 0);
                cmd.Parameters.AddWithValue("$quote_no", N(order.QuoteNo));
                cmd.Parameters.AddWithValue("$voided", N(order.VoidedAt));
                cmd.Parameters.AddWithValue("$void_reason", N(order.VoidReason));
                cmd.Parameters.AddWithValue("$void_from", N(order.VoidFrom));
                cmd.Parameters.AddWithValue("$reissue_of", N(order.ReissueOf));
                cmd.Parameters.AddWithValue("$done_at", N(order.DoneAt));
                cmd.Parameters.AddWithValue("$notified_at", N(order.NotifiedAt));
                cmd.Parameters.AddWithValue("$updated", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                cmd.ExecuteNonQuery();
            }

            if (!withLines) return;

            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM job_lines WHERE order_no=$no";
                cmd.Parameters.AddWithValue("$no", order.No);
                cmd.ExecuteNonQuery();
            }

            if (order.Lines == null) return;
            for (int i = 0; i < order.Lines.Count; i++)
            {
                var l = order.Lines[i];
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = @"INSERT INTO job_lines
                    (order_no, seq, item, spec, measure, unit, qty, piece_unit, bill_unit,
                     len_cm, wid_cm, len_m, wid_m, area_m2,
                     price, min_price, min_charge, cost_amount, faces,
                     pricing_plan_code, price_source, pricing_note,
                     amount_override, qty_text_override, calc_qty_override, tier_text_override,
                     sheet_text_override, requirement, line_note, preset_json)
                    VALUES
                    ($no, $seq, $item, $spec, $measure, $unit, $qty, $piece, $bill,
                     $len, $wid, $lenm, $widm, $area,
                     $price, $minprice, $min, $cost, $faces,
                     $plan, $source, $note,
                     $amount_override, $qty_text, $calc_text, $tier_text,
                     $sheet_text, $requirement, $linenote, $preset)";
                cmd.Parameters.AddWithValue("$no", order.No);
                cmd.Parameters.AddWithValue("$seq", i);
                cmd.Parameters.AddWithValue("$item", N(l.Item));
                cmd.Parameters.AddWithValue("$spec", N(l.Spec));
                cmd.Parameters.AddWithValue("$measure", N(l.Measure));
                cmd.Parameters.AddWithValue("$unit", N(l.Unit));
                cmd.Parameters.AddWithValue("$qty", l.Qty);
                cmd.Parameters.AddWithValue("$price", (double)l.Price);
                cmd.Parameters.AddWithValue("$faces", l.Faces);
                cmd.Parameters.AddWithValue("$min", (double)l.MinCharge);
                cmd.Parameters.AddWithValue("$amount_override",
                    l.AmountOverride.HasValue ? (object)(double)l.AmountOverride.Value : DBNull.Value);
                cmd.Parameters.AddWithValue("$qty_text", N(l.QtyTextOverride));
                cmd.Parameters.AddWithValue("$calc_text", N(l.CalcQtyTextOverride));
                cmd.Parameters.AddWithValue("$tier_text", N(l.TierTextOverride));
                cmd.Parameters.AddWithValue("$sheet_text", N(l.SheetTextOverride));
                cmd.Parameters.AddWithValue("$note", N(l.PricingNote));
                cmd.Parameters.AddWithValue("$cost", (double)l.CostAmount);
                cmd.Parameters.AddWithValue("$piece", N(l.PieceUnit));
                cmd.Parameters.AddWithValue("$plan", N(l.PricingPlanCode));
                cmd.Parameters.AddWithValue("$source", N(l.PriceSource));
                cmd.Parameters.AddWithValue("$preset", N(l.PresetJson));
                cmd.Parameters.AddWithValue("$len", (double)l.LenCm);
                cmd.Parameters.AddWithValue("$wid", (double)l.WidCm);
                cmd.Parameters.AddWithValue("$minprice", (double)l.MinPrice);
                cmd.Parameters.AddWithValue("$requirement", N(l.Requirement));
                cmd.Parameters.AddWithValue("$linenote", N(l.LineNote));
                cmd.Parameters.AddWithValue("$bill", N(l.PriceUnit));
                // 开单只填厘米，米与面积在这里一次换算好落库，给后续报表/排版统计备用
                cmd.Parameters.AddWithValue("$lenm", (double)l.LenM);
                cmd.Parameters.AddWithValue("$widm", (double)l.WidM);
                cmd.Parameters.AddWithValue("$area", (double)l.AreaM2);
                cmd.ExecuteNonQuery();

                // 回填主键：同一次保存里紧接着发起外协时，外协要拿它挂行
                using var idCmd = conn.CreateCommand();
                idCmd.Transaction = tx;
                idCmd.CommandText = "SELECT last_insert_rowid()";
                l.Id = Convert.ToInt64(idCmd.ExecuteScalar() ?? 0L, CultureInfo.InvariantCulture);
            }
        }

        private static void InsertCustomerCore(SqliteConnection conn, SqliteTransaction tx, Customer c)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO customers(name, contact, phone, settlement, group_name, tier, manual_tier,
                                                      spend, stored, last_order, last_order_at, enabled, created_at)
                                VALUES($name, $contact, $phone, $settlement, $group, $tier, $manual,
                                       $spend, $stored, $last, $last, $enabled, $created)
                                ON CONFLICT(name) DO UPDATE SET
                                 contact=excluded.contact, phone=excluded.phone, settlement=excluded.settlement,
                                 group_name=excluded.group_name,
                                 tier=excluded.tier, manual_tier=excluded.manual_tier,
                                 spend=excluded.spend, stored=excluded.stored,
                                 last_order=excluded.last_order, last_order_at=excluded.last_order_at,
                                 enabled=excluded.enabled";
            cmd.Parameters.AddWithValue("$name", c.Name.Trim());
            cmd.Parameters.AddWithValue("$contact", N(c.Contact));
            cmd.Parameters.AddWithValue("$phone", N(c.Phone));
            cmd.Parameters.AddWithValue("$settlement", N(c.Settlement));
            cmd.Parameters.AddWithValue("$group", N(c.GroupName));
            cmd.Parameters.AddWithValue("$tier", N(c.Tier));
            cmd.Parameters.AddWithValue("$manual", c.ManualTier ? 1 : 0);
            cmd.Parameters.AddWithValue("$spend", (double)c.Spend);
            cmd.Parameters.AddWithValue("$stored", (double)c.Stored);
            cmd.Parameters.AddWithValue("$last", N(c.LastOrder));
            cmd.Parameters.AddWithValue("$created", (c.CreatedAt ?? DateTime.Now).ToString("yyyy-MM-dd HH:mm:ss"));
            cmd.Parameters.AddWithValue("$enabled", c.Enabled ? 1 : 0);
            cmd.ExecuteNonQuery();

            using var idCmd = conn.CreateCommand();
            idCmd.Transaction = tx;
            idCmd.CommandText = "SELECT id FROM customers WHERE name=$name";
            idCmd.Parameters.AddWithValue("$name", c.Name.Trim());
            c.Id = Convert.ToInt64(idCmd.ExecuteScalar() ?? 0L, CultureInfo.InvariantCulture);
        }

        private static void BindCustomer(SqliteCommand cmd, Customer c)
        {
            cmd.Parameters.AddWithValue("$contact", N(c.Contact));
            cmd.Parameters.AddWithValue("$phone", N(c.Phone));
            cmd.Parameters.AddWithValue("$settlement", N(c.Settlement));
            cmd.Parameters.AddWithValue("$group", N(c.GroupName));
            cmd.Parameters.AddWithValue("$tier", N(c.Tier));
            cmd.Parameters.AddWithValue("$spend", (double)c.Spend);
            cmd.Parameters.AddWithValue("$stored", (double)c.Stored);
            cmd.Parameters.AddWithValue("$last", N(c.LastOrder));
        }

        private static void UpsertReceivableCore(SqliteConnection conn, SqliteTransaction tx, JobOrder o)
        {
            decimal balance = Math.Max(0m, o.Amount - o.Paid);
            string status = balance <= 0 ? "已结" : (o.Paid > 0 ? "部分收款" : "正常");
            var row = new LedgerItem
            {
                Date = string.IsNullOrWhiteSpace(o.CreatedAt)
                    ? Services.OrderText.StoreDateTime(DateTime.Now)
                    : o.CreatedAt,
                No = o.No,
                Partner = o.Customer,
                Direction = "应收",
                Amount = o.Amount,
                Balance = balance,
                Due = BuildDue(o.Settlement),
                Status = status,
                LastNote = ""
            };
            UpsertReceivableCore(conn, tx, row);
        }

        private static void UpsertReceivableCore(SqliteConnection conn, SqliteTransaction tx, LedgerItem row)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO receivables(no, date, partner, direction, amount, balance, due, status, remind_count, last_note)
                                VALUES($no, $date, $partner, $direction, $amount, $balance, $due, $status, $remind, $note)
                                ON CONFLICT(no) DO UPDATE SET
                                 partner=excluded.partner, direction=excluded.direction,
                                 amount=excluded.amount, balance=excluded.balance,
                                 due=CASE WHEN ifnull(receivables.due,'')='' THEN excluded.due ELSE receivables.due END,
                                 status=excluded.status, last_note=excluded.last_note";
            cmd.Parameters.AddWithValue("$no", row.No);
            cmd.Parameters.AddWithValue("$date", N(row.Date));
            cmd.Parameters.AddWithValue("$partner", N(row.Partner));
            cmd.Parameters.AddWithValue("$direction", string.IsNullOrWhiteSpace(row.Direction) ? "应收" : row.Direction);
            cmd.Parameters.AddWithValue("$amount", (double)row.Amount);
            cmd.Parameters.AddWithValue("$balance", (double)row.Balance);
            cmd.Parameters.AddWithValue("$due", N(row.Due));
            cmd.Parameters.AddWithValue("$status", string.IsNullOrWhiteSpace(row.Status) ? "正常" : row.Status);
            cmd.Parameters.AddWithValue("$remind", row.RemindCount);
            cmd.Parameters.AddWithValue("$note", N(row.LastNote));
            cmd.ExecuteNonQuery();
        }

        private static string BuildDue(string settlement)
        {
            int days = (settlement ?? "").Contains("30") ? 30 : 0;
            // 到期日同样存绝对日期，避免跨年排序错乱
            return Services.OrderText.StoreDate(DateTime.Now.AddDays(days));
        }

        private static object N(string value) => string.IsNullOrWhiteSpace(value) ? DBNull.Value : value;
        private static string Text(SqliteDataReader r, int i) => r.IsDBNull(i) ? "" : r.GetString(i);
        private static string NullText(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

        private static DateTime? ParseCustomerDate(string text)
        {
            return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime value)
                ? value : (DateTime?)null;
        }

        /// <summary>优先读 last_order_at；旧库只有 last_order（MM-dd）时归一为 ISO，跨年归到上一年。</summary>
        private static string NormalizeCustomerDate(string lastOrderAt, string legacy)
        {
            DateTime? value = ParseCustomerDate(lastOrderAt);
            if (!value.HasValue)
            {
                DateTime? parsed = CustomerTier.Parse(legacy);
                if (parsed.HasValue) value = parsed;
            }
            return value.HasValue ? value.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "";
        }
        private static int Int(SqliteDataReader r, int i) => r.IsDBNull(i) ? 0 : Convert.ToInt32(r.GetValue(i), CultureInfo.InvariantCulture);
        private static decimal Money(SqliteDataReader r, int i) =>
            r.IsDBNull(i) ? 0m : Convert.ToDecimal(r.GetDouble(i), CultureInfo.InvariantCulture);
        private static decimal? NullableMoney(SqliteDataReader r, int i) =>
            r.IsDBNull(i) ? (decimal?)null : Convert.ToDecimal(r.GetDouble(i), CultureInfo.InvariantCulture);
    }
}
