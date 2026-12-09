using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Data.Sqlite;
using TNYERP.Models;
using TNYERP.Services;

namespace TNYERP.Data
{
    /// <summary>
    /// 客户分组与协议价（v0.9.45）。
    /// 分组只回答「这家客户按哪份价走」，与按消费金额算的客户分级（高价值/普通/沉睡）无关；
    /// 协议价挂在分组或客户上，取价优先级见 Services\AgreementPrice.cs。
    /// </summary>
    public static partial class TnyerpDb
    {
        // ───────────── 客户分组 ─────────────

        /// <summary>读全部分组，顺带把组内客户数带上（计数在 SQL 里算，页面不用二次遍历）。</summary>
        public static List<CustomerGroup> LoadCustomerGroups()
        {
            var list = new List<CustomerGroup>();
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"SELECT g.name, COALESCE(g.note, ''), COALESCE(g.created_at, ''),
                                           (SELECT COUNT(1) FROM customers c
                                             WHERE lower(COALESCE(c.group_name, '')) = lower(g.name))
                                    FROM customer_groups g
                                    ORDER BY g.name";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    list.Add(new CustomerGroup
                    {
                        Name = Text(r, 0),
                        Note = Text(r, 1),
                        CustomerCount = Int(r, 3)
                    });
                }
            }
            catch (Exception ex)
            {
                StorageAlert.Report("读取客户分组", ex);
            }
            return list;
        }

        /// <summary>新增或改名分组；改名时把组内客户的 group_name 一起迁走，协议价也跟着改归属。</summary>
        public static bool SaveCustomerGroup(CustomerGroup group, string oldName = null)
        {
            if (group == null || string.IsNullOrWhiteSpace(group.Name)) return false;
            string name = group.Name.Trim();
            string previous = string.IsNullOrWhiteSpace(oldName) ? name : oldName.Trim();

            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();

                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = @"INSERT INTO customer_groups(name, note, created_at)
                                        VALUES($name, $note, $created)
                                        ON CONFLICT(name) DO UPDATE SET note=excluded.note";
                    cmd.Parameters.AddWithValue("$name", name);
                    cmd.Parameters.AddWithValue("$note", N(group.Note));
                    cmd.Parameters.AddWithValue("$created", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                    cmd.ExecuteNonQuery();
                }

                if (!string.Equals(name, previous, StringComparison.OrdinalIgnoreCase))
                {
                    using (var move = conn.CreateCommand())
                    {
                        move.Transaction = tx;
                        move.CommandText = "UPDATE customers SET group_name=$new WHERE lower(COALESCE(group_name,''))=lower($old)";
                        move.Parameters.AddWithValue("$new", name);
                        move.Parameters.AddWithValue("$old", previous);
                        move.ExecuteNonQuery();
                    }
                    using (var move = conn.CreateCommand())
                    {
                        move.Transaction = tx;
                        move.CommandText = @"UPDATE price_agreements SET owner=$new
                                             WHERE owner_type='分组' AND lower(owner)=lower($old)";
                        move.Parameters.AddWithValue("$new", name);
                        move.Parameters.AddWithValue("$old", previous);
                        move.ExecuteNonQuery();
                    }
                    using (var drop = conn.CreateCommand())
                    {
                        drop.Transaction = tx;
                        drop.CommandText = "DELETE FROM customer_groups WHERE lower(name)=lower($old)";
                        drop.Parameters.AddWithValue("$old", previous);
                        drop.ExecuteNonQuery();
                    }
                }

                tx.Commit();
                return true;
            }
            catch (Exception ex)
            {
                StorageAlert.Report("保存客户分组 " + name, ex);
                return false;
            }
        }

        /// <summary>删分组：组内客户退回「不分组」，分组协议价一并清掉（客户级协议价不受影响）。</summary>
        public static bool DeleteCustomerGroup(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                foreach (string sql in new[]
                {
                    "UPDATE customers SET group_name='' WHERE lower(COALESCE(group_name,''))=lower($name)",
                    "DELETE FROM price_agreements WHERE owner_type='分组' AND lower(owner)=lower($name)",
                    "DELETE FROM customer_groups WHERE lower(name)=lower($name)"
                })
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = sql;
                    cmd.Parameters.AddWithValue("$name", name.Trim());
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
                return true;
            }
            catch (Exception ex)
            {
                StorageAlert.Report("删除客户分组 " + name, ex);
                return false;
            }
        }

        // ───────────── 协议价 ─────────────

        /// <summary>读协议价；ownerType / owner 传空就是全读（客户页只读自己+自己分组的）。</summary>
        public static List<PriceAgreement> LoadAgreements(string ownerType = null, string owner = null)
        {
            var list = new List<PriceAgreement>();
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"SELECT id, owner_type, owner, item, COALESCE(spec,''), unit,
                                           price, COALESCE(note,''), COALESCE(updated_at,''),
                                           COALESCE(valid_from,''), COALESCE(valid_until,'')
                                    FROM price_agreements";
                var where = new List<string>();
                if (!string.IsNullOrWhiteSpace(ownerType))
                {
                    where.Add("owner_type=$type");
                    cmd.Parameters.AddWithValue("$type", ownerType.Trim());
                }
                if (!string.IsNullOrWhiteSpace(owner))
                {
                    where.Add("lower(owner)=lower($owner)");
                    cmd.Parameters.AddWithValue("$owner", owner.Trim());
                }
                if (where.Count > 0) cmd.CommandText += " WHERE " + string.Join(" AND ", where);
                cmd.CommandText += " ORDER BY owner_type, owner, item, spec";

                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    list.Add(new PriceAgreement
                    {
                        Id = r.IsDBNull(0) ? 0 : Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture),
                        OwnerType = Text(r, 1),
                        Owner = Text(r, 2),
                        Item = Text(r, 3),
                        Spec = Text(r, 4),
                        Unit = Text(r, 5),
                        Price = Money(r, 6),
                        Note = Text(r, 7),
                        UpdatedAt = Text(r, 8),
                        ValidFrom = Text(r, 9),
                        ValidUntil = Text(r, 10)
                    });
                }
            }
            catch (Exception ex)
            {
                StorageAlert.Report("读取协议价", ex);
            }
            return list;
        }

        /// <summary>按「归属 + 项目 + 规格 + 单位」upsert 一行协议价。</summary>
        public static bool SaveAgreement(PriceAgreement a)
        {
            if (a == null || string.IsNullOrWhiteSpace(a.Owner) || string.IsNullOrWhiteSpace(a.Item)) return false;
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"INSERT INTO price_agreements(owner_type, owner, item, spec, unit, price, note,
                                                        valid_from, valid_until, created_at, updated_at)
                                    VALUES($type, $owner, $item, $spec, $unit, $price, $note,
                                           $from, $until, $created, $updated)
                                    ON CONFLICT(owner_type, owner, item, spec, unit) DO UPDATE SET
                                     price=excluded.price, note=excluded.note,
                                     valid_from=excluded.valid_from, valid_until=excluded.valid_until,
                                     updated_at=excluded.updated_at";
                cmd.Parameters.AddWithValue("$type", string.IsNullOrWhiteSpace(a.OwnerType) ? PriceAgreement.OwnerCustomer : a.OwnerType);
                cmd.Parameters.AddWithValue("$owner", a.Owner.Trim());
                cmd.Parameters.AddWithValue("$item", a.Item.Trim());
                cmd.Parameters.AddWithValue("$spec", (a.Spec ?? "").Trim());
                cmd.Parameters.AddWithValue("$unit", string.IsNullOrWhiteSpace(a.Unit) ? "㎡" : a.Unit.Trim());
                cmd.Parameters.AddWithValue("$price", (double)a.Price);
                cmd.Parameters.AddWithValue("$note", N(a.Note));
                cmd.Parameters.AddWithValue("$from", N((a.ValidFrom ?? "").Trim()));
                cmd.Parameters.AddWithValue("$until", N((a.ValidUntil ?? "").Trim()));
                string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                cmd.Parameters.AddWithValue("$created", now);
                cmd.Parameters.AddWithValue("$updated", now);
                return cmd.ExecuteNonQuery() > 0;
            }
            catch (Exception ex)
            {
                StorageAlert.Report("保存协议价 " + a.Owner + " / " + a.Item, ex);
                return false;
            }
        }

        public static bool DeleteAgreement(long id)
        {
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "DELETE FROM price_agreements WHERE id=$id";
                cmd.Parameters.AddWithValue("$id", id);
                return cmd.ExecuteNonQuery() > 0;
            }
            catch (Exception ex)
            {
                StorageAlert.Report("删除协议价 id=" + id, ex);
                return false;
            }
        }

        /// <summary>某家客户的应收未收合计（台账里 direction='应收' 的未收余额）。</summary>
        public static decimal LoadCustomerUnpaid(string customerName)
        {
            if (string.IsNullOrWhiteSpace(customerName)) return 0m;
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"SELECT COALESCE(SUM(balance), 0) FROM receivables
                                    WHERE direction='应收' AND lower(partner)=lower($name)";
                cmd.Parameters.AddWithValue("$name", customerName.Trim());
                object v = cmd.ExecuteScalar();
                return v == null || v is DBNull ? 0m : (decimal)Convert.ToDouble(v, CultureInfo.InvariantCulture);
            }
            catch (Exception ex)
            {
                StorageAlert.Report("统计客户未收 " + customerName, ex);
                return 0m;
            }
        }

        /// <summary>这家客户最近几笔收款流水（跨单据，按时间倒序）。</summary>
        public static List<PaymentRecord> LoadPaymentsByCustomer(string customerName, int limit = 6)
        {
            var list = new List<PaymentRecord>();
            if (string.IsNullOrWhiteSpace(customerName)) return list;
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"SELECT p.order_no, p.amount, COALESCE(p.method,''), COALESCE(p.at,''), COALESCE(p.note,'')
                                    FROM payment_records p
                                    JOIN job_orders o ON o.no = p.order_no
                                    WHERE lower(o.customer)=lower($name)
                                    ORDER BY p.at DESC, p.rowid DESC LIMIT $lim";
                cmd.Parameters.AddWithValue("$name", customerName.Trim());
                cmd.Parameters.AddWithValue("$lim", limit);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    list.Add(new PaymentRecord
                    {
                        OrderNo = r.GetString(0),
                        Amount = (decimal)r.GetDouble(1),
                        Method = r.GetString(2),
                        At = r.GetString(3),
                        Note = r.GetString(4)
                    });
                }
            }
            catch (Exception ex)
            {
                StorageAlert.Report("读取客户收款流水 " + customerName, ex);
            }
            return list;
        }

        /// <summary>这家客户最近几单（不含作废）。</summary>
        public static List<JobOrder> LoadOrdersOfCustomer(string customerName, int limit = 5)
        {
            var list = new List<JobOrder>();
            if (string.IsNullOrWhiteSpace(customerName)) return list;
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"SELECT no, item, spec, qty, unit, amount, paid, status, created_at
                                    FROM job_orders
                                    WHERE lower(customer)=lower($name)
                                      AND COALESCE(status,'') <> '已作废'
                                    ORDER BY seq DESC LIMIT $lim";
                cmd.Parameters.AddWithValue("$name", customerName.Trim());
                cmd.Parameters.AddWithValue("$lim", limit);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    list.Add(new JobOrder
                    {
                        No = Text(r, 0),
                        Item = Text(r, 1),
                        Spec = Text(r, 2),
                        Qty = r.IsDBNull(3) ? 0 : (int)Math.Round(r.GetDouble(3)),
                        Unit = Text(r, 4),
                        Amount = Money(r, 5),
                        Paid = Money(r, 6),
                        Status = Text(r, 7),
                        CreatedAt = Text(r, 8)
                    });
                }
            }
            catch (Exception ex)
            {
                StorageAlert.Report("读取客户近单 " + customerName, ex);
            }
            return list;
        }
    }
}