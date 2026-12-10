using System;
using Microsoft.Data.Sqlite;
using TNYERP.Models;
using TNYERP.Services;

namespace TNYERP.Data
{
    /// <summary>
    /// 作废相关的落库动作（v0.9.39）。单独放一个 partial 文件，避免动 SaveOrderCore 那一大段列序。
    /// </summary>
    public static partial class TnyerpDb
    {
        /// <summary>作废后应收冲平：金额保留、余额归零、状态记「已作废」，财务页仍能查到这笔。</summary>
        public static void VoidReceivable(JobOrder o)
        {
            if (o == null || string.IsNullOrWhiteSpace(o.No)) return;
            try
            {
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = @"UPDATE receivables
                                        SET balance=0, status='已作废', last_note=$note
                                        WHERE no=$no AND direction='应收'";
                    cmd.Parameters.AddWithValue("$note", Services.JobVoid.ReceivableNote(o));
                    cmd.Parameters.AddWithValue("$no", o.No);
                    int hit = cmd.ExecuteNonQuery();
                    if (hit == 0)
                    {
                        var row = new LedgerItem
                        {
                            Date = o.CreatedAt,
                            No = o.No,
                            Partner = o.Customer,
                            Direction = "应收",
                            Amount = o.Amount,
                            Balance = 0m,
                            Due = "",
                            Status = "已作废",
                            LastNote = Services.JobVoid.ReceivableNote(o)
                        };
                        UpsertReceivableCore(conn, tx, row);
                    }
                }
                tx.Commit();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("作废应收 " + o.No, ex);
            }
        }

        /// <summary>反作废：应收按「金额 − 已收」重算，状态回到未收/部分收款/已结。</summary>
        public static void RestoreReceivable(JobOrder o)
        {
            if (o == null || string.IsNullOrWhiteSpace(o.No)) return;
            try
            {
                decimal balance = Math.Max(0m, o.Amount - o.Paid);
                string status = balance <= 0 ? "已结" : (o.Paid > 0 ? "部分收款" : "正常");
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"UPDATE receivables
                                    SET balance=$balance, status=$status, last_note='恢复作废'
                                    WHERE no=$no AND direction='应收'";
                cmd.Parameters.AddWithValue("$balance", (double)balance);
                cmd.Parameters.AddWithValue("$status", status);
                cmd.Parameters.AddWithValue("$no", o.No);
                cmd.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("恢复作废应收 " + o.No, ex);
            }
        }

        /// <summary>作废时把还没发出的外协单一起取消；已经发出的不动（货在外面，得照常回货结算）。</summary>
        public static int CancelPendingOutsources(string jobNo)
        {
            if (string.IsNullOrWhiteSpace(jobNo)) return 0;
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"UPDATE outsources SET status='已取消'
                                    WHERE job_no=$no AND status='待发出'";
                cmd.Parameters.AddWithValue("$no", jobNo);
                return cmd.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("作废取消外协 " + jobNo, ex);
                return 0;
            }
        }

        /// <summary>作废前提醒：这张单还有多少外协在路上（已发出/已回货未结算）。</summary>
        public static int CountLiveOutsources(string jobNo)
        {
            if (string.IsNullOrWhiteSpace(jobNo)) return 0;
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"SELECT COUNT(*) FROM outsources
                                    WHERE job_no=$no AND status IN ('已发出','已回货')";
                cmd.Parameters.AddWithValue("$no", jobNo);
                return Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
            }
            catch (Exception ex)
            {
                StorageAlert.Report("统计外协 " + jobNo, ex);
                return 0;
            }
        }

        /// <summary>只改工单金额（明细重算后回写单头），同时把应收余额按新金额对齐；作废单不碰。</summary>
        public static void UpdateOrderAmount(JobOrder o)
        {
            if (o == null || string.IsNullOrWhiteSpace(o.No)) return;
            try
            {
                decimal balance = Math.Max(0m, o.Amount - o.Paid);
                string status = balance <= 0 ? "已结" : (o.Paid > 0 ? "部分收款" : "正常");
                using var conn = Open();
                using var tx = conn.BeginTransaction();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = "UPDATE job_orders SET amount=$amount, updated_at=$at WHERE no=$no";
                    cmd.Parameters.AddWithValue("$amount", (double)o.Amount);
                    cmd.Parameters.AddWithValue("$at", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                    cmd.Parameters.AddWithValue("$no", o.No);
                    cmd.ExecuteNonQuery();
                }
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = @"UPDATE receivables SET amount=$amount, balance=$balance, status=$status
                                        WHERE no=$no AND direction='应收' AND status<>'已作废'";
                    cmd.Parameters.AddWithValue("$amount", (double)o.Amount);
                    cmd.Parameters.AddWithValue("$balance", (double)balance);
                    cmd.Parameters.AddWithValue("$status", status);
                    cmd.Parameters.AddWithValue("$no", o.No);
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("回写工单金额 " + o.No, ex);
            }
        }

        /// <summary>报价单头金额回写（明细重算后用），不动明细。</summary>
        public static void UpdateQuoteAmount(string no, decimal amount)
        {
            if (string.IsNullOrWhiteSpace(no)) return;
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "UPDATE quotes SET amount=$amount WHERE no=$no";
                cmd.Parameters.AddWithValue("$amount", (double)amount);
                cmd.Parameters.AddWithValue("$no", no);
                cmd.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                StorageAlert.Report("回写报价金额 " + no, ex);
            }
        }
    }
}