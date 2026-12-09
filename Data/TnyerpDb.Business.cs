using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using Microsoft.Data.Sqlite;
using TNYERP.Models;
using TNYERP.Services;

namespace TNYERP.Data
{
    /// <summary>
    /// QW-P0-1b：价目、库存、请购、报价、外协、应付与看板 / 工序的本地账套扩展。
    /// 看板仍由工单状态派生，不单独建表；工序阶段也取工单 status，避免两套状态打架。
    /// </summary>
    public static partial class TnyerpDb
    {
        private const string BusinessSchema = @"
CREATE TABLE IF NOT EXISTS price_items (
  id           INTEGER PRIMARY KEY AUTOINCREMENT,
  code         TEXT NOT NULL UNIQUE,
  category_key TEXT,
  category_name TEXT,
  main_item_id INTEGER NOT NULL DEFAULT 0,
  item         TEXT,
  spec         TEXT,
  measure      TEXT,
  unit         TEXT,
  formula      TEXT,
  algorithm    TEXT,
  price        REAL NOT NULL DEFAULT 0,
  min_price    REAL NOT NULL DEFAULT 0,
  enabled      INTEGER NOT NULL DEFAULT 1,
  updated_at   TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS stock_items (
  id         INTEGER PRIMARY KEY AUTOINCREMENT,
  name       TEXT NOT NULL,
  spec       TEXT NOT NULL DEFAULT '',
  unit       TEXT,
  qty        REAL NOT NULL DEFAULT 0,
  safe       REAL NOT NULL DEFAULT 0,
  cost       REAL NOT NULL DEFAULT 0,
  supplier   TEXT,
  on_order   REAL NOT NULL DEFAULT 0,
  updated_at TEXT NOT NULL,
  UNIQUE(name, spec)
);

CREATE TABLE IF NOT EXISTS purchase_orders (
  seq        INTEGER PRIMARY KEY AUTOINCREMENT,
  no         TEXT NOT NULL UNIQUE,
  date       TEXT,
  item       TEXT,
  spec       TEXT,
  qty        REAL NOT NULL DEFAULT 0,
  unit       TEXT,
  supplier   TEXT,
  amount     REAL NOT NULL DEFAULT 0,
  status     TEXT,
  received   REAL NOT NULL DEFAULT 0,
  created_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS quotes (
  seq          INTEGER PRIMARY KEY AUTOINCREMENT,
  no           TEXT NOT NULL UNIQUE,
  -- 客户与单据头快照：转工单直接带过去，客户档案只做兜底
  customer     TEXT,
  contact      TEXT,
  phone        TEXT,
  store        TEXT,
  pickup       TEXT,
  settlement   TEXT,
  delivery     TEXT,
  -- 业务摘要
  item         TEXT,
  spec         TEXT,
  qty          INTEGER NOT NULL DEFAULT 0,
  unit         TEXT,
  -- 金额簇
  amount       REAL NOT NULL DEFAULT 0,
  discount     REAL NOT NULL DEFAULT 0,
  rush_fee     REAL NOT NULL DEFAULT 0,
  is_rush      INTEGER NOT NULL DEFAULT 0,
  -- 状态、时效、转单与备注
  status       TEXT,
  valid_until  TEXT,
  owner        TEXT,
  job_no       TEXT,
  converted_at TEXT,
  note         TEXT,
  -- 审计字段统一放末尾
  created_at   TEXT,
  updated_at   TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS quote_lines (
  id                 INTEGER PRIMARY KEY AUTOINCREMENT,
  quote_no           TEXT NOT NULL,
  seq                INTEGER NOT NULL,
  -- 品名、计量
  item               TEXT,
  spec               TEXT,
  measure            TEXT,
  unit               TEXT,
  qty                INTEGER NOT NULL DEFAULT 0,
  -- 与 job_lines 保持同一套快照字段：报价转工单时整行照抄，不再丢字段
  piece_unit         TEXT,
  bill_unit          TEXT,
  -- 尺寸簇
  len_cm             REAL NOT NULL DEFAULT 0,
  wid_cm             REAL NOT NULL DEFAULT 0,
  len_m              REAL NOT NULL DEFAULT 0,
  wid_m              REAL NOT NULL DEFAULT 0,
  area_m2            REAL NOT NULL DEFAULT 0,
  -- 金额簇
  price              REAL NOT NULL DEFAULT 0,
  min_price          REAL NOT NULL DEFAULT 0,
  min_charge         REAL NOT NULL DEFAULT 0,
  cost_amount        REAL NOT NULL DEFAULT 0,
  faces              INTEGER NOT NULL DEFAULT 2,
  -- 计价来源与说明
  pricing_plan_code  TEXT,
  price_source       TEXT,
  pricing_note       TEXT,
  -- 覆盖簇
  amount_override    REAL,
  qty_text_override  TEXT,
  calc_qty_override  TEXT,
  tier_text_override TEXT,
  sheet_text_override TEXT,
  requirement        TEXT,
  line_note          TEXT,
  preset_json        TEXT,
  FOREIGN KEY(quote_no) REFERENCES quotes(no) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS app_meta (
  key        TEXT PRIMARY KEY,
  value      TEXT NOT NULL DEFAULT '',
  updated_at TEXT NOT NULL DEFAULT ''
);

CREATE TABLE IF NOT EXISTS outsources (
  seq         INTEGER PRIMARY KEY AUTOINCREMENT,
  no          TEXT NOT NULL UNIQUE,
  job_no      TEXT,
  customer    TEXT,
  item        TEXT,
  vendor      TEXT,
  -- 数量与成本（首行镜像；多行单以 outsource_lines 为准）
  qty         INTEGER NOT NULL DEFAULT 0,
  unit        TEXT,
  unit_price  REAL NOT NULL DEFAULT 0,
  total_amount REAL NOT NULL DEFAULT 0,
  -- 状态与归属
  status      TEXT,
  owner       TEXT,
  -- 流转时间簇：外发 → 回厂 → 结算
  expected_at TEXT,
  sent_at     TEXT,
  returned_at TEXT,
  settled_at  TEXT,
  cancel_at   TEXT,
  cancel_reason TEXT,
  note        TEXT,
  -- 审计字段统一放末尾
  created_at  TEXT,
  updated_at  TEXT NOT NULL
);

-- 外协明细：一张外协单可以带多行（同一工单多行一起外发，或一行拆给两个厂做不同工序）
CREATE TABLE IF NOT EXISTS outsource_lines (
  seq         INTEGER PRIMARY KEY AUTOINCREMENT,
  out_no      TEXT NOT NULL,
  line_index  INTEGER NOT NULL DEFAULT 0,
  item        TEXT,
  spec        TEXT,
  mode        TEXT NOT NULL DEFAULT '数量',
  piece_qty   INTEGER NOT NULL DEFAULT 1,
  piece_unit  TEXT,
  len_cm      REAL NOT NULL DEFAULT 0,
  wid_cm      REAL NOT NULL DEFAULT 0,
  bill_qty    REAL NOT NULL DEFAULT 0,
  bill_unit   TEXT,
  unit_price  REAL NOT NULL DEFAULT 0,
  note        TEXT,
  job_line_id INTEGER NOT NULL DEFAULT 0,
  FOREIGN KEY(out_no) REFERENCES outsources(no) ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS ix_outsource_lines_no ON outsource_lines(out_no);

CREATE INDEX IF NOT EXISTS ix_quote_lines_quote ON quote_lines(quote_no);
CREATE INDEX IF NOT EXISTS ix_purchase_status ON purchase_orders(status);
CREATE INDEX IF NOT EXISTS ix_outsources_status ON outsources(status);
CREATE INDEX IF NOT EXISTS ix_receivables_direction ON receivables(direction);
";

        /// <summary>删除三级产品已停用的档位 / 起订包装列；旧库迁移时执行一次，失败则保留旧列不阻断加载。</summary>
        private static void RetireLegacyPriceColumns()
        {
            var legacy = new[] { "tier", "tier_base", "tier_factor", "pack" };
            try
            {
                using var conn = Open();
                var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "PRAGMA table_info(price_items)";
                    using var r = cmd.ExecuteReader();
                    while (r.Read()) columns.Add(r.GetString(1));
                }

                foreach (string column in legacy)
                {
                    if (!columns.Contains(column)) continue;
                    try
                    {
                        using var drop = conn.CreateCommand();
                        drop.CommandText = "ALTER TABLE price_items DROP COLUMN " + column;
                        drop.ExecuteNonQuery();
                    }
                    catch (Exception ex)
                    {
                        StorageAlert.Report("清理价目旧列 " + column, ex);
                    }
                }
            }
            catch (Exception ex)
            {
                StorageAlert.Report("检查价目旧列", ex);
            }
        }

        /// <summary>
        /// 外协不再分工序（只知出去 / 回来），老库把 outsources.process 列删掉；
        /// 顺带把工单状态里的「待排版 / 印刷中」改成「印前 / 印中」，两种状态改名后看板与列表才对得上。
        /// 都只迁一次，失败不阻断加载。
        /// </summary>
        private static void RetireOutsourceProcessColumn()
        {
            try
            {
                using var conn = Open();
                var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "PRAGMA table_info(outsources)";
                    using var r = cmd.ExecuteReader();
                    while (r.Read()) columns.Add(r.GetString(1));
                }

                if (columns.Contains("process"))
                {
                    try
                    {
                        using var drop = conn.CreateCommand();
                        drop.CommandText = "ALTER TABLE outsources DROP COLUMN process";
                        drop.ExecuteNonQuery();
                    }
                    catch (Exception ex)
                    {
                        StorageAlert.Report("清理外协工序列", ex);
                    }
                }

                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"UPDATE job_orders SET status='印前' WHERE status='待排版';
                                        UPDATE job_orders SET status='印中' WHERE status='印刷中';";
                    cmd.ExecuteNonQuery();
                }
            }
            catch (Exception ex)
            {
                StorageAlert.Report("迁外协工序列 / 工单状态名", ex);
            }
        }

        /// <summary>
        /// 外协由「一张单只有一个数量×单价」升级为「单头 + 明细行」（v0.9.59）。
        /// 老库补 total_amount 列、建 outsource_lines 表，并把每张老单补成一条「数量」明细：
        /// 件数、单价原样照搬，金额一分不变。整段幂等，重复跑不会多插。
        /// </summary>
        private static void EnsureOutsourceLines()
        {
            try
            {
                using var conn = Open();
                var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "PRAGMA table_info(outsources)";
                    using var r = cmd.ExecuteReader();
                    while (r.Read()) columns.Add(r.GetString(1));
                }

                if (!columns.Contains("total_amount"))
                    Exec(conn, "ALTER TABLE outsources ADD COLUMN total_amount REAL NOT NULL DEFAULT 0");
                // 取消留痕（v0.9.63）：取消时间与原因各自成列，不再拿备注顶时间位
                if (!columns.Contains("cancel_at"))
                    Exec(conn, "ALTER TABLE outsources ADD COLUMN cancel_at TEXT");
                if (!columns.Contains("cancel_reason"))
                    Exec(conn, "ALTER TABLE outsources ADD COLUMN cancel_reason TEXT");

                Exec(conn, @"CREATE TABLE IF NOT EXISTS outsource_lines (
  seq         INTEGER PRIMARY KEY AUTOINCREMENT,
  out_no      TEXT NOT NULL,
  line_index  INTEGER NOT NULL DEFAULT 0,
  item        TEXT,
  spec        TEXT,
  mode        TEXT NOT NULL DEFAULT '数量',
  piece_qty   INTEGER NOT NULL DEFAULT 1,
  piece_unit  TEXT,
  len_cm      REAL NOT NULL DEFAULT 0,
  wid_cm      REAL NOT NULL DEFAULT 0,
  bill_qty    REAL NOT NULL DEFAULT 0,
  bill_unit   TEXT,
  unit_price  REAL NOT NULL DEFAULT 0,
  note        TEXT,
  job_line_id INTEGER NOT NULL DEFAULT 0,
  FOREIGN KEY(out_no) REFERENCES outsources(no) ON DELETE CASCADE
);
CREATE INDEX IF NOT EXISTS ix_outsource_lines_no ON outsource_lines(out_no);");

                // v0.9.70：老库补 job_line_id。已有表走 ALTER，不能指望上面的 CREATE TABLE。
                var lineCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "PRAGMA table_info(outsource_lines)";
                    using var r = cmd.ExecuteReader();
                    while (r.Read()) lineCols.Add(r.GetString(1));
                }
                if (!lineCols.Contains("job_line_id"))
                {
                    Exec(conn, "ALTER TABLE outsource_lines ADD COLUMN job_line_id INTEGER NOT NULL DEFAULT 0");

                    // 老数据按「当期行序」认领一次 id：结果与原来按行号对照完全一致，
                    // 但认领之后就算工单再改行序，外协也不会跟着漂。
                    Exec(conn, @"UPDATE outsource_lines SET job_line_id = (
                                    SELECT j.id FROM job_lines j
                                    JOIN outsources o ON o.no = outsource_lines.out_no
                                    WHERE j.order_no = o.job_no
                                    ORDER BY j.seq
                                    LIMIT 1 OFFSET outsource_lines.line_index - 1)
                                 WHERE job_line_id = 0 AND line_index > 0");
                }

                using var tx = conn.BeginTransaction();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = @"INSERT INTO outsource_lines
                        (out_no, line_index, item, spec, mode, piece_qty, piece_unit,
                         len_cm, wid_cm, bill_qty, bill_unit, unit_price, note)
                        SELECT o.no, 1, o.item, '', '数量',
                               CASE WHEN o.qty > 0 THEN o.qty ELSE 1 END,
                               COALESCE(NULLIF(o.unit, ''), '件'),
                               0, 0,
                               CASE WHEN o.qty > 0 THEN o.qty ELSE 1 END,
                               COALESCE(NULLIF(o.unit, ''), '件'),
                               o.unit_price, ''
                        FROM outsources o
                        WHERE NOT EXISTS (SELECT 1 FROM outsource_lines l WHERE l.out_no = o.no)";
                    cmd.ExecuteNonQuery();
                }

                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = @"UPDATE outsources SET total_amount = COALESCE(
                        (SELECT SUM(l.bill_qty * l.unit_price) FROM outsource_lines l WHERE l.out_no = outsources.no), 0)
                        WHERE total_amount = 0";
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("迁移外协明细表", ex);
            }
        }

        /// <summary>按库内价目加载；库空时把当前默认价目写入，保证价目表和开单页同源。</summary>
        public static void EnsurePrices(ObservableCollection<PriceItem> prices)
        {
            try
            {
                RetireLegacyPriceColumns();
                RetireOutsourceProcessColumn();
                EnsurePriceMainItemColumn();
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM price_items";
                long count = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
                bool seeded = GetMeta(conn, "price_seeded") == "1";

                if (count == 0)
                {
                    var seed = prices.ToList();
                    prices.Clear();
                    if (!seeded)
                    {
                        using var tx = conn.BeginTransaction();
                        foreach (var p in seed) InsertPriceCore(conn, tx, p);
                        SetMeta(conn, tx, "price_seeded", "1");
                        tx.Commit();
                        seeded = true;
                    }
                    // 这里不要 return：种子写进库之后必须从库里读回内存，
                    // 否则首次启动的内存价目是空的，界面看着没产品，导入时还会撞上已用的编码。
                }

                prices.Clear();
                using (var cmd2 = conn.CreateCommand())
                {
                    cmd2.CommandText = @"SELECT id, code, category_key, category_name, main_item_id, item, spec, measure, unit,
                                               formula, price, min_price, enabled, algorithm
                                        FROM price_items ORDER BY id";
                    using var r = cmd2.ExecuteReader();
                    while (r.Read())
                    {
                        prices.Add(new PriceItem
                        {
                            Id = Int64(r, 0),
                            Code = Text(r, 1),
                            CategoryKey = Text(r, 2),
                            CategoryName = Text(r, 3),
                            MainItemId = Int64(r, 4),
                            Item = Text(r, 5),
                            Spec = Text(r, 6),
                            Measure = Text(r, 7),
                            Unit = Text(r, 8),
                            Formula = Text(r, 9),
                            Price = Money(r, 10),
                            MinPrice = Money(r, 11),
                            Enabled = Int(r, 12) != 0,
                            Algorithm = Text(r, 13)
                        });
                    }
                }

                if (!seeded)
                {
                    using var tx = conn.BeginTransaction();
                    SetMeta(conn, tx, "price_seeded", "1");
                    tx.Commit();
                }
            }
            catch (Exception ex)
            {
                StorageAlert.Report("初始化价目表", ex);
            }
        }

        public static void LoadBusiness(ObservableCollection<Quote> quotes,
            ObservableCollection<StockItem> stock, ObservableCollection<PurchaseOrder> purchases,
            ObservableCollection<OutsourceOrder> outsources, ObservableCollection<LedgerItem> payables)
        {
            quotes.Clear();
            stock.Clear();
            purchases.Clear();
            outsources.Clear();
            payables.Clear();

            using var conn = Open();

            var byNo = new Dictionary<string, Quote>(StringComparer.OrdinalIgnoreCase);
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"SELECT no, customer, contact, phone, item, spec, qty, unit, amount,
                                           rush_fee, discount, status, created_at, valid_until, owner, note,
                                           job_no, converted_at,
                                           store, pickup, settlement, delivery, is_rush
                                    FROM quotes ORDER BY seq DESC";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var q = new Quote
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
                        RushFee = Money(r, 9),
                        Discount = Money(r, 10),
                        Status = Text(r, 11),
                        CreatedAt = Text(r, 12),
                        ValidUntil = Text(r, 13),
                        Owner = Text(r, 14),
                        Note = Text(r, 15),
                        JobNo = Text(r, 16),
                        ConvertedAt = Text(r, 17),
                        Store = Text(r, 18),
                        Pickup = Text(r, 19),
                        Settlement = Text(r, 20),
                        Delivery = Text(r, 21),
                        IsRush = Int(r, 22) != 0
                    };
                    quotes.Add(q);
                    byNo[q.No] = q;
                }
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"SELECT quote_no, item, spec, measure, unit, qty, price, faces, min_charge,
                                           amount_override, qty_text_override, calc_qty_override,
                                           tier_text_override, sheet_text_override, pricing_note, cost_amount,
                                           len_cm, wid_cm, min_price,
                                           piece_unit, pricing_plan_code, price_source, preset_json,
                                           requirement, line_note, bill_unit
                                    FROM quote_lines ORDER BY quote_no, seq";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var q = byNo.TryGetValue(Text(r, 0), out var hit) ? hit : null;
                    if (q == null) continue;
                    q.Lines.Add(ReadLine(r));
                }
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"SELECT name, spec, unit, qty, safe, cost, supplier, on_order
                                    FROM stock_items ORDER BY id";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    stock.Add(new StockItem
                    {
                        Name = Text(r, 0),
                        Spec = Text(r, 1),
                        Unit = Text(r, 2),
                        Qty = Number(r, 3),
                        Safe = Number(r, 4),
                        Cost = Money(r, 5),
                        Supplier = Text(r, 6),
                        OnOrder = Number(r, 7)
                    });
                }
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"SELECT no, date, item, spec, qty, unit, supplier, amount, status, received
                                    FROM purchase_orders ORDER BY seq DESC";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    purchases.Add(new PurchaseOrder
                    {
                        No = Text(r, 0),
                        Date = Text(r, 1),
                        Item = Text(r, 2),
                        Spec = Text(r, 3),
                        Qty = Number(r, 4),
                        Unit = Text(r, 5),
                        Supplier = Text(r, 6),
                        Amount = Money(r, 7),
                        Status = Text(r, 8),
                        Received = Number(r, 9)
                    });
                }
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"SELECT no, job_no, customer, item, vendor, qty, unit, unit_price,
                                           expected_at, sent_at, returned_at, settled_at,
                                           cancel_at, cancel_reason, status, owner, created_at, note
                                    FROM outsources ORDER BY seq DESC";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    outsources.Add(new OutsourceOrder
                    {
                        No = Text(r, 0),
                        JobNo = Text(r, 1),
                        Customer = Text(r, 2),
                        Item = Text(r, 3),
                        Vendor = Text(r, 4),
                        Qty = Int(r, 5),
                        Unit = Text(r, 6),
                        UnitPrice = Money(r, 7),
                        ExpectedAt = Text(r, 8),
                        SentAt = Text(r, 9),
                        ReturnedAt = Text(r, 10),
                        SettledAt = Text(r, 11),
                        CancelAt = Text(r, 12),
                        CancelReason = Text(r, 13),
                        Status = Text(r, 14),
                        Owner = Text(r, 15),
                        CreatedAt = Text(r, 16),
                        Note = Text(r, 17)
                    });
                }
            }

            LoadOutsourceLines(outsources);

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"SELECT date, no, partner, direction, amount, balance, due, status,
                                           remind_count, last_note
                                    FROM receivables WHERE direction='应付' ORDER BY date, no";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    payables.Add(new LedgerItem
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
        }

        // ───────────────── 价目 ─────────────────

        public static void InsertPrice(PriceItem price)
        {
            if (price == null) return;
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                InsertPriceCore(conn, tx, price);
                tx.Commit();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("新增价目 " + price.Code, ex);
                throw new InvalidOperationException("价目保存到数据库失败：" + ex.Message, ex);
            }
        }

        public static void UpdatePrice(PriceItem price)
        {
            if (price == null) return;
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                if (price.Id > 0)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = @"UPDATE price_items SET code=$code, category_key=$ck, category_name=$cn,
                                               main_item_id=$mid, item=$item, spec=$spec, measure=$measure, unit=$unit, formula=$formula,
                                               algorithm=$algo,
                                               price=$price, min_price=$min, enabled=$enabled, updated_at=$updated
                                        WHERE id=$id";
                    BindPrice(cmd, price);
                    cmd.Parameters.AddWithValue("$id", price.Id);
                    cmd.ExecuteNonQuery();
                }
                else InsertPriceCore(conn, tx, price);
                tx.Commit();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("更新价目 " + price.Code, ex);
                throw new InvalidOperationException("价目保存到数据库失败：" + ex.Message, ex);
            }
        }

        public static void DeletePrice(PriceItem price)
        {
            if (price == null) return;
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = price.Id > 0
                    ? "DELETE FROM price_items WHERE id=$id"
                    : "DELETE FROM price_items WHERE code=$code";
                if (price.Id > 0) cmd.Parameters.AddWithValue("$id", price.Id);
                else cmd.Parameters.AddWithValue("$code", price.Code ?? "");
                cmd.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("删除价目 " + price.Code, ex);
                throw new InvalidOperationException("价目删除失败：" + ex.Message, ex);
            }
        }

        private static void InsertPriceCore(SqliteConnection conn, SqliteTransaction tx, PriceItem price)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO price_items
                (code, category_key, category_name, main_item_id, item, spec, measure, unit, formula, algorithm,
                 price, min_price, enabled, updated_at)
                VALUES($code, $ck, $cn, $mid, $item, $spec, $measure, $unit, $formula, $algo,
                       $price, $min, $enabled, $updated)";
            BindPrice(cmd, price);
            cmd.ExecuteNonQuery();

            using var idCmd = conn.CreateCommand();
            idCmd.Transaction = tx;
            idCmd.CommandText = "SELECT last_insert_rowid()";
            price.Id = Convert.ToInt64(idCmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        private static void BindPrice(SqliteCommand cmd, PriceItem p)
        {
            cmd.Parameters.AddWithValue("$code", (p.Code ?? "").Trim());
            cmd.Parameters.AddWithValue("$ck", N(p.CategoryKey));
            cmd.Parameters.AddWithValue("$cn", N(p.CategoryName));
            cmd.Parameters.AddWithValue("$mid", p.MainItemId);
            cmd.Parameters.AddWithValue("$item", N(p.Item));
            cmd.Parameters.AddWithValue("$spec", N(p.Spec));
            cmd.Parameters.AddWithValue("$measure", N(p.Measure));
            cmd.Parameters.AddWithValue("$unit", N(p.Unit));
            cmd.Parameters.AddWithValue("$formula", N(p.Formula));
            cmd.Parameters.AddWithValue("$algo", N(p.Algorithm));
            cmd.Parameters.AddWithValue("$price", (double)p.Price);
            cmd.Parameters.AddWithValue("$min", (double)p.MinPrice);
            cmd.Parameters.AddWithValue("$enabled", p.Enabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$updated", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        }

        // ───────────────── 库存 / 请购 ─────────────────

        public static void UpsertStock(StockItem item)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.Name)) return;
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                UpsertStockCore(conn, tx, item);
                tx.Commit();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("保存库存 " + item.Name, ex);
                throw new InvalidOperationException("库存保存到数据库失败：" + ex.Message, ex);
            }
        }

        public static void UpsertPurchase(PurchaseOrder order)
        {
            if (order == null || string.IsNullOrWhiteSpace(order.No)) return;
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                UpsertPurchaseCore(conn, tx, order);
                tx.Commit();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("保存请购单 " + order.No, ex);
                throw new InvalidOperationException("请购单保存到数据库失败：" + ex.Message, ex);
            }
        }

        public static void SavePurchaseApproval(PurchaseOrder order, StockItem item)
        {
            if (order == null || string.IsNullOrWhiteSpace(order.No)) return;
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                UpsertPurchaseCore(conn, tx, order);
                if (item != null) UpsertStockCore(conn, tx, item);
                tx.Commit();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("审批请购 " + order.No, ex);
                throw new InvalidOperationException("审批请购保存到数据库失败：" + ex.Message, ex);
            }
        }

        public static void SaveStockReceive(StockItem item, PurchaseOrder order)
        {
            if (item == null || order == null) return;
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                UpsertStockCore(conn, tx, item);
                UpsertPurchaseCore(conn, tx, order);
                tx.Commit();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("收货入库 " + order.No, ex);
                throw new InvalidOperationException("收货入库保存到数据库失败：" + ex.Message, ex);
            }
        }

        private static void UpsertStockCore(SqliteConnection conn, SqliteTransaction tx, StockItem s)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO stock_items(name, spec, unit, qty, safe, cost, supplier, on_order, updated_at)
                                VALUES($name, $spec, $unit, $qty, $safe, $cost, $supplier, $on_order, $updated)
                                ON CONFLICT(name, spec) DO UPDATE SET
                                 unit=excluded.unit, qty=excluded.qty, safe=excluded.safe, cost=excluded.cost,
                                 supplier=excluded.supplier, on_order=excluded.on_order, updated_at=excluded.updated_at";
            cmd.Parameters.AddWithValue("$name", s.Name.Trim());
            cmd.Parameters.AddWithValue("$spec", (s.Spec ?? "").Trim());
            cmd.Parameters.AddWithValue("$unit", N(s.Unit));
            cmd.Parameters.AddWithValue("$qty", s.Qty);
            cmd.Parameters.AddWithValue("$safe", s.Safe);
            cmd.Parameters.AddWithValue("$cost", (double)s.Cost);
            cmd.Parameters.AddWithValue("$supplier", N(s.Supplier));
            cmd.Parameters.AddWithValue("$on_order", s.OnOrder);
            cmd.Parameters.AddWithValue("$updated", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            cmd.ExecuteNonQuery();
        }

        private static void UpsertPurchaseCore(SqliteConnection conn, SqliteTransaction tx, PurchaseOrder p)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO purchase_orders(no, date, item, spec, qty, unit, supplier, amount, status, received, created_at)
                                VALUES($no, $date, $item, $spec, $qty, $unit, $supplier, $amount, $status, $received, $created)
                                ON CONFLICT(no) DO UPDATE SET
                                 date=excluded.date, item=excluded.item, spec=excluded.spec, qty=excluded.qty,
                                 unit=excluded.unit, supplier=excluded.supplier, amount=excluded.amount,
                                 status=excluded.status, received=excluded.received";
            cmd.Parameters.AddWithValue("$no", p.No.Trim());
            cmd.Parameters.AddWithValue("$date", N(p.Date));
            cmd.Parameters.AddWithValue("$item", N(p.Item));
            cmd.Parameters.AddWithValue("$spec", N(p.Spec));
            cmd.Parameters.AddWithValue("$qty", p.Qty);
            cmd.Parameters.AddWithValue("$unit", N(p.Unit));
            cmd.Parameters.AddWithValue("$supplier", N(p.Supplier));
            cmd.Parameters.AddWithValue("$amount", (double)p.Amount);
            cmd.Parameters.AddWithValue("$status", N(p.Status));
            cmd.Parameters.AddWithValue("$received", p.Received);
            cmd.Parameters.AddWithValue("$created", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            cmd.ExecuteNonQuery();
        }

        // ───────────────── 报价 ─────────────────

        public static void SaveQuote(Quote quote)
        {
            if (quote == null || string.IsNullOrWhiteSpace(quote.No)) return;
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                SaveQuoteCore(conn, tx, quote);
                tx.Commit();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("保存报价 " + quote.No, ex);
                throw new InvalidOperationException("报价保存到数据库失败：" + ex.Message, ex);
            }
        }

        public static void UpdateQuote(Quote quote)
        {
            if (quote == null || string.IsNullOrWhiteSpace(quote.No)) return;
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                SaveQuoteCore(conn, tx, quote);
                tx.Commit();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("更新报价 " + quote.No, ex);
                throw new InvalidOperationException("报价状态保存到数据库失败：" + ex.Message, ex);
            }
        }

        /// <summary>
        /// 报价转工单：一个事务里做四件事，任何一步失败整笔回滚。
        /// 关键在第一道闸——用 UPDATE ... WHERE status='待确认' 的命中行数当并发锁：
        /// 两个人同时点「转工单」，只有一个能拿到 1 行，另一个拿到 0 行直接回滚，
        /// 不会出现同一笔报价生成两张工单、或者工单落了但报价还是待确认。
        /// </summary>
        public static void ConvertQuote(Quote quote, JobOrder job, decimal deposit, string convertedAt)
        {
            if (quote == null || string.IsNullOrWhiteSpace(quote.No))
                throw new InvalidOperationException("报价单号为空，无法转工单。");
            if (job == null || string.IsNullOrWhiteSpace(job.No))
                throw new InvalidOperationException("工单号为空，无法转工单。");

            if (quote != null && string.IsNullOrWhiteSpace(job.QuoteNo)) job.QuoteNo = quote.No;
            string at = Services.OrderText.EnsureAbsolute(
                string.IsNullOrWhiteSpace(convertedAt) ? Services.OrderText.StoreDateTime(DateTime.Now) : convertedAt);

            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();

                int locked;
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = @"UPDATE quotes
                                        SET status='已转工单', job_no=$job, converted_at=$at, updated_at=$updated
                                        WHERE no=$no AND status='待确认'";
                    cmd.Parameters.AddWithValue("$job", job.No);
                    cmd.Parameters.AddWithValue("$at", at);
                    cmd.Parameters.AddWithValue("$updated", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                    cmd.Parameters.AddWithValue("$no", quote.No);
                    locked = cmd.ExecuteNonQuery();
                }
                if (locked == 0)
                {
                    tx.Rollback();
                    throw new InvalidOperationException(
                        "报价 " + quote.No + " 已经不是「待确认」（可能刚被转单或作废），本次操作已取消。请刷新列表后再看。");
                }

                // 定金：先记流水，再连同已收写进工单与应收，保证账实一致
                decimal paid = Math.Max(0m, Math.Min(deposit, job.Amount));
                if (paid > 0)
                    InsertPaymentCore(conn, tx, job.No, paid, "定金", "报价 " + quote.No + " 转工单补录定金");
                job.Paid = paid;

                SaveOrderCore(conn, tx, job, true);
                UpsertReceivableCore(conn, tx, job);
                tx.Commit();

                quote.Status = "已转工单";
                quote.JobNo = job.No;
                quote.ConvertedAt = at;
            }
            catch (Exception ex)
            {
                StorageAlert.Report("报价转工单 " + job.No, ex);
                if (ex is InvalidOperationException) throw;
                throw new InvalidOperationException("报价转工单保存失败：" + ex.Message, ex);
            }
        }

        private static void SaveQuoteCore(SqliteConnection conn, SqliteTransaction tx, Quote q)
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"INSERT INTO quotes
                    (no, customer, contact, phone, store, pickup, settlement, delivery,
                     item, spec, qty, unit,
                     amount, discount, rush_fee, is_rush,
                     status, valid_until, owner, job_no, converted_at, note,
                     created_at, updated_at)
                    VALUES($no, $customer, $contact, $phone, $store, $pickup, $settlement, $delivery,
                           $item, $spec, $qty, $unit,
                           $amount, $discount, $rush, $is_rush,
                           $status, $valid, $owner, $job_no, $converted, $note,
                           $created, $updated)
                    ON CONFLICT(no) DO UPDATE SET
                     customer=excluded.customer, contact=excluded.contact, phone=excluded.phone,
                     item=excluded.item, spec=excluded.spec, qty=excluded.qty, unit=excluded.unit,
                     amount=excluded.amount, rush_fee=excluded.rush_fee, discount=excluded.discount,
                     status=excluded.status, created_at=excluded.created_at, valid_until=excluded.valid_until,
                     owner=excluded.owner, note=excluded.note, job_no=excluded.job_no,
                     converted_at=excluded.converted_at, store=excluded.store, pickup=excluded.pickup,
                     settlement=excluded.settlement, delivery=excluded.delivery,
                     is_rush=excluded.is_rush, updated_at=excluded.updated_at";
                cmd.Parameters.AddWithValue("$no", q.No.Trim());
                cmd.Parameters.AddWithValue("$customer", N(q.Customer));
                cmd.Parameters.AddWithValue("$contact", N(q.Contact));
                cmd.Parameters.AddWithValue("$phone", N(q.Phone));
                cmd.Parameters.AddWithValue("$item", N(q.Item));
                cmd.Parameters.AddWithValue("$spec", N(q.Spec));
                cmd.Parameters.AddWithValue("$qty", q.Qty);
                cmd.Parameters.AddWithValue("$unit", N(q.Unit));
                cmd.Parameters.AddWithValue("$amount", (double)q.Amount);
                cmd.Parameters.AddWithValue("$rush", (double)q.RushFee);
                cmd.Parameters.AddWithValue("$discount", (double)q.Discount);
                cmd.Parameters.AddWithValue("$status", N(q.Status));
                cmd.Parameters.AddWithValue("$created", N(Services.OrderText.EnsureAbsolute(q.CreatedAt)));
                cmd.Parameters.AddWithValue("$valid", N(Services.OrderText.EnsureAbsolute(q.ValidUntil, dateOnly: true)));
                cmd.Parameters.AddWithValue("$owner", N(q.Owner));
                cmd.Parameters.AddWithValue("$note", N(q.Note));
                cmd.Parameters.AddWithValue("$job_no", N(q.JobNo));
                cmd.Parameters.AddWithValue("$converted", N(Services.OrderText.EnsureAbsolute(q.ConvertedAt)));
                cmd.Parameters.AddWithValue("$store", N(q.Store));
                cmd.Parameters.AddWithValue("$pickup", N(q.Pickup));
                cmd.Parameters.AddWithValue("$settlement", N(q.Settlement));
                cmd.Parameters.AddWithValue("$delivery", N(Services.OrderText.EnsureAbsolute(q.Delivery)));
                cmd.Parameters.AddWithValue("$is_rush", q.IsRush ? 1 : 0);
                cmd.Parameters.AddWithValue("$updated", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                cmd.ExecuteNonQuery();
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM quote_lines WHERE quote_no=$no";
                cmd.Parameters.AddWithValue("$no", q.No);
                cmd.ExecuteNonQuery();
            }

            if (q.Lines == null) return;
            for (int i = 0; i < q.Lines.Count; i++)
            {
                var l = q.Lines[i];
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = @"INSERT INTO quote_lines
                    (quote_no, seq, item, spec, measure, unit, qty, piece_unit, bill_unit,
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
                cmd.Parameters.AddWithValue("$no", q.No);
                cmd.Parameters.AddWithValue("$seq", i);
                BindLine(cmd, l);
                cmd.ExecuteNonQuery();
            }
        }

        // ───────────────── 外协 / 应付 ─────────────────

        public static void UpsertOutsource(OutsourceOrder order)
        {
            if (order == null || string.IsNullOrWhiteSpace(order.No)) return;
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                UpsertOutsourceCore(conn, tx, order);
                tx.Commit();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("保存外协 " + order.No, ex);
                throw new InvalidOperationException("外协单保存到数据库失败：" + ex.Message, ex);
            }
        }

        public static void SettleOutsource(OutsourceOrder order, LedgerItem payable)
        {
            if (order == null || string.IsNullOrWhiteSpace(order.No)) return;
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                UpsertOutsourceCore(conn, tx, order);
                if (payable != null) UpsertReceivableCore(conn, tx, payable);
                tx.Commit();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("结算外协 " + order.No, ex);
                throw new InvalidOperationException("外协结算保存到数据库失败：" + ex.Message, ex);
            }
        }

        public static void UpdatePayable(LedgerItem row)
        {
            if (row == null || string.IsNullOrWhiteSpace(row.No)) return;
            row.Direction = "应付";
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                UpsertReceivableCore(conn, tx, row);
                tx.Commit();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("更新应付 " + row.No, ex);
                throw new InvalidOperationException("应付台账保存失败：" + ex.Message, ex);
            }
        }

        private static void UpsertOutsourceCore(SqliteConnection conn, SqliteTransaction tx, OutsourceOrder o)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO outsources
                (no, job_no, customer, item, vendor, qty, unit, unit_price, total_amount,
                 status, owner, expected_at, sent_at, returned_at, settled_at,
                 cancel_at, cancel_reason, note, created_at, updated_at)
                VALUES($no, $job, $customer, $item, $vendor, $qty, $unit, $price, $total,
                       $status, $owner, $expected, $sent, $returned, $settled,
                       $cancelat, $cancelreason, $note, $created, $updated)
                ON CONFLICT(no) DO UPDATE SET
                 job_no=excluded.job_no, customer=excluded.customer, item=excluded.item,
                 vendor=excluded.vendor, qty=excluded.qty, unit=excluded.unit, unit_price=excluded.unit_price,
                 total_amount=excluded.total_amount,
                 expected_at=excluded.expected_at, sent_at=excluded.sent_at, returned_at=excluded.returned_at,
                 settled_at=excluded.settled_at,
                 cancel_at=excluded.cancel_at, cancel_reason=excluded.cancel_reason,
                 status=excluded.status, owner=excluded.owner,
                 note=excluded.note, updated_at=excluded.updated_at";
            cmd.Parameters.AddWithValue("$no", o.No.Trim());
            cmd.Parameters.AddWithValue("$job", N(o.JobNo));
            cmd.Parameters.AddWithValue("$customer", N(o.Customer));
            cmd.Parameters.AddWithValue("$item", N(o.Item));
            cmd.Parameters.AddWithValue("$vendor", N(o.Vendor));
            cmd.Parameters.AddWithValue("$qty", o.Qty);
            cmd.Parameters.AddWithValue("$unit", N(o.Unit));
            cmd.Parameters.AddWithValue("$price", (double)o.UnitPrice);
            cmd.Parameters.AddWithValue("$total", (double)o.TotalAmount);
            cmd.Parameters.AddWithValue("$expected", N(o.ExpectedAt));
            cmd.Parameters.AddWithValue("$sent", N(o.SentAt));
            cmd.Parameters.AddWithValue("$returned", N(o.ReturnedAt));
            cmd.Parameters.AddWithValue("$settled", N(o.SettledAt));
            cmd.Parameters.AddWithValue("$cancelat", N(o.CancelAt));
            cmd.Parameters.AddWithValue("$cancelreason", N(o.CancelReason));
            cmd.Parameters.AddWithValue("$status", N(o.Status));
            cmd.Parameters.AddWithValue("$owner", N(o.Owner));
            cmd.Parameters.AddWithValue("$created", N(o.CreatedAt));
            cmd.Parameters.AddWithValue("$note", N(o.Note));
            cmd.Parameters.AddWithValue("$updated", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            cmd.ExecuteNonQuery();

            // 明细为空就到此为止，别去动子表：多行单的单头 unit_price 是 0，
            // 一旦明细被清空、读取时又按单头兜底重建，金额会直接归零，应付台账就少一笔。
            // 只改状态 / 备注的调用点即使没带明细，也应该只更新单头。
            if (o.Lines == null || o.Lines.Count == 0) return;

            // 明细整组替换：同一事务里先删后插，改价、删行、加行都只有一条路，不会留半截
            using (var del = conn.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = "DELETE FROM outsource_lines WHERE out_no = $no";
                del.Parameters.AddWithValue("$no", o.No.Trim());
                del.ExecuteNonQuery();
            }

            int index = 0;
            foreach (var line in o.Lines ?? new List<OutsourceLine>())
            {
                index++;
                if (string.IsNullOrWhiteSpace(line.OutNo)) line.OutNo = o.No.Trim();
                if (line.LineIndex <= 0) line.LineIndex = index;
                using var add = conn.CreateCommand();
                add.Transaction = tx;
                add.CommandText = @"INSERT INTO outsource_lines
                    (out_no, line_index, item, spec, mode, piece_qty, piece_unit,
                     len_cm, wid_cm, bill_qty, bill_unit, unit_price, note, job_line_id)
                    VALUES($no, $index, $item, $spec, $mode, $pieces, $punit,
                           $len, $wid, $bill, $bunit, $price, $note, $jobline)";
                add.Parameters.AddWithValue("$no", line.OutNo);
                add.Parameters.AddWithValue("$index", line.LineIndex);
                add.Parameters.AddWithValue("$jobline", line.JobLineId);
                add.Parameters.AddWithValue("$item", N(line.Item));
                add.Parameters.AddWithValue("$spec", N(line.Spec));
                add.Parameters.AddWithValue("$mode", N(line.Mode));
                add.Parameters.AddWithValue("$pieces", line.PieceQty);
                add.Parameters.AddWithValue("$punit", N(line.PieceUnit));
                add.Parameters.AddWithValue("$len", (double)line.LenCm);
                add.Parameters.AddWithValue("$wid", (double)line.WidCm);
                add.Parameters.AddWithValue("$bill", (double)line.BillQty);
                add.Parameters.AddWithValue("$bunit", N(line.BillUnit));
                add.Parameters.AddWithValue("$price", (double)line.UnitPrice);
                add.Parameters.AddWithValue("$note", N(line.Note));
                add.ExecuteNonQuery();
            }
        }

        /// <summary>读出全部外协明细挂到单头上；没有明细的老单按单头「数量×单价」补一条，金额一分不变。</summary>
        private static void LoadOutsourceLines(ObservableCollection<OutsourceOrder> orders)
        {
            if (orders == null || orders.Count == 0) return;
            var byNo = new Dictionary<string, OutsourceOrder>(StringComparer.OrdinalIgnoreCase);
            foreach (var o in orders)
            {
                o.Lines = new List<OutsourceLine>();
                if (!string.IsNullOrWhiteSpace(o.No) && !byNo.ContainsKey(o.No)) byNo[o.No] = o;
            }

            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"SELECT out_no, line_index, item, spec, mode, piece_qty, piece_unit,
                                           len_cm, wid_cm, bill_qty, bill_unit, unit_price, note, job_line_id
                                    FROM outsource_lines ORDER BY out_no, seq";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    if (!byNo.TryGetValue(Text(r, 0), out var order)) continue;
                    order.Lines.Add(new OutsourceLine
                    {
                        OutNo = Text(r, 0),
                        LineIndex = Int(r, 1),
                        Item = Text(r, 2),
                        Spec = Text(r, 3),
                        Mode = string.IsNullOrWhiteSpace(Text(r, 4)) ? "数量" : Text(r, 4),
                        PieceQty = Int(r, 5),
                        PieceUnit = Text(r, 6),
                        LenCm = Money(r, 7),
                        WidCm = Money(r, 8),
                        BillQty = Money(r, 9),
                        BillUnit = Text(r, 10),
                        UnitPrice = Money(r, 11),
                        Note = Text(r, 12),
                        JobLineId = r.IsDBNull(13) ? 0L : r.GetInt64(13)
                    });
                }
            }
            catch (Exception ex)
            {
                StorageAlert.Report("读取外协明细", ex);
            }

            foreach (var o in orders)
            {
                if (o.Lines.Count > 0) continue;
                string pieceUnit = string.IsNullOrWhiteSpace(o.Unit) ? "件" : o.Unit;
                o.Lines.Add(new OutsourceLine
                {
                    OutNo = o.No,
                    LineIndex = 1,
                    Item = o.Item,
                    Mode = "数量",
                    PieceQty = o.Qty,
                    PieceUnit = pieceUnit,
                    BillQty = o.Qty,
                    BillUnit = pieceUnit,
                    UnitPrice = o.UnitPrice
                });
            }
        }

        private static JobLine ReadLine(SqliteDataReader r)
        {
            return new JobLine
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
                LenCm = Money(r, 16),
                WidCm = Money(r, 17),
                MinPrice = Money(r, 18),
                PieceUnit = NullText(r, 19),
                PricingPlanCode = NullText(r, 20),
                PriceSource = NullText(r, 21),
                PresetJson = NullText(r, 22),
                Requirement = NullText(r, 23),
                LineNote = NullText(r, 24),
                BillUnit = NullText(r, 25)
            };
        }

        private static void BindLine(SqliteCommand cmd, JobLine l)
        {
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
            cmd.Parameters.AddWithValue("$len", (double)l.LenCm);
            cmd.Parameters.AddWithValue("$wid", (double)l.WidCm);
            // 与工单明细一致：开单只填厘米，米与面积在这里换算好落库备用
            cmd.Parameters.AddWithValue("$lenm", (double)l.LenM);
            cmd.Parameters.AddWithValue("$widm", (double)l.WidM);
            cmd.Parameters.AddWithValue("$area", (double)l.AreaM2);
            cmd.Parameters.AddWithValue("$minprice", (double)l.MinPrice);
            cmd.Parameters.AddWithValue("$piece", N(l.PieceUnit));
            cmd.Parameters.AddWithValue("$plan", N(l.PricingPlanCode));
            cmd.Parameters.AddWithValue("$source", N(l.PriceSource));
            cmd.Parameters.AddWithValue("$preset", N(l.PresetJson));
            cmd.Parameters.AddWithValue("$requirement", N(l.Requirement));
            cmd.Parameters.AddWithValue("$linenote", N(l.LineNote));
            cmd.Parameters.AddWithValue("$bill", N(l.PriceUnit));
        }

        public static List<string> QuoteNumbers() =>
            QueryNumbers("SELECT no FROM quotes ORDER BY seq DESC");

        public static List<string> PurchaseNumbers() =>
            QueryNumbers("SELECT no FROM purchase_orders ORDER BY seq DESC");

        public static List<string> OutsourceNumbers() =>
            QueryNumbers("SELECT no FROM outsources ORDER BY seq DESC");

        private static List<string> QueryNumbers(string sql)
        {
            var list = new List<string>();
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = sql;
                using var r = cmd.ExecuteReader();
                while (r.Read()) list.Add(r.GetString(0));
            }
            catch (Exception ex)
            {
                StorageAlert.Report("读取单据号", ex);
            }
            return list;
        }

        private static string GetMeta(SqliteConnection conn, string key)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT value FROM app_meta WHERE key=$k";
            cmd.Parameters.AddWithValue("$k", key);
            return cmd.ExecuteScalar() as string ?? "";
        }

        private static void SetMeta(SqliteConnection conn, SqliteTransaction tx, string key, string value)
        {
            // app_meta 有三套建表语句（SettingsDb 三列无默认值、业务库两列、产品树三列带默认），
            // 谁先建库就决定了表的形状。这里统一补齐 updated_at 并显式写入，
            // 否则全新安装的账套会在写“已迁移”标记时报 NOT NULL constraint failed: app_meta.updated_at，
            // 分类树种子整笔回滚，之后新增主项全部外键失败。
            EnsureMetaUpdatedColumn(conn);

            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT INTO app_meta(key, value, updated_at) VALUES($k, $v, $updated)
                                ON CONFLICT(key) DO UPDATE SET value=excluded.value, updated_at=excluded.updated_at";
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$v", value ?? "");
            cmd.Parameters.AddWithValue("$updated", Now());
            cmd.ExecuteNonQuery();
        }

        /// <summary>老库的 app_meta 可能只有 key/value 两列，补出 updated_at。</summary>
        private static void EnsureMetaUpdatedColumn(SqliteConnection conn)
        {
            bool exists = false;
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "PRAGMA table_info(app_meta)";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    if (string.Equals(r.GetString(1), "updated_at", StringComparison.OrdinalIgnoreCase))
                    {
                        exists = true;
                        break;
                    }
                }
            }

            if (!exists)
                Exec(conn, "ALTER TABLE app_meta ADD COLUMN updated_at TEXT NOT NULL DEFAULT '';");
        }

        private static long Int64(SqliteDataReader r, int i) => r.IsDBNull(i) ? 0L : r.GetInt64(i);
        private static double Number(SqliteDataReader r, int i) =>
            r.IsDBNull(i) ? 0d : Convert.ToDouble(r.GetValue(i), CultureInfo.InvariantCulture);
    }
}
