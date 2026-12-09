using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Data.Sqlite;
using TNYERP.Models;
using TNYERP.Services;

namespace TNYERP.Data
{
    /// <summary>
    /// 项目产品的分类树落库：一级业务分类 + 二级经营主项。
    /// 三级产品仍由 price_items 承载；分类与主项只保存名称和排序，不复制产品数量。
    /// </summary>
    public static partial class TnyerpDb
    {
        private const string ProductTreeSchema = @"
CREATE TABLE IF NOT EXISTS app_meta (
  key   TEXT PRIMARY KEY,
  value TEXT NOT NULL DEFAULT '',
  updated_at TEXT NOT NULL DEFAULT ''
);

CREATE TABLE IF NOT EXISTS product_categories (
  key        TEXT PRIMARY KEY,
  name       TEXT NOT NULL,
  hint       TEXT,
  sort       INTEGER NOT NULL DEFAULT 0,
  updated_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS product_main_items (
  id           INTEGER PRIMARY KEY AUTOINCREMENT,
  category_key TEXT NOT NULL,
  name         TEXT NOT NULL COLLATE NOCASE,
  sort         INTEGER NOT NULL DEFAULT 0,
  updated_at   TEXT NOT NULL,
  UNIQUE(category_key, name),
  FOREIGN KEY(category_key) REFERENCES product_categories(key) ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS ix_product_main_category ON product_main_items(category_key, sort);
";

        public static void EnsureProductTreeSchema()
        {
            using var conn = Open();
            Exec(conn, ProductTreeSchema);
        }

        /// <summary>老库的 price_items 没有 main_item_id 时补列。</summary>
        public static void EnsurePriceMainItemColumn()
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA table_info(price_items)";
            using var r = cmd.ExecuteReader();
            bool exists = false;
            while (r.Read())
            {
                if (string.Equals(r.GetString(1), "main_item_id", StringComparison.OrdinalIgnoreCase))
                {
                    exists = true;
                    break;
                }
            }
            r.Close();
            if (!exists)
                Exec(conn, "ALTER TABLE price_items ADD COLUMN main_item_id INTEGER NOT NULL DEFAULT 0;");

            // 算法（数量 / 面积 / 长度）与实物单位分开存：单位=张 也可以按面积计价
            EnsureColumn(conn, "price_items", "algorithm", "TEXT");
            Exec(conn, @"UPDATE price_items SET algorithm = CASE
                    WHEN unit IN ('㎡','m²') THEN '面积'
                    WHEN unit IN ('m','米') THEN '长度'
                    ELSE '数量' END
                WHERE algorithm IS NULL OR TRIM(algorithm) = '';");
        }

        private static void EnsureColumn(SqliteConnection conn, string table, string column, string type)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA table_info(" + table + ")";
            using var r = cmd.ExecuteReader();
            bool exists = false;
            while (r.Read())
            {
                if (string.Equals(r.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                {
                    exists = true;
                    break;
                }
            }
            r.Close();
            if (!exists)
                Exec(conn, "ALTER TABLE " + table + " ADD COLUMN " + column + " " + type + ";");
        }

        public static bool ProductTreeSeeded()
        {
            EnsureProductTreeSchema();
            using var conn = Open();
            return GetMeta(conn, "product_tree_seeded") == "1";
        }

        /// <summary>首次迁移：把旧 JSON / 默认分类树写入 SQLite，并打迁移标记。</summary>
        public static bool SeedProductTree(IEnumerable<ProductCategory> categories,
            IEnumerable<ProductMainItem> mainItems)
        {
            try
            {
                EnsureProductTreeSchema();
                using var conn = Open();
                using var tx = conn.BeginTransaction();

                ExecTx(conn, tx, "DELETE FROM product_main_items; DELETE FROM product_categories;");

                int sort = 0;
                var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var category in categories ?? Array.Empty<ProductCategory>())
                {
                    string key = (category.Key ?? "").Trim();
                    string name = (category.Name ?? "").Trim();
                    if (key.Length == 0 || name.Length == 0 || !keys.Add(key)) continue;

                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = @"INSERT INTO product_categories(key, name, hint, sort, updated_at)
                                        VALUES($key, $name, $hint, $sort, $updated)";
                    cmd.Parameters.AddWithValue("$key", key);
                    cmd.Parameters.AddWithValue("$name", name);
                    cmd.Parameters.AddWithValue("$hint", (category.Hint ?? "").Trim());
                    cmd.Parameters.AddWithValue("$sort", sort++);
                    cmd.Parameters.AddWithValue("$updated", Now());
                    cmd.ExecuteNonQuery();
                }

                int mainSort = 0;
                foreach (var item in mainItems ?? Array.Empty<ProductMainItem>())
                {
                    string key = (item.CategoryKey ?? "").Trim();
                    string name = (item.Name ?? "").Trim();
                    if (key.Length == 0 || name.Length == 0 || !keys.Contains(key)) continue;

                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = @"INSERT OR IGNORE INTO product_main_items(category_key, name, sort, updated_at)
                                        VALUES($key, $name, $sort, $updated)";
                    cmd.Parameters.AddWithValue("$key", key);
                    cmd.Parameters.AddWithValue("$name", name);
                    cmd.Parameters.AddWithValue("$sort", mainSort++);
                    cmd.Parameters.AddWithValue("$updated", Now());
                    cmd.ExecuteNonQuery();
                }

                SetMeta(conn, tx, "product_tree_seeded", "1");
                tx.Commit();
                return true;
            }
            catch (Exception ex)
            {
                StorageAlert.Report("迁移项目产品分类树", ex);
                return false;
            }
        }

        public static List<ProductCategory> LoadProductCategories()
        {
            var list = new List<ProductCategory>();
            EnsureProductTreeSchema();
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT key, name, hint FROM product_categories ORDER BY sort, rowid";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new ProductCategory
                {
                    Key = Text(r, 0),
                    Name = Text(r, 1),
                    Hint = Text(r, 2)
                });
            }
            return list;
        }

