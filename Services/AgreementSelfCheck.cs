using System;
using System.Linq;
using TNYERP.Data;
using TNYERP.Models;

namespace TNYERP.Services
{
    /// <summary>
    /// 协议价自检（只在 --shot 离屏跑，不参与正常流程）：
    /// 客户改名必须把 price_agreements.owner 一起带走，否则专属价会变成没人认领的孤儿。
    /// 做法：借一个真实客户，加一条临时专属价 → 改名 → 核对 → 改回 → 删临时价，全程可回滚。
    /// </summary>
    public static class AgreementSelfCheck
    {
        public static string RenameSyncProof()
        {
            var customers = TnyerpDb.LoadCustomers();
            var target = customers.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c.Name));
            if (target == null) return "RENAME-SYNC: 库里没有客户，跳过";

            string oldName = target.Name;
            string newName = oldName + "-自检";
            string item = "自检专用项-" + DateTime.Now.ToString("HHmmss");
            long id = 0;
            var steps = new System.Collections.Generic.List<string>();
            try
            {
                var probe = new PriceAgreement
                {
                    OwnerType = PriceAgreement.OwnerCustomer,
                    Owner = oldName,
                    Item = item,
                    Spec = "",
                    Unit = "张",
                    Price = 9.99m,
                    Note = "改名同步自检，跑完即删"
                };
                if (!TnyerpDb.SaveAgreement(probe)) return "RENAME-SYNC: 临时协议价没写进去，跳过";
                id = TnyerpDb.LoadAgreements(PriceAgreement.OwnerCustomer, oldName)
                    .FirstOrDefault(a => a.Item == item)?.Id ?? 0;

                var copy = customers.First(c => c.Name == oldName);
                copy.Name = newName;
                if (!TnyerpDb.UpdateCustomer(copy, oldName)) return "RENAME-SYNC: 改名失败";

                bool moved = TnyerpDb.LoadAgreements(PriceAgreement.OwnerCustomer, newName).Any(a => a.Item == item);
                steps.Add("改名后专属价跟到新名=" + (moved ? "是" : "否"));
                bool orphan = TnyerpDb.LoadAgreements(PriceAgreement.OwnerCustomer, oldName).Any(a => a.Item == item);
                steps.Add("旧名下残留=" + (orphan ? "是" : "否"));
                return "RENAME-SYNC " + (moved && !orphan ? "通过" : "失败") + " ｜ " + string.Join(" ｜ ", steps);
            }
            finally
            {
                // 原样退回：客户名改回去，临时协议价删掉
                try
                {
                    var back = TnyerpDb.LoadCustomers().FirstOrDefault(c => c.Name == newName);
                    if (back != null)
                    {
                        back.Name = oldName;
                        TnyerpDb.UpdateCustomer(back, newName);
                    }
                    if (id > 0) TnyerpDb.DeleteAgreement(id);
                }
                catch (Exception ex)
                {
                    MainWindow.Log("RENAME-SYNC 回滚异常: " + ex.Message);
                }
            }
        }
    }
}