using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Linq;
using TNYERP.Data;

namespace TNYERP.Services
{
    /// <summary>权限矩阵里的一行。</summary>
    public sealed class PermissionInfo
    {
        public string Key { get; set; }
        public string Name { get; set; }
        public string Group { get; set; }
    }

    /// <summary>
    /// 操作级权限：导航级（哪页能进）在 MainWindow.ApplyRole 里管，
    /// 这里管页内按钮（打印、收款、请购、结账…）。
    /// 默认表可被设置页的「角色权限矩阵」覆盖，规则落 data\tnyerp.db；旧 permissions.json 只首次导入。
    /// </summary>
    public static class Perm
    {
        public const string Manager = "manager";
        public const string Cashier = "cashier";
        public const string Workshop = "workshop";
        public const string Finance = "finance";

        public static readonly string[] RoleOrder = { Manager, Cashier, Workshop, Finance };

        /// <summary>角色变了 → 页面重新求值按钮状态。</summary>
        public static event Action Changed;
        /// <summary>权限矩阵被编辑 / 恢复默认 → 让主窗体重算导航与按钮。</summary>
        public static event Action PolicyChanged;

        private static string _role = Manager;
        public static string Role => _role;

        public static string RoleName => RoleLabel(_role);

        public static string RoleLabel(string role) => role switch
        {
            Cashier => "前台收银",
            Workshop => "车间生产",
            Finance => "财务",
            _ => "管理员"
        };

        /// <summary>把标题栏下拉的显示名翻译成角色 key。</summary>
        public static string TagOf(string displayName) => displayName switch
        {
            "前台收银" => Cashier,
            "车间生产" => Workshop,
            "财务" => Finance,
            _ => Manager
        };

        public static void SetRole(string tag)
        {
            tag = string.IsNullOrEmpty(tag) ? Manager : tag;
            if (_role == tag) return;
            _role = tag;
            try { Changed?.Invoke(); } catch { /* 单个订阅者失败不影响其它 */ }
        }

        public static readonly PermissionInfo[] Catalog =
        {
            new() { Key = "order.create",    Name = "新开工单",   Group = "前台与工单" },
            new() { Key = "order.receipt",   Name = "打印小票",   Group = "前台与工单" },
            new() { Key = "order.delivery",  Name = "打印送货单", Group = "前台与工单" },
            new() { Key = "order.notify",    Name = "通知取件",   Group = "前台与工单" },
            new() { Key = "order.export",    Name = "导出工单",   Group = "前台与工单" },
            new() { Key = "quote.create",    Name = "存为报价",   Group = "报价与工单" },
            new() { Key = "quote.convert",   Name = "报价转工单", Group = "报价与工单" },
            new() { Key = "quote.void",      Name = "报价作废",   Group = "报价与工单" },
            new() { Key = "checkout.confirm",Name = "确认收款",   Group = "收银" },
            new() { Key = "board.advance",   Name = "推进工序",   Group = "生产与库存" },
            new() { Key = "stock.out",       Name = "出库领料",   Group = "生产与库存" },
            new() { Key = "stock.in",        Name = "收货入库",   Group = "生产与库存" },
            new() { Key = "stock.purchase",  Name = "采购请购",   Group = "生产与库存" },
            new() { Key = "stock.approve",   Name = "采购审核",   Group = "生产与库存" },
            new() { Key = "finance.remind",  Name = "催收",       Group = "财务" },
            new() { Key = "finance.receipt", Name = "记收款",     Group = "财务" },
            new() { Key = "finance.pay",     Name = "付款",       Group = "财务" },
            new() { Key = "finance.close",   Name = "期末结账",   Group = "财务" },
            new() { Key = "outsource.create", Name = "新建外协",  Group = "外协" },
            new() { Key = "outsource.send",   Name = "外协发出",  Group = "外协" },
            new() { Key = "outsource.return", Name = "外协回货",  Group = "外协" },
            new() { Key = "outsource.settle", Name = "外协结算",  Group = "外协" },
            new() { Key = "outsource.cancel", Name = "取消外协",  Group = "外协" },
            new() { Key = "settings.manage", Name = "系统设置与权限", Group = "系统" },
            new() { Key = "dict.manage",     Name = "维护基础字典", Group = "系统" }
        };

        private static readonly Dictionary<string, string[]> DefaultRules = new()
        {
            { "order.create",      new[] { Manager, Cashier } },
            { "order.receipt",     new[] { Manager, Cashier } },
            { "order.delivery",    new[] { Manager, Cashier } },
            { "order.notify",      new[] { Manager, Cashier } },
            { "order.export",      new[] { Manager, Finance } },
            { "quote.create",      new[] { Manager, Cashier } },
            { "quote.convert",     new[] { Manager, Cashier } },
            { "quote.void",        new[] { Manager, Cashier } },
            { "checkout.confirm",  new[] { Manager, Cashier } },
            { "board.advance",     new[] { Manager, Workshop } },
            { "stock.out",         new[] { Manager, Workshop } },
            { "stock.in",          new[] { Manager, Workshop } },
            { "stock.purchase",    new[] { Manager, Workshop } },
            { "stock.approve",     new[] { Manager } },
            { "finance.remind",    new[] { Manager, Finance } },
            { "finance.receipt",   new[] { Manager, Finance } },
            { "finance.pay",       new[] { Manager, Finance } },
            { "finance.close",     new[] { Manager } },
            { "outsource.create",  new[] { Manager, Cashier, Workshop } },
            { "outsource.send",    new[] { Manager, Workshop } },
            { "outsource.return",  new[] { Manager, Workshop } },
            { "outsource.settle",  new[] { Manager, Finance } },
            { "outsource.cancel",  new[] { Manager, Workshop } },
            { "settings.manage",   new[] { Manager } },
            { "dict.manage",       new[] { Manager } }
        };