        public static List<ProductMainItem> LoadProductMainItems()
        {
            var list = new List<ProductMainItem>();
            EnsureProductTreeSchema();
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, category_key, name FROM product_main_items ORDER BY sort, id";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new ProductMainItem
                {
                    Id = Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture),
                    CategoryKey = Text(r, 1),
                    Name = Text(r, 2)
                });
            }
            return list;
        }

        public static bool InsertProductCategory(string key, string name, string hint)
        {
            try
            {
                EnsureProductTreeSchema();
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"INSERT INTO product_categories(key, name, hint, sort, updated_at)
                                    VALUES($key, $name, $hint,
                                           (SELECT COALESCE(MAX(sort), -1) + 1 FROM product_categories),
                                           $updated)";
                cmd.Parameters.AddWithValue("$key", key);
                cmd.Parameters.AddWithValue("$name", name);
                cmd.Parameters.AddWithValue("$hint", hint ?? "");
                cmd.Parameters.AddWithValue("$updated", Now());
                cmd.ExecuteNonQuery();
                return true;
            }
            catch (Exception ex)
            {
                StorageAlert.Report("新增项目产品分类 " + name, ex);
                return false;
            }
        }

        /// <summary>重命名一级业务分类，并同步价目行上冗余的分类名称。</summary>
        public static bool RenameProductCategory(string key, string newName)
        {
            newName = (newName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(key) || newName.Length == 0) return false;
            try
            {
                EnsureProductTreeSchema();
                using var conn = Open();
                using var tx = conn.BeginTransaction();

                using (var dup = conn.CreateCommand())
                {
                    dup.Transaction = tx;
                    dup.CommandText = "SELECT COUNT(1) FROM product_categories WHERE name=$name COLLATE NOCASE AND key<>$key";
                    dup.Parameters.AddWithValue("$name", newName);
                    dup.Parameters.AddWithValue("$key", key);
                    if (Convert.ToInt64(dup.ExecuteScalar() ?? 0L) > 0) return false;
                }

                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = "UPDATE product_categories SET name=$name, updated_at=$updated WHERE key=$key";
                    cmd.Parameters.AddWithValue("$name", newName);
                    cmd.Parameters.AddWithValue("$updated", Now());
                    cmd.Parameters.AddWithValue("$key", key);
                    if (cmd.ExecuteNonQuery() <= 0) return false;
                }

                using (var sync = conn.CreateCommand())
                {
                    sync.Transaction = tx;
                    sync.CommandText = "UPDATE price_items SET category_name=$name WHERE category_key=$key";
                    sync.Parameters.AddWithValue("$name", newName);
                    sync.Parameters.AddWithValue("$key", key);
                    sync.ExecuteNonQuery();
                }

                tx.Commit();
                return true;
            }
            catch (Exception ex)
            {
                StorageAlert.Report("重命名项目产品分类 " + key, ex);
                return false;
            }
        }

        public static bool DeleteProductCategory(string key)
        {
            try
            {
                EnsureProductTreeSchema();
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                using var main = conn.CreateCommand();
                main.Transaction = tx;
                main.CommandText = "DELETE FROM product_main_items WHERE category_key=$key";
                main.Parameters.AddWithValue("$key", key);
                main.ExecuteNonQuery();

                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM product_categories WHERE key=$key";
                cmd.Parameters.AddWithValue("$key", key);
                int affected = cmd.ExecuteNonQuery();
                tx.Commit();
                return affected > 0;
            }
            catch (Exception ex)
            {
                StorageAlert.Report("删除项目产品分类 " + key, ex);
                return false;
            }
        }

        public static long InsertProductMainItem(string categoryKey, string name)
        {
            try
            {
                EnsureProductTreeSchema();
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                long id = InsertMainItemCore(conn, tx, categoryKey, name);
                tx.Commit();
                return id;
            }
            catch (Exception ex)
            {
                StorageAlert.Report("新增项目产品主项 " + name, ex);
                return 0;
            }
        }

        /// <summary>
        /// 把所有价目行引用的“分类 + 主项”固化为二级主项，并回填 price_items.main_item_id。
        /// 首次迁移和后续启动都幂等执行，旧数据中由价目推导出来的二级也能拿到稳定 ID。
        /// </summary>
        public static void SyncProductMainItemsFromPrices()
        {
            try
            {
                EnsureProductTreeSchema();
                EnsurePriceMainItemColumn();
                using var conn = Open();
                using var tx = conn.BeginTransaction();

                var pairs = new List<(string CategoryKey, string Name)>();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = @"SELECT DISTINCT category_key, item FROM price_items
                                        WHERE COALESCE(category_key, '') <> '' AND COALESCE(item, '') <> ''";
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                        pairs.Add((Text(r, 0), Text(r, 1)));
                }
                foreach (var pair in pairs)
                    InsertMainItemCore(conn, tx, pair.CategoryKey, pair.Name);

                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = @"UPDATE price_items
                                        SET main_item_id = COALESCE((
                                            SELECT m.id FROM product_main_items m
                                            WHERE m.category_key = price_items.category_key
                                              AND m.name = price_items.item COLLATE NOCASE
                                            LIMIT 1), 0)
                                        WHERE COALESCE(category_key, '') <> ''
                                          AND COALESCE(item, '') <> ''";
                    cmd.ExecuteNonQuery();
                }

                tx.Commit();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("同步价目主项 ID", ex);
            }
        }

        /// <summary>按稳定 ID 重命名二级主项，并同步价目行上的冗余名称。</summary>
        public static bool RenameProductMainItem(long mainItemId, string newName)
        {
            newName = (newName ?? "").Trim();
            if (mainItemId <= 0 || newName.Length == 0) return false;
            try
            {
                EnsureProductTreeSchema();
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = "UPDATE product_main_items SET name=$name, updated_at=$updated WHERE id=$id";
                    cmd.Parameters.AddWithValue("$name", newName);
                    cmd.Parameters.AddWithValue("$updated", Now());
                    cmd.Parameters.AddWithValue("$id", mainItemId);
                    if (cmd.ExecuteNonQuery() == 0) return false;
                }
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = "UPDATE price_items SET item=$name, updated_at=$updated WHERE main_item_id=$id";
                    cmd.Parameters.AddWithValue("$name", newName);
                    cmd.Parameters.AddWithValue("$updated", Now());
                    cmd.Parameters.AddWithValue("$id", mainItemId);
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
                return true;
            }
            catch (Exception ex)
            {
                StorageAlert.Report("重命名项目产品主项 " + mainItemId, ex);
                return false;
            }
        }

        private static long InsertMainItemCore(SqliteConnection conn, SqliteTransaction tx,
            string categoryKey, string name)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"INSERT OR IGNORE INTO product_main_items(category_key, name, sort, updated_at)
                                VALUES($key, $name,
                                       (SELECT COALESCE(MAX(sort), -1) + 1 FROM product_main_items
                                        WHERE category_key=$key),
                                       $updated)";
            cmd.Parameters.AddWithValue("$key", categoryKey);
            cmd.Parameters.AddWithValue("$name", name);
            cmd.Parameters.AddWithValue("$updated", Now());
            int changed = cmd.ExecuteNonQuery();
            if (changed > 0)
            {
                using var idCmd = conn.CreateCommand();
                idCmd.Transaction = tx;
                idCmd.CommandText = "SELECT last_insert_rowid()";
                return Convert.ToInt64(idCmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            using var findCmd = conn.CreateCommand();
            findCmd.Transaction = tx;
            findCmd.CommandText = @"SELECT id FROM product_main_items
                                    WHERE category_key=$key AND name=$name LIMIT 1";
            findCmd.Parameters.AddWithValue("$key", categoryKey);
            findCmd.Parameters.AddWithValue("$name", name);
            return Convert.ToInt64(findCmd.ExecuteScalar() ?? 0L, CultureInfo.InvariantCulture);
        }

        public static bool DeleteProductMainItem(string categoryKey, string name)
        {
            try
            {
                EnsureProductTreeSchema();
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "DELETE FROM product_main_items WHERE category_key=$key AND name=$name";
                cmd.Parameters.AddWithValue("$key", categoryKey);
                cmd.Parameters.AddWithValue("$name", name);
                return cmd.ExecuteNonQuery() > 0;
            }
            catch (Exception ex)
            {
                StorageAlert.Report("删除项目产品主项 " + name, ex);
                return false;
            }
        }

        private static void ExecTx(SqliteConnection conn, SqliteTransaction tx, string sql)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        private static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    }
}
