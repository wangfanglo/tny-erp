using Microsoft.Data.Sqlite;

namespace TNYERP.Data
{
    /// <summary>
    /// 演示数据维护（v0.9.40）：把业务表整批清空，供 DemoSeed 重新按现行算法录一批单。
    /// 只动业务流水，不动主数据（客户、项目产品、字典、员工、参数、编号规则）。
    /// </summary>
    public static partial class TnyerpDb
    {
        /// <summary>清空工单 / 报价 / 外协 / 收付款流水与台账，流水号归零。</summary>
        public static void WipeBusiness()
        {
            using var conn = Open();
            using var tx = conn.BeginTransaction();

            string[] tables =
            {
                "job_lines", "job_orders",
                "quote_lines", "quotes",
                "outsources",
                "payment_records",
                "receivables"
            };
            foreach (var t in tables)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM " + t + ";";
                cmd.ExecuteNonQuery();
            }

            using (var seq = conn.CreateCommand())
            {
                seq.Transaction = tx;
                seq.CommandText = "DELETE FROM sqlite_sequence WHERE name IN ('job_lines','job_orders','quote_lines','quotes','outsources','receivables');";
                seq.ExecuteNonQuery();
            }

            // 客户累计消费跟着归零：重新开单时会一笔笔重新累加，否则老账叠新账
            using (var spend = conn.CreateCommand())
            {
                spend.Transaction = tx;
                spend.CommandText = "UPDATE customers SET spend=0, last_order='', last_order_at='';";
                spend.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }
}