using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace TNYERP.Models
{
    /// <summary>员工账号。角色用显示名存，和标题栏角色下拉保持同一套叫法。</summary>
    public class Employee
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; }
        public string Role { get; set; }          // 管理员 / 前台收银 / 车间生产 / 财务
        public string Phone { get; set; }
        public bool Active { get; set; } = true;
        public string Joined { get; set; } = DateTime.Now.ToString("yyyy-MM-dd");

        /// <summary>登录密码的 PBKDF2 哈希与随机盐；空表示尚未设置密码。</summary>
        public string PasswordHash { get; set; } = "";
        public string PasswordSalt { get; set; } = "";

        /// <summary>系统默认管理员：固定最高权限，不可删除。</summary>
        public bool IsAdmin { get; set; }

        [JsonIgnore] public bool HasPassword =>
            !string.IsNullOrWhiteSpace(PasswordHash) && !string.IsNullOrWhiteSpace(PasswordSalt);
        [JsonIgnore] public string PasswordText => HasPassword ? "已设置" : "未设置";
        [JsonIgnore] public string StatusText => Active ? "在职" : "停用";
        [JsonIgnore] public string Initial => string.IsNullOrEmpty(Name) ? "员" : Name.Substring(0, 1);
        [JsonIgnore] public string RoleText => IsAdmin || Role == "店长" || Role == "管理员" ? "管理员" : Role;

        /// <summary>登录下拉里跟在姓名后的角色；管理员这种「姓名＝角色」的情况就不再重复一遍。</summary>
        [JsonIgnore] public string RoleHint =>
            string.Equals((Name ?? "").Trim(), RoleText, StringComparison.Ordinal) ? "" : RoleText;
        [JsonIgnore] public bool CanDelete => !IsAdmin;
        [JsonIgnore] public string DeleteHint => IsAdmin ? "系统默认管理员，最高权限，不可删除" : "删除员工";
    }

    /// <summary>操作日志：所有关键动作统一落这里，设置页可按模块/关键词过滤并导出。</summary>
    public class AuditEntry
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public DateTime At { get; set; } = DateTime.Now;
        public string Actor { get; set; }             // 操作人
        public string Role { get; set; }              // 角色
        public string Module { get; set; }            // 工单 / 收银 / 库存 / 财务 / 设置 …
        public string Action { get; set; }            // 开单 / 收款 / 打印 / 修改权限 …
        public string Target { get; set; }            // 对象（工单号、员工名、模板名…）
        public string Detail { get; set; }            // 明细

        public string TimeText => At.ToString("MM-dd HH:mm:ss");
        public string ActorText => string.IsNullOrEmpty(Role) ? Actor : Actor + " · " + Role;
        public string Summary => string.IsNullOrEmpty(Target) ? (Detail ?? "") : Target + " · " + Detail;
        public string SearchText => (Actor + " " + Role + " " + Module + " " + Action + " " + Target + " " + Detail).ToLowerInvariant();
    }

    /// <summary>打印模板：小票 / 送货单 / 取件通知共用一套店铺抬头。</summary>
    public class PrintTemplate
    {
        public string ShopName { get; set; } = "特能印 · 图文快印";
        public string ShopLine { get; set; } = "总店 0731-2xxxxxxx · 炎陵县解放路 88 号";
        public string ReceiptThanks { get; set; } = "谢谢惠顾 · 凭单号取件";
        public string ReceiptFooter { get; set; } = "报价以小票为准 · 未含运费";
        public string DeliveryTerms { get; set; } = "备注：如数量、规格与订单不符，请当场提出；签收后视为验收合格。";
        public string DeliveryFooter { get; set; } = "本单为 TNYERP 框架演示样式 · 实际印刷一式两联（客户联 / 存根联）";
        public string PickupMessage { get; set; } =
            "您好，{客户}：您的「{项目}」已制作完成，请凭单号 {单号} 到店取件。\r\n地址：{地址}\r\n请于 {保留天数} 天内取件，超期代为保管。";
    }

    /// <summary>经营参数：开单默认值与加急规则。</summary>
    public class ShopOptions
    {
        public decimal RushRate { get; set; } = 30m;       // 加急附加费 %
        public decimal DefaultDeposit { get; set; } = 500m; // 开单默认定金
        public int LeadHours { get; set; } = 8;            // 默认交期（小时）
        public int PickupDays { get; set; } = 30;          // 取件保留天数
        public bool DemoMode { get; set; }                  // 演示种子开关；默认关闭 = 空白账套
    }
}