        private const string SeedMetaKey = "permissions.seeded";
        private static Dictionary<string, string[]> _rules = Clone(DefaultRules);
        private static bool _loaded;

        public static string[] RolesFor(string perm)
        {
            EnsureLoaded();
            return _rules.TryGetValue(perm, out var roles) ? roles : Array.Empty<string>();
        }

        public static bool IsAllowed(string perm, string role)
        {
            if (string.IsNullOrEmpty(perm)) return true;
            EnsureLoaded();
            if (role == Manager) return true;           // 店长是超级管理员，矩阵里固定勾选
            if (!_rules.TryGetValue(perm, out var roles)) return false;
            return roles.Contains(role);
        }

        public static bool Can(string perm)
        {
            if (string.IsNullOrEmpty(perm)) return true;
            EnsureLoaded();
            if (!_rules.ContainsKey(perm)) return true;   // 没登记的按钮不拦
            return IsAllowed(perm, _role);
        }

        /// <summary>矩阵勾选：即时改规则并写库，无需再点保存。</summary>
        public static void SetAllowed(string perm, string role, bool allowed)
        {
            if (role == Manager || string.IsNullOrEmpty(perm)) return;
            EnsureLoaded();
            var list = (_rules.TryGetValue(perm, out var old) ? old : Array.Empty<string>()).ToList();
            if (allowed && !list.Contains(role)) list.Add(role);
            if (!allowed) list.Remove(role);
            _rules[perm] = list.ToArray();
            Save();
            try { Changed?.Invoke(); } catch { }
            try { PolicyChanged?.Invoke(); } catch { }
        }

        public static void ResetRules()
        {
            _rules = Clone(DefaultRules);
            Save();
            try { Changed?.Invoke(); } catch { }
            try { PolicyChanged?.Invoke(); } catch { }
        }

        private static void EnsureLoaded()
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                SettingsDb.Initialize();
                if (!SettingsDb.HasMeta(SeedMetaKey))
                {
                    _rules = Clone(DefaultRules);
                    var legacy = AppConfig.ReadLegacy<Dictionary<string, string[]>>("permissions.json");
                    if (legacy != null)
                    {
                        foreach (var item in Catalog)
                        {
                            if (legacy.TryGetValue(item.Key, out var roles))
                                _rules[item.Key] = roles ?? Array.Empty<string>();
                        }
                    }
                    SettingsDb.SavePermissions(_rules);
                    SettingsDb.SetMeta(SeedMetaKey, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                    AppConfig.ArchiveLegacy("permissions.json");
                }
                else
                {
                    var saved = SettingsDb.LoadPermissions();
                    _rules = EmptyRules();
                    foreach (var item in Catalog)
                    {
                        if (saved.TryGetValue(item.Key, out var roles))
                            _rules[item.Key] = roles ?? Array.Empty<string>();
                    }
                }
            }
            catch
            {
                _rules = Clone(DefaultRules);   // 坏库只影响本次会话，不覆盖数据库
            }
        }

        private static void Save()
        {
            try
            {
                SettingsDb.SavePermissions(_rules);
            }
            catch (Exception ex)
            {
                StorageAlert.Report("保存操作权限", ex);
            }
        }

        private static Dictionary<string, string[]> EmptyRules()
        {
            var rules = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in Catalog) rules[item.Key] = Array.Empty<string>();
            return rules;
        }

        private static Dictionary<string, string[]> Clone(Dictionary<string, string[]> src)
        {
            var copy = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in src) copy[kv.Key] = kv.Value.ToArray();
            return copy;
        }

        /// <summary>页面接入：加载后求值一次，角色切换时再求值；卸载时退订。</summary>
        public static void Attach(FrameworkElement root, IReadOnlyDictionary<string, string> byText)
        {
            void Apply() => Gate(root, byText);
            root.Loaded += (s, e) => { Apply(); Changed += Apply; };
            root.Unloaded += (s, e) => { Changed -= Apply; };
            Apply();
        }

        /// <summary>
        /// 按「按钮文字 → 权限 key」把整棵可视树里的按钮启停一遍。
        /// 按钮文字直接用 Content 字符串匹配，避免给每个按钮另起 x:Name。
        /// </summary>
        public static void Gate(DependencyObject root, IReadOnlyDictionary<string, string> byText)
        {
            if (root == null) return;
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is Button b && b.Content is string text && byText.TryGetValue(text, out var perm))
                {
                    bool ok = Can(perm);
                    b.IsEnabled = ok;
                    ToolTipService.SetToolTip(b, ok ? null : "当前角色「" + RoleName + "」没有这个操作权限");
                }
                Gate(child, byText);
            }
        }
    }
}
