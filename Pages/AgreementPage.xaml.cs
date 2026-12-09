using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TNYERP.Data;
using TNYERP.Models;
using TNYERP.Services;

namespace TNYERP.Pages
{
    /// <summary>
    /// 协议价（v0.9.58）：分组价 / 客户专属价两页签，分组的新增·改名·删除都在左卡完成。
    /// 只有「绝对单价」，没有折扣率；差额列只读，用来看比目录价省多少。
    /// 取价顺序：客户专属 → 所属分组 → 目录价（Services\AgreementPrice.cs）。
    /// </summary>
    public sealed partial class AgreementPage : Page
    {
        private const int PageGroup = 0;
        private const int PageCustomer = 1;

        private int _tab = PageGroup;
        private string _groupName = "";
        private string _customerName = "";
        /// <summary>客户页签下选中了「未认领专属价」这条伪条目：原客户已改名 / 删除，价对不上号。</summary>
        private bool _orphanMode;
        private bool _formOpen;
        private string _groupEditFrom = "";   // 左卡表单正在改名的原分组名，空＝新建
        private string _filter = "";          // 左列搜索词

        // 分组价页签是「整目录铺开、就地填价」，草稿按分组分开存。
        // 切到别的分组再切回来，没保存的数字还在，不会因为点错一下就没。
        private readonly Dictionary<string, Draft> _draft = new(StringComparer.OrdinalIgnoreCase);
        private string _itemFilter = "";      // 右表搜索词
        private string _catFilter = "";       // 右表分类筛选
        private bool _onlyUnpriced;
        private bool _groupFormOpen;          // 左卡就地建组表单

        /// <summary>一行待保存的填价：只记用户改过的，没改的不进草稿。</summary>
        private sealed class Draft
        {
            public string Group;
            public string Item;
            public string Spec;
            public string Unit;
            public string Text;
        }

        /// <summary>正在「改价」的那一行；非空时表单预填并锁住归属键（项目/规格/单位）。</summary>
        private PriceAgreement _editing;

        private List<CustomerGroup> _groups = new();
        private List<Customer> _customers = new();
        private List<V2ProductPlan> _catalog = new();
        private List<PriceAgreement> _all = new();   // 全量协议价，用来在左列显示「N 条价」并一次查清

        /// <summary>每个归属（分组/客户）的协议价条数，左列徽标用；避免每次渲染都查库。</summary>
        private readonly Dictionary<string, int> _counts = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>外部跳转带过来的落点（MainWindow.GoToAgreements 写，页面 Loaded 时消费）。</summary>
        public static string PendingGroup;
        public static string PendingCustomer;
        public static string PendingProduct;

        private string _presetItem = "";      // 从「项目产品」跳进来时预选的项目

        public AgreementPage()
        {
            InitializeComponent();
            _catalog = OrderProductCatalog.Load();
            Loaded += (_, _) => ReloadAll(true);
        }

        private void ConsumePending()
        {
            if (PendingCustomer != null)
            {
                _tab = PageCustomer;
                _customerName = PendingCustomer;
            }
            else if (PendingGroup != null)
            {
                _tab = PageGroup;
                _groupName = PendingGroup;
            }
            if (!string.IsNullOrWhiteSpace(PendingProduct))
            {
                _presetItem = PendingProduct;
                _tab = PendingCustomer != null ? PageCustomer : PageGroup;
                _formOpen = true;
            }
            PendingGroup = PendingCustomer = PendingProduct = null;
        }

        private static Brush Res(string key) => (Brush)Application.Current.Resources[key];

        private static Style Ghost() => (Style)Application.Current.Resources["GhostButtonStyle"];

        private static Style Primary() => (Style)Application.Current.Resources["PrimaryButtonStyle"];

        // ─────────────────────────── 数据

        private void ReloadAll(bool reset)
        {
            if (reset) ConsumePending();

            try
            {
                _groups = TnyerpDb.LoadCustomerGroups();
                _customers = TnyerpDb.LoadCustomers()
                    .Where(c => !string.Equals(c.Name, "散客", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                _all = TnyerpDb.LoadAgreements();
                _counts.Clear();
                foreach (var a in _all)
                {
                    string key = a.OwnerType + "|" + a.Owner;
                    _counts[key] = _counts.TryGetValue(key, out int n) ? n + 1 : 1;
                }
            }
            catch (Exception ex)
            {
                MainWindow.Log("协议价载入: " + ex.Message);
            }

            if (reset)
            {
                // 默认停在「有价的分组」上：一进来就看到价，而不是停在空组里以为没数据。
                // 但从别处跳进来时已经指定了分组/客户，不能被这里覆盖。
                if (_groups.All(g => g.Name != _groupName))
                    _groupName = _groups.OrderByDescending(g => CountOf(PriceAgreement.OwnerGroup, g.Name)).FirstOrDefault()?.Name ?? "";
                if (_customers.All(c => c.Name != _customerName))
                    _customerName = _customers.OrderByDescending(c => CountOf(PriceAgreement.OwnerCustomer, c.Name)).FirstOrDefault()?.Name ?? "";
            }
            else
            {
                if (_groups.All(g => g.Name != _groupName)) _groupName = _groups.FirstOrDefault()?.Name ?? "";
                if (_customers.All(c => c.Name != _customerName)) _customerName = _customers.FirstOrDefault()?.Name ?? "";
            }

            RenderTabs();
            ReloadCategoryOptions();
            RenderGroupFormHost();
            RenderOwners();
            RenderPane();
        }

        private string CurrentOwner => _tab == PageGroup ? _groupName : _customerName;

        private string CurrentOwnerType => _tab == PageGroup ? PriceAgreement.OwnerGroup : PriceAgreement.OwnerCustomer;

        // ─────────────────────────── 页签

        private void RenderTabs()
        {
            foreach (var (btn, index) in new (Button Btn, int Index)[] { (TabGroup, PageGroup), (TabCustomer, PageCustomer) })
            {
                bool on = _tab == index;
                btn.Background = on ? Res("BrandSoftBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                btn.Foreground = on ? Res("BrandBrush") : Res("Ink2Brush");
                btn.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }

        private void OnTabClick(object sender, RoutedEventArgs e)
        {
            if (sender is not Button b || b.Tag is not string tag) return;
            if (!int.TryParse(tag, out int tab) || tab == _tab) return;
            _tab = tab;
            _orphanMode = false;
            _formOpen = false;
            _editing = null;
            _groupFormOpen = false;
            _groupEditFrom = "";
            RenderTabs();
            RenderGroupFormHost();
            RenderOwners();
            RenderPane();
        }

        // ─────────────────────────── 左列

        private int CountOf(string ownerType, string owner) =>
            _counts.TryGetValue(ownerType + "|" + (owner ?? ""), out int n) ? n : 0;

        private static bool Hit(string text, string filter) =>
            filter.Length == 0
            || (text ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;

        private void OnOwnerSearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            _filter = (sender.Text ?? "").Trim();
            RenderOwners();
        }

        private void RenderOwners()
        {
            OwnerHost.Children.Clear();
            bool groupTab = _tab == PageGroup;
            LeftTitle.Text = groupTab ? "客户分组" : "客户";
            // 一行短词：详细口径交给右侧 RightHint，左栏 286px 只留得下一句话
            LeftHint.Text = groupTab ? "选分组维护价格" : "选客户看专属价";
            OwnerSearch.PlaceholderText = groupTab ? "搜索分组" : "搜索客户 / 分组";
            // 分组页签左卡底部就地建组，客户页签整块收起（以前只藏按钮，留一块空边框）
            LeftFooter.Visibility = groupTab ? Visibility.Visible : Visibility.Collapsed;
            RenderGroupOps();

            if (groupTab)
            {
                if (_groups.Count == 0) { OwnerHost.Children.Add(Empty("还没有分组，点下方「＋ 新建分组」。", false)); return; }
                var list = _groups.Where(g => Hit(g.Name, _filter) || Hit(g.Note, _filter)).ToList();
                if (list.Count == 0) { OwnerHost.Children.Add(Empty("没有匹配的分组。", false)); return; }
                foreach (var g in list)
                {
                    int prices = CountOf(PriceAgreement.OwnerGroup, g.Name);
                    bool priced = prices > 0;
                    // 状态并到第二行（「2 家客户 · 未定价」），右侧不再挂徽标，组名能占满一行；
                    // 组备注（「教育局年框」）挂整行 ToolTip，不再单独吃一行。
                    OwnerHost.Children.Add(OwnerRow(g.Name, "", GroupSubText(g, prices),
                        Same(g.Name, _groupName), () =>
                    {
                        _groupName = g.Name;
                        _formOpen = false;
                        _editing = null;
                        RenderOwners();
                        RenderPane();
                    }, height: 52,
                       noteBrush: priced ? Res("BrandDeepBrush") : Res("WarnBrush"),
                       tip: string.IsNullOrWhiteSpace(g.Note) ? null : g.Name + "\n" + g.Note));
                }
                return;
            }

            if (_customers.Count == 0) { OwnerHost.Children.Add(Empty("客户档案为空，先去「客户档案」建档。", false)); return; }
            var filtered = _customers.Where(c => Hit(c.Name, _filter) || Hit(c.GroupName, _filter)).ToList();
            if (filtered.Count == 0) { OwnerHost.Children.Add(Empty("没有匹配的客户。", false)); return; }
            foreach (var c in filtered)
            {
                int mine = CountOf(PriceAgreement.OwnerCustomer, c.Name);
                bool grouped = !string.IsNullOrWhiteSpace(c.GroupName);
                // 组名只写一次：第二行就是组名（未归组写「未归组」）；
                // 「… · 无专属价」这种没信息的信息去掉，有价才在右侧挂「协 N」。
                string note = grouped ? c.GroupName : "未归组";
                string badge = mine > 0 ? "协 " + mine : "";
                OwnerHost.Children.Add(OwnerRow(c.Name, badge, note, !_orphanMode && Same(c.Name, _customerName), () =>
                {
                    _customerName = c.Name;
                    _orphanMode = false;
                    _formOpen = false;
                    _editing = null;
                    RenderOwners();
                    RenderPane();
                }, height: 46,
                   noteBrush: mine > 0 ? Res("BrandDeepBrush") : Res("Ink3Brush"),
                   badgeBg: Res("BrandSoftBrush"), badgeFg: Res("BrandDeepBrush")));
            }

            // 原客户改名 / 删除后留下的专属价：客户页按现存客户名过滤，本来会彻底看不见也删不掉，
            // 这里挂一条伪条目把它们捞出来（与分组页「目录里没有」的兜底对齐）。
            var orphans = OrphanRows();
            if (orphans.Count > 0)
            {
                OwnerHost.Children.Add(OwnerRow("未认领专属价", orphans.Count + " 条", "原客户已改名或删除", _orphanMode, () =>
                {
                    _orphanMode = true;
                    _customerName = "";
                    _formOpen = false;
                    _editing = null;
                    RenderOwners();
                    RenderPane();
                }, height: 46,
                   noteBrush: Res("WarnBrush"),
                   tip: "这些专属价的客户名在档案里找不到了。改名/删除客户前没同步过来的历史数据，确认后删掉重新定价。",
                   badgeBg: Res("WarnSoftBrush"), badgeFg: Res("WarnBrush")));
            }
        }

        /// <summary>客户页签里「找不到主人」的专属价：owner 不在现存客户名单中。</summary>
        private List<PriceAgreement> OrphanRows() =>
            _all.Where(a => Same(a.OwnerType, PriceAgreement.OwnerCustomer)
                            && !_customers.Any(c => Same(c.Name, a.Owner)))
                .ToList();

        /// <summary>
        /// 底部操作区的「改名 / 删除」：未选中分组时置灰（不隐藏，位置固定不跳动）；
        /// 组里还有客户时删除置灰。
        /// </summary>
        private void RenderGroupOps()
        {
            var picked = _tab == PageGroup ? _groups.FirstOrDefault(g => Same(g.Name, _groupName)) : null;
            RenameGroupButton.IsEnabled = picked != null;
            DeleteGroupButton.IsEnabled = picked != null && picked.CustomerCount == 0;

            ToolTipService.SetToolTip(RenameGroupButton, picked == null
                ? "先在左边选一个分组"
                : "改分组名，已定好的分组价保留");
            ToolTipService.SetToolTip(DeleteGroupButton, picked == null
                ? "先在左边选一个分组"
                : picked.CustomerCount > 0
                    ? "「" + picked.Name + "」还挂着 " + picked.CustomerCount + " 家客户，先在客户档案里把客户改到别的组"
                    : CountOf(PriceAgreement.OwnerGroup, picked.Name) > 0
                        ? "删除「" + picked.Name + "」连同它的 " + CountOf(PriceAgreement.OwnerGroup, picked.Name) + " 条分组价"
                        : "删除空分组「" + picked.Name + "」");
        }

        /// <summary>
        /// 分组行第二行：状态和规模合成一句（以前状态挤在右侧徽标里，把组名压得只剩半截）。
        /// 未定价是警示色，有价是品牌色。
        /// </summary>
        private static string GroupSubText(CustomerGroup g, int prices) =>
            g.CustomerCount + " 家客户 · " + (prices == 0 ? "未定价" : prices + " 条价");

        private FrameworkElement OwnerRow(string title, string badge, string note, bool selected, Action press,
            double height = 52, Brush noteBrush = null, string tip = null,
            Brush badgeBg = null, Brush badgeFg = null)
        {
            var grid = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } } };
            grid.Children.Add(new Border
            {
                Width = 3,
                Background = selected ? Res("BrandBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                CornerRadius = new CornerRadius(2),
                Margin = new Thickness(0, 10, 0, 10)
            });

            var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(11, 0, 0, 0) };
            text.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 12.5,
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = selected ? Res("BrandDeepBrush") : Res("InkBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrWhiteSpace(note))
                text.Children.Add(new TextBlock
                {
                    Text = note,
                    FontSize = 11,
                    // 选中行第二行也用品牌色，跟标题呼应；未选中的语义色（未定价警示 / 有价品牌）保持
                    Foreground = selected ? Res("BrandDeepBrush") : noteBrush ?? Res("Ink3Brush"),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);

            if (!string.IsNullOrWhiteSpace(badge))
            {
                var tag = new Border
                {
                    Background = badgeBg ?? Res("TableHeaderBrush"),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(7, 2, 7, 2),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 12, 0)
                };
                tag.Child = new TextBlock { Text = badge, FontSize = 10.5, Foreground = badgeFg ?? Res("Ink2Brush") };
                Grid.SetColumn(tag, 2);
                grid.Children.Add(tag);
            }

            var shell = new Border
            {
                Height = height,
                Background = selected ? Res("BrandSoftBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0, 0, 0, 1),
                BorderBrush = Res("LineBrush"),
                Child = grid
            };
            if (!string.IsNullOrWhiteSpace(tip)) ToolTipService.SetToolTip(shell, tip);
            if (press != null) shell.PointerPressed += (_, _) => press();
            return shell;
        }

        private static TextBlock Empty(string text, bool inCard, double left = 0)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 12,
                Margin = new Thickness(inCard ? 6 : 14, inCard ? 10 : 14, 12, 10),
                Foreground = (Brush)Application.Current.Resources["Ink3Brush"],
                TextWrapping = TextWrapping.Wrap
            };
        }

        // ─────────────────────────── 右列

        private void RenderPane()
        {
            PaneHost.Children.Clear();

            bool groupTab = _tab == PageGroup;
            bool customerTab = _tab == PageCustomer;

            if (customerTab && _orphanMode)
            {
                // 删空了就自动退出伪条目，回到正常客户视图，别留一张空表
                if (OrphanRows().Count > 0) { RenderOrphans(); return; }
                _orphanMode = false;
            }

            // 分组价就是整目录铺开、逐行填、一次保存；不再挂“单条 / 统一价”入口
            AddAgreementButton.Visibility = customerTab ? Visibility.Visible : Visibility.Collapsed;
            SaveBatchButton.Visibility = groupTab ? Visibility.Visible : Visibility.Collapsed;
            BatchFilterBar.Visibility = groupTab ? Visibility.Visible : Visibility.Collapsed;

            bool noOwner = string.IsNullOrWhiteSpace(_customerName);
            AddAgreementButton.IsEnabled = !noOwner;
            ToolTipService.SetToolTip(AddAgreementButton,
                noOwner ? "先在左边选一家客户" : "给这家客户加一条专属价");

            RightTitle.Text = groupTab
                ? (string.IsNullOrWhiteSpace(_groupName) ? "分组价" : "「" + _groupName + "」分组价")
                : (string.IsNullOrWhiteSpace(_customerName) ? "客户专属价" : "「" + _customerName + "」专属价");
            RightHint.Text = customerTab
                ? "专属价覆盖分组价；下面只列谈过价的品类，其余照常走分组价 / 目录价"
                : "整目录铺开：只填谈过价的品类，空着的行组内客户照走目录价；填完点右上「保存改动」";
            RenderAgreements(groupTab ? PriceAgreement.OwnerGroup : PriceAgreement.OwnerCustomer,
                             groupTab ? _groupName : _customerName);
        }

        /// <summary>「未认领专属价」右栏：只做两件事——看清是谁的、删掉重定。</summary>
        private void RenderOrphans()
        {
            AddAgreementButton.Visibility = Visibility.Collapsed;
            SaveBatchButton.Visibility = Visibility.Collapsed;
            BatchFilterBar.Visibility = Visibility.Collapsed;

            var rows = OrphanRows();
            RightTitle.Text = "未认领专属价";
            RightCount.Text = "共 " + rows.Count + " 条";
            RightHint.Text = "原客户已改名或删除，这批价自动对不上号：不开单、不可改价。确认后删掉，再给现客户重新定价。";

            PaneHost.Children.Add(NoteRow("这些行只在客户改名 / 删除时留下；v0.9.69 起改名会同步带过去，以后不再新增。"));
            PaneHost.Children.Add(AgreementHeader());
            foreach (var a in rows)
                PaneHost.Children.Add(AgreementRow(a, null, () =>
                    Controls.Toast.Show(this, "原客户「" + a.Owner + "」已不存在，改价没有落点；请删除后给现客户重新定价", "无法改价")));
        }

        private void RenderAgreements(string ownerType, string owner)
        {
            if (string.IsNullOrWhiteSpace(owner))
            {
                RightCount.Text = "共 0 条";
                // 空态给一条能直接走通的路，而不是只说「左边还没有分组」
                if (ownerType == PriceAgreement.OwnerGroup)
                    PaneHost.Children.Add(Guide("还没有分组。分组是「给谁用」的标签：先建一个，再给这个组定价，组内客户自动继承。",
                        "就地建一个", () => { _groupFormOpen = true; RenderGroupFormHost(); RenderPane(); }));
                else
                    PaneHost.Children.Add(Guide("左边先选一家客户，才能维护它的专属价。", null, null));
                return;
            }

            if (ownerType == PriceAgreement.OwnerGroup)
            {
                RenderBatchTable(owner);
                return;
            }

            var rows = _all.Where(a => Same(a.OwnerType, ownerType) && Same(a.Owner, owner)).ToList();
            RightCount.Text = "共 " + rows.Count + " 条";

            // 客户页签：先提示会继承到什么，避免以为客户价就是全部
            if (ownerType == PriceAgreement.OwnerCustomer)
            {
                string group = _customers.FirstOrDefault(c => c.Name == owner)?.GroupName ?? "";
                int inherited = string.IsNullOrWhiteSpace(group) ? 0 : CountOf(PriceAgreement.OwnerGroup, group);
                PaneHost.Children.Add(NoteRow(string.IsNullOrWhiteSpace(group)
                    ? "这家客户还没归组：只会用到「专属价 → 目录价」。要批量让价，先在「客户档案」里归组。"
                    : "继承「" + group + "」分组价 " + inherited + " 条；同项目同规格同单位时，这里填的专属价优先。"));
            }

            if (_formOpen) PaneHost.Children.Add(BuildAgreementForm(ownerType, owner, _editing));

            PaneHost.Children.Add(AgreementHeader());

            if (rows.Count == 0)
            {
                // 分组分支在上面已经 return 了，能走到这里的只有客户页签
                PaneHost.Children.Add(Empty(
                    "这家客户没有专属价，按分组价 / 目录价走。点右上「＋ 添加协议价」给单个品类单独定价。", true));
                return;
            }

            foreach (var a in rows)
                PaneHost.Children.Add(AgreementRow(a, () => { _formOpen = false; _editing = null; RenderPane(); },
                    () => { _editing = a; _formOpen = true; RenderPane(); }));
        }

        private FrameworkElement NoteRow(string text) => new Border
        {
            Background = Res("TableHeaderBrush"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 10),
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                Foreground = Res("Ink2Brush"),
                TextWrapping = TextWrapping.Wrap
            }
        };

        // ─────────────────────────── 分组价：整目录铺开 + 就地填价

        /// <summary>批量表的一行：一个「项目 × 规格 × 计价单位」，也就是一条目录价的位置。</summary>
        private sealed class BatchRow
        {
            public string Category = "";
            public string Item = "";
            public string Spec = "";
            public string Unit = "";
            public decimal ListPrice;
            public PriceAgreement Existing;
        }

        private static readonly double[] BatchCols = { 0, 140, 46, 80, 96, 76 };

        /// <summary>铺开的行：目录里每一个可定价的位置 + 已建但目录里已经没有的历史行。</summary>
        private List<BatchRow> BuildBatch(string group)
        {
            var rows = new List<BatchRow>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in _catalog)
            {
                if (string.IsNullOrWhiteSpace(p.Item)) continue;
                string spec = p.Spec ?? "";
                string unit = p.PriceUnit ?? "";
                string key = p.Item + "\u0001" + spec + "\u0001" + unit;
                if (!seen.Add(key)) continue;
                rows.Add(new BatchRow
                {
                    Category = string.IsNullOrWhiteSpace(p.CategoryName) ? "未分类" : p.CategoryName,
                    Item = p.Item,
                    Spec = spec,
                    Unit = unit,
                    ListPrice = p.Price,
                    Existing = FindAgreement(PriceAgreement.OwnerGroup, group, p.Item, spec, unit)
                });
            }

            // 目录里改过名/停用掉的旧协议价不能凭空消失，否则既看不到也删不掉
            foreach (var a in _all.Where(a => Same(a.OwnerType, PriceAgreement.OwnerGroup) && Same(a.Owner, group)))
            {
                string key = a.Item + "\u0001" + (a.Spec ?? "") + "\u0001" + (a.Unit ?? "");
                if (!seen.Add(key)) continue;
                rows.Add(new BatchRow
                {
                    Category = "目录里没有（自定义 / 已停用）",
                    Item = a.Item,
                    Spec = a.Spec ?? "",
                    Unit = a.Unit ?? "",
                    ListPrice = 0,
                    Existing = a
                });
            }
            return rows;
        }

        private PriceAgreement FindAgreement(string ownerType, string owner, string item, string spec, string unit) =>
            _all.FirstOrDefault(a => Same(a.OwnerType, ownerType) && Same(a.Owner, owner)
                                     && Same(a.Item, item) && Same(a.Spec ?? "", spec ?? "") && SameUnit(a.Unit, unit));

        private string DraftKey(string group, string item, string spec, string unit) =>
            group + "\u0001" + item + "\u0001" + (spec ?? "") + "\u0001" + (unit ?? "");

        /// <summary>把「¥ 12.5 /㎡」这类手输文本解析成单价；空 → null；非数字 → 解析失败。</summary>
        private static bool TryParsePrice(string text, out decimal price)
        {
            price = 0;
            string s = (text ?? "").Replace("¥", "").Replace(",", "").Replace("，", "").Replace(" ", "").Trim();
            if (s.Length == 0) return true;          // 空＝按目录价
            return decimal.TryParse(s, out price) && price > 0;
        }

        /// <summary>这一行现在算出来的单价：草稿 > 已存协议价 > 目录价（null 表示走目录价）。</summary>
        private decimal? Effective(string group, BatchRow r)
        {
            if (_draft.TryGetValue(DraftKey(group, r.Item, r.Spec, r.Unit), out var d))
                return TryParsePrice(d.Text, out decimal p) && (d.Text ?? "").Trim().Length > 0 ? p : null;
            return r.Existing?.Price;
        }

        private List<Draft> DraftsOf(string group) =>
            _draft.Values.Where(d => Same(d.Group, group)).ToList();

        private void RenderBatchTable(string group)
        {
            var rows = BuildBatch(group);
            var byCat = rows.GroupBy(r => r.Category).ToList();
            int total = rows.Count;
            int priced = rows.Count(r => Effective(group, r) != null);
            RightCount.Text = "已定价 " + priced + " / " + total;

            void RefreshSummary()
            {
                int n = DraftsOf(group).Count;
                int nowPriced = rows.Count(r => Effective(group, r) != null);
                decimal save = 0;
                foreach (var r in rows)
                {
                    decimal? price = Effective(group, r);
                    if (price == null || r.ListPrice <= 0) continue;
                    decimal d = r.ListPrice - price.Value;
                    if (d > 0) save += d;
                }
                RightCount.Text = "已定价 " + nowPriced + " / " + total + (save > 0 ? " · 合计低 ¥" + save.ToString("N2") : "");
                SaveBatchButton.Content = n == 0 ? "保存改动" : "保存 " + n + " 条改动";
                SaveBatchButton.IsEnabled = n > 0;
            }

            PaneHost.Children.Add(BatchHeader());

            bool any = false;
            foreach (var cat in byCat)
            {
                var catRows = cat.Where(r => MatchBatch(group, r)).ToList();
                if (catRows.Count == 0) continue;
                any = true;
                int catPriced = catRows.Count(r => Effective(group, r) != null);
                PaneHost.Children.Add(CategoryRow(cat.Key, catPriced, catRows.Count));

                foreach (var r in catRows)
                {
                    var grid = new Grid { ColumnSpacing = 8, Padding = new Thickness(6, 5, 6, 5) };
                    foreach (double w in BatchCols)
                        grid.ColumnDefinitions.Add(w <= 0
                            ? new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 150 }
                            : new ColumnDefinition { Width = new GridLength(w) });

                    void Cell(int col, string text, bool bold = false, TextAlignment align = TextAlignment.Left, Brush color = null)
                    {
                        var block = new TextBlock
                        {
                            Text = string.IsNullOrWhiteSpace(text) ? "—" : text,
                            FontSize = 12,
                            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                            Foreground = color ?? (bold ? Res("InkBrush") : Res("Ink2Brush")),
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            VerticalAlignment = VerticalAlignment.Center,
                            TextAlignment = align
                        };
                        Grid.SetColumn(block, col);
                        grid.Children.Add(block);
                    }

                    Cell(0, r.Item, true);
                    Cell(1, string.IsNullOrWhiteSpace(r.Spec) ? "不限规格" : r.Spec);
                    Cell(2, r.Unit);
                    Cell(3, r.ListPrice > 0 ? "¥" + r.ListPrice.ToString("N2") : "—", false, TextAlignment.Right);

                    decimal? now = Effective(group, r);
                    var box = new TextBox
                    {
                        MinHeight = 30,
                        FontSize = 12,
                        TextAlignment = TextAlignment.Right,
                        PlaceholderText = "按目录价",
                        Text = now == null ? "" : now.Value.ToString("0.##"),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    AutomationProperties.SetName(box, "协议单价 " + r.Item + " " + (string.IsNullOrWhiteSpace(r.Spec) ? "不限规格" : r.Spec));
                    ToolTipService.SetToolTip(box, "填了就按这个价，清空＝这一行走目录价");

                    var diff = new TextBlock
                    {
                        FontSize = 12,
                        FontWeight = FontWeights.SemiBold,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextAlignment = TextAlignment.Right,
                        Margin = new Thickness(0, 0, 2, 0)
                    };
                    Grid.SetColumn(diff, 5);
                    grid.Children.Add(diff);

                    void PaintDiff()
                    {
                        decimal? v = Effective(group, r);
                        if (v == null) { diff.Text = "—"; diff.Foreground = Res("Ink3Brush"); return; }
                        if (r.ListPrice <= 0) { diff.Text = "自定义"; diff.Foreground = Res("Ink3Brush"); return; }
                        decimal d = r.ListPrice - v.Value;
                        if (d > 0.004m) { diff.Text = "省 ¥" + d.ToString("N2"); diff.Foreground = Res("OkBrush"); }
                        else if (d < -0.004m) { diff.Text = "高 ¥" + (-d).ToString("N2"); diff.Foreground = Res("WarnBrush"); }
                        else { diff.Text = "同价"; diff.Foreground = Res("Ink3Brush"); }
                    }
                    PaintDiff();

                    box.TextChanged += (_, _) =>
                    {
                        string text = (box.Text ?? "").Trim();
                        string key = DraftKey(group, r.Item, r.Spec, r.Unit);
                        bool bad = text.Length > 0 && !TryParsePrice(text, out _);
                        decimal? want = bad || text.Length == 0 ? null : (TryParsePrice(text, out decimal p) ? p : (decimal?)null);
                        decimal? stored = r.Existing?.Price;
                        if (!bad && want == stored) _draft.Remove(key);
                        else _draft[key] = new Draft { Group = group, Item = r.Item, Spec = r.Spec, Unit = r.Unit, Text = text };

                        if (bad)
                        {
                            diff.Text = "填数字";
                            diff.Foreground = Res("DangerBrush");
                        }
                        else PaintDiff();
                        RefreshSummary();
                    };

                    Grid.SetColumn(box, 4);
                    grid.Children.Add(box);

                    PaneHost.Children.Add(new Border
                    {
                        BorderThickness = new Thickness(0, 0, 0, 1),
                        BorderBrush = Res("LineBrush"),
                        Child = grid
                    });
                }
            }

            if (!any)
            {
                PaneHost.Children.Add(Empty(rows.Count == 0
                    ? "目录里没有可定价的产品。先去「基础资料 › 项目产品」建产品。"
                    : "没有匹配的行，清掉搜索或筛选再看看。", true));
            }
            else if (rows.Count > 0)
            {
                PaneHost.Children.Add(new TextBlock
                {
                    Text = "空着的行＝组内客户按目录价，填了才变协议价；改完点右上「保存改动」一次性落库。",
                    FontSize = 11,
                    Foreground = Res("Ink3Brush"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(6, 8, 6, 4)
                });
            }

            RefreshSummary();
        }

        private bool MatchBatch(string group, BatchRow r)
        {
            if (_catFilter.Length > 0 && !Same(r.Category, _catFilter)) return false;
            if (_onlyUnpriced && Effective(group, r) != null) return false;
            if (_itemFilter.Length == 0) return true;
            return Hit(r.Item, _itemFilter) || Hit(r.Spec, _itemFilter) || Hit(r.Category, _itemFilter);
        }

        private FrameworkElement BatchHeader()
        {
            var grid = new Grid { ColumnSpacing = 8, Padding = new Thickness(6, 5, 6, 5) };
            foreach (double w in BatchCols)
                grid.ColumnDefinitions.Add(w <= 0
                    ? new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 150 }
                    : new ColumnDefinition { Width = new GridLength(w) });

            void H(int col, string text, TextAlignment align = TextAlignment.Left)
            {
                var block = new TextBlock
                {
                    Text = text,
                    FontSize = 11,
                    Foreground = Res("Ink3Brush"),
                    TextAlignment = align,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(block, col);
                grid.Children.Add(block);
            }
            H(0, "项目");
            H(1, "规格");
            H(2, "单位");
            H(3, "目录价", TextAlignment.Right);
            H(4, "协议价", TextAlignment.Center);
            H(5, "差额", TextAlignment.Right);

            return new Border
            {
                Background = Res("TableHeaderBrush"),
                BorderThickness = new Thickness(0, 0, 0, 1),
                BorderBrush = Res("LineBrush"),
                Child = grid
            };
        }

        private FrameworkElement CategoryRow(string name, int priced, int total) => new Border
        {
            Background = Res("TableHeaderBrush"),
            Margin = new Thickness(0, 6, 0, 0),
            Padding = new Thickness(8, 4, 8, 4),
            Child = new TextBlock
            {
                Text = name + "   " + priced + "/" + total + " 已定价",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = Res("Ink2Brush")
            }
        };

        private void OnSaveBatch(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_groupName)) return;
            if (DraftsOf(_groupName).Count == 0) return;
            var (ok, del, bad, touched) = SaveBatchCore();
            string msg = "";
            if (ok > 0) msg += "更新 " + ok + " 条";
            if (del > 0) msg += (msg.Length > 0 ? "，" : "") + "清除 " + del + " 条";
            if (bad > 0) msg += (msg.Length > 0 ? "，" : "") + "跳过 " + bad + " 条（不是有效数字）";
            Controls.Toast.Show(this, msg.Length == 0 ? "没有改动需要保存" : msg, bad > 0 ? "部分已保存" : "分组价已保存");
        }

        /// <summary>把当前分组下的所有草稿一次写库；清空的行＝删掉那条协议价。</summary>
        private (int Ok, int Del, int Bad, List<string> Touched) SaveBatchCore()
        {
            var mine = DraftsOf(_groupName);
            int ok = 0, del = 0, bad = 0;
            var touched = new List<string>();
            foreach (var d in mine)
            {
                var existing = FindAgreement(PriceAgreement.OwnerGroup, d.Group, d.Item, d.Spec, d.Unit);
                string text = (d.Text ?? "").Trim();
                bool parsed = TryParsePrice(text, out decimal price);
                if (text.Length > 0 && (!parsed || price <= 0)) { bad++; continue; }

                if (text.Length == 0)
                {
                    if (existing != null && TnyerpDb.DeleteAgreement(existing.Id))
                    {
                        del++;
                        touched.Add(d.Item + "（清除）");
                    }
                    continue;
                }

                var row = new PriceAgreement
                {
                    OwnerType = PriceAgreement.OwnerGroup,
                    Owner = d.Group,
                    Item = d.Item,
                    Spec = d.Spec,
                    Unit = d.Unit,
                    Price = price,
                    Note = existing?.Note ?? ""
                };
                if (TnyerpDb.SaveAgreement(row))
                {
                    ok++;
                    touched.Add(d.Item + " ¥" + price.ToString("N2") + "/" + d.Unit
                        + (existing == null ? "（新增）" : "（由 ¥" + existing.Price.ToString("N2") + "）"));
                }
            }

            foreach (var d in mine) _draft.Remove(DraftKey(d.Group, d.Item, d.Spec, d.Unit));

            if (ok + del > 0)
                Audit.Log("协议价", "批量保存分组价", _groupName,
                    string.Join("；", touched.Take(12)) + (touched.Count > 12 ? "…共 " + touched.Count + " 条" : ""));

            ReloadAll(false);
            return (ok, del, bad, touched);
        }

        private void OnItemSearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            _itemFilter = (sender.Text ?? "").Trim();
            RenderPane();
        }

        private void OnCategoryChanged(object sender, SelectionChangedEventArgs e)
        {
            _catFilter = (CategoryFilter.SelectedItem as string ?? "").Replace("（全部分类）", "").Trim();
            RenderPane();
        }

        private void OnOnlyUnpricedChanged(object sender, RoutedEventArgs e)
        {
            _onlyUnpriced = OnlyUnpriced.IsChecked == true;
            RenderPane();
        }

        /// <summary>分类下拉的选项随当前分组/筛选刷新：只列真实存在的分类，避免选了空分类看不到行。</summary>
        private void ReloadCategoryOptions()
        {
            string keep = _catFilter;
            CategoryFilter.Items.Clear();
            CategoryFilter.Items.Add("（全部分类）");
            foreach (string cat in _catalog.Select(p => p.CategoryName).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct())
                CategoryFilter.Items.Add(cat);
            int idx = 0;
            for (int i = 0; i < CategoryFilter.Items.Count; i++)
                if (Same(CategoryFilter.Items[i] as string, keep)) { idx = i; break; }
            CategoryFilter.SelectedIndex = idx;
        }

        /// <summary>空态引导：一段说明 + 可选的动作按钮。</summary>
        private FrameworkElement Guide(string text, string actionText, Action action)
        {
            var stack = new StackPanel { Spacing = 10, Margin = new Thickness(6, 14, 6, 10) };
            stack.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = 12,
                Foreground = Res("Ink3Brush"),
                TextWrapping = TextWrapping.Wrap
            });
            if (actionText != null && action != null)
            {
                var btn = new Button
                {
                    Content = actionText,
                    Style = Primary(),
                    FontSize = 12,
                    Padding = new Thickness(14, 4, 14, 4),
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                btn.Click += (_, _) => action();
                stack.Children.Add(btn);
            }
            return stack;
        }

        /// <summary>协议价列宽：项目(星) / 规格 / 单位 / 协议单价 / 目录价 / 差额 / 操作。备注不占列，单独一行。</summary>
        private static readonly double[] Cols = { 0, 140, 46, 88, 80, 76, 96 };

        private FrameworkElement AgreementHeader()
        {
            var grid = new Grid { ColumnSpacing = 8, Padding = new Thickness(6, 5, 6, 5) };
            foreach (double w in Cols)
                grid.ColumnDefinitions.Add(w <= 0
                    ? new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 150 }
                    : new ColumnDefinition { Width = new GridLength(w) });

            void H(int col, string text, TextAlignment align = TextAlignment.Left)
            {
                var block = new TextBlock
                {
                    Text = text,
                    FontSize = 11,
                    Foreground = Res("Ink3Brush"),
                    TextAlignment = align,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(block, col);
                grid.Children.Add(block);
            }
            H(0, "项目");
            H(1, "规格");
            H(2, "单位");
            H(3, "协议单价", TextAlignment.Right);
            H(4, "目录价", TextAlignment.Right);
            H(5, "差额", TextAlignment.Right);
            H(6, "操作", TextAlignment.Right);

            return new Border
            {
                Background = Res("TableHeaderBrush"),
                BorderThickness = new Thickness(0, 0, 0, 1),
                BorderBrush = Res("LineBrush"),
                Child = grid
            };
        }

        private FrameworkElement AgreementRow(PriceAgreement a, Action reload, Action editAction = null)
        {
            var grid = new Grid { ColumnSpacing = 8, Padding = new Thickness(6, 7, 6, 7) };
            foreach (double w in Cols)
                grid.ColumnDefinitions.Add(w <= 0
                    ? new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 150 }
                    : new ColumnDefinition { Width = new GridLength(w) });

            void Cell(int col, string text, bool bold = false, TextAlignment align = TextAlignment.Left, Brush color = null)
            {
                var block = new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(text) ? "—" : text,
                    FontSize = 12,
                    FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = color ?? (bold ? Res("InkBrush") : Res("Ink2Brush")),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextAlignment = align
                };
                Grid.SetColumn(block, col);
                grid.Children.Add(block);
            }

            Cell(0, a.Item, true);
            Cell(1, a.SpecText);
            if (a.SpecText.Length > 10)
                ToolTipService.SetToolTip(grid.Children[grid.Children.Count - 1], a.SpecText);
            Cell(2, a.Unit);
            Cell(3, "¥" + a.Price.ToString("N2"), true, TextAlignment.Right, Res("BrandDeepBrush"));

            decimal? list = ListPrice(a);
            if (list == null && string.IsNullOrWhiteSpace(a.Spec))
            {
                // 「不限规格」是通吃价，没有单一目录价可比，硬拿一条来减差额会误导
                var blank = new TextBlock
                {
                    Text = "—",
                    FontSize = 12,
                    Foreground = Res("Ink3Brush"),
                    TextAlignment = TextAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                };
                ToolTipService.SetToolTip(blank, "不限规格＝该品类通吃价，目录侧没有单一行可对比");
                Grid.SetColumn(blank, 4);
                grid.Children.Add(blank);
            }
            else
            {
                Cell(4, list == null ? "" : "¥" + list.Value.ToString("N2"), false, TextAlignment.Right);
            }
            var (diffText, diffColor) = Diff(list, a.Price);
            Cell(5, diffText, true, TextAlignment.Right, diffColor);

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            var edit = new Button
            {
                Content = "改价",
                Style = Ghost(),
                FontSize = 11.5,
                MinWidth = 44,
                Height = 28,
                Padding = new Thickness(6, 0, 6, 0),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(edit, "把这个项目的协议单价改掉（同项目同规格同单位会直接覆盖）");
            AutomationProperties.SetName(edit, "改价 " + a.Item);
            edit.Click += (_, _) => editAction?.Invoke();

            var del = new Button
            {
                Content = "删除",
                Style = Ghost(),
                FontSize = 11.5,
                MinWidth = 44,
                Height = 28,
                Padding = new Thickness(6, 0, 6, 0),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(del, "删除 " + a.Item);
            del.Click += (_, _) =>
            {
                if (!TnyerpDb.DeleteAgreement(a.Id)) return;
                Audit.Log("协议价", a.OwnerType == PriceAgreement.OwnerGroup ? "删除分组价" : "删除客户协议价",
                    a.Owner, a.Item + " · " + a.SpecText + " · " + a.PriceText);
                ReloadAll(false);
                Controls.Toast.Show(this, a.Owner + " · " + a.Item + " 已删除", "协议价已删除");
            };
            actions.Children.Add(edit);
            actions.Children.Add(del);
            Grid.SetColumn(actions, 6);
            grid.Children.Add(actions);

            // 有效期（v0.9.70）：留空就是长期有效，老数据不用动
            bool expired = !a.IsEffectiveOn(DateTime.Today);
            var shell = new StackPanel { Spacing = 0 };
            shell.Children.Add(grid);
            if (!string.IsNullOrWhiteSpace(a.Note))
                shell.Children.Add(new TextBlock
                {
                    Text = "备注：" + a.Note,
                    FontSize = 11,
                    Foreground = Res("Ink3Brush"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(6, 0, 6, expired ? 2 : 7)
                });
            if (a.ValidText != "长期有效")
                shell.Children.Add(new TextBlock
                {
                    Text = "有效期：" + a.ValidText + (expired ? " · 已失效，开单按目录价" : ""),
                    FontSize = 11,
                    Foreground = expired ? Res("WarnBrush") : Res("Ink3Brush"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(6, 0, 6, 7)
                });

            return new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 1),
                BorderBrush = Res("LineBrush"),
                Child = shell
            };
        }

        /// <summary>找这个项目/规格/单位对应的目录价；「不限规格」的通吃价不猜基准，返回 null。</summary>
        private decimal? ListPrice(PriceAgreement a)
        {
            string spec = (a.Spec ?? "").Trim();
            if (spec.Length == 0) return null;
            // 价目存的是实物单位，单价分母要看 PriceUnit（面积 ㎡、长度 米）
            var hit = _catalog.FirstOrDefault(p => Same(p.Item, a.Item) && Same(p.Spec ?? "", spec) && SameUnit(p.PriceUnit, a.Unit));
            return hit?.Price;
        }

        /// <summary>单位比较：㎡/m2/平方米、m/米 视为同一个分母。</summary>
        private static bool SameUnit(string a, string b)
        {
            if (Same(a, b)) return true;
            static string Norm(string s) => (s ?? "").Trim()
                .Replace("平方米", "㎡").Replace("m2", "㎡", StringComparison.OrdinalIgnoreCase)
                .Replace("米", "m");
            return Same(Norm(a), Norm(b));
        }

        private (string Text, Brush Color) Diff(decimal? list, decimal price)
        {
            if (list == null || list.Value <= 0) return ("", Res("Ink3Brush"));
            decimal diff = list.Value - price;
            if (diff > 0.004m) return ("省 ¥" + diff.ToString("N2"), Res("OkBrush"));
            if (diff < -0.004m) return ("高 ¥" + (-diff).ToString("N2"), Res("WarnBrush"));
            return ("同价", Res("Ink3Brush"));
        }

        private static bool Same(string a, string b) =>
            string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// 日期输入归一到 yyyy-MM-dd：空串原样返回（＝不限），认得 2026-1-5 / 2026/01/05，
        /// 认不出来的返回 null，让调用处提示而不是静默存个错值。
        /// </summary>
        private static string? NormalizeDate(string raw)
        {
            string text = (raw ?? "").Trim();
            if (text.Length == 0) return "";
            string[] formats = { "yyyy-M-d", "yyyy/M/d", "yyyy.M.d", "yyyyMMdd" };
            if (DateTime.TryParseExact(text, formats, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out DateTime parsed))
                return parsed.ToString("yyyy-MM-dd");
            return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed)
                ? parsed.ToString("yyyy-MM-dd")
                : null;
        }

        // ─────────────────────────── 新增表单

        private FrameworkElement BuildAgreementForm(string ownerType, string owner, PriceAgreement editing = null)
        {
            var catalog = _catalog;
            bool isEdit = editing != null;
            var itemBox = new ComboBox { Header = "项目", MinWidth = 176, MinHeight = 32, IsEnabled = !isEdit };
            foreach (string item in catalog.Select(p => p.Item).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct())
                itemBox.Items.Add(item);

            var specBox = new ComboBox { Header = "规格", MinWidth = 150, MinHeight = 32, IsEnabled = !isEdit };
            var unitBox = new ComboBox { Header = "单位", MinWidth = 76, MinHeight = 32, IsEnabled = !isEdit };
            var priceBox = new NumberBox
            {
                Header = "协议单价",
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
                SmallChange = 1,
                MinWidth = 96,
                MinHeight = 32,
                PlaceholderText = "只填单价"
            };
            var noteBox = new TextBox
            {
                Header = "备注",
                PlaceholderText = "如：年框 / 学校项目",
                MinWidth = 150,
                MinHeight = 32,
                Text = isEdit ? editing.Note ?? "" : ""
            };
            var fromBox = new TextBox
            {
                Header = "生效日",
                PlaceholderText = "空 = 立即生效",
                MinWidth = 128,
                MinHeight = 32,
                Text = isEdit ? editing.ValidFrom ?? "" : ""
            };
            var untilBox = new TextBox
            {
                Header = "失效日",
                PlaceholderText = "空 = 长期有效",
                MinWidth = 128,
                MinHeight = 32,
                Text = isEdit ? editing.ValidUntil ?? "" : ""
            };
            if (isEdit) priceBox.Value = (double)editing.Price;

            void SyncSpecs()
            {
                specBox.Items.Clear();
                specBox.Items.Add("（不限规格）");
                string item = itemBox.SelectedItem as string ?? "";
                foreach (string spec in catalog.Where(p => Same(p.Item, item))
                             .Select(p => p.Spec).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct())
                    specBox.Items.Add(spec);
                specBox.SelectedIndex = 0;

                unitBox.Items.Clear();
                foreach (string unit in catalog.Where(p => Same(p.Item, item))
                             .Select(p => p.PriceUnit).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct())
                    unitBox.Items.Add(unit);
                if (unitBox.Items.Count > 0) unitBox.SelectedIndex = 0;
            }

            void SyncPrice()
            {
                string item = itemBox.SelectedItem as string ?? "";
                string spec = specBox.SelectedIndex <= 0 ? "" : specBox.SelectedItem as string ?? "";
                string unit = unitBox.SelectedItem as string ?? "";
                var plan = catalog.FirstOrDefault(p => Same(p.Item, item) && Same(p.Spec ?? "", spec) && SameUnit(p.PriceUnit, unit))
                           ?? catalog.FirstOrDefault(p => Same(p.Item, item) && SameUnit(p.PriceUnit, unit));
                if (plan != null && double.IsNaN(priceBox.Value)) priceBox.Value = (double)plan.Price;
            }

            itemBox.SelectionChanged += (_, _) => { if (isEdit) return; priceBox.Value = double.NaN; SyncSpecs(); SyncPrice(); };
            specBox.SelectionChanged += (_, _) => { if (isEdit) return; priceBox.Value = double.NaN; SyncPrice(); };
            unitBox.SelectionChanged += (_, _) => { if (isEdit) return; priceBox.Value = double.NaN; SyncPrice(); };

            static void Pick(ComboBox box, string value)
            {
                for (int i = 0; i < box.Items.Count; i++)
                    if (Same(box.Items[i] as string, value)) { box.SelectedIndex = i; return; }
                if (box.Items.Count > 0) box.SelectedIndex = 0;
            }

            if (isEdit)
            {
                // 改价只改钱：项目/规格/单位锁定，避免一改就把这一行变成另一条产品线
                if (!string.IsNullOrWhiteSpace(editing.Item) && !itemBox.Items.Contains(editing.Item))
                    itemBox.Items.Add(editing.Item);
                Pick(itemBox, editing.Item);
                specBox.Items.Clear();
                specBox.Items.Add("（不限规格）");
                foreach (string spec in catalog.Where(p => Same(p.Item, editing.Item))
                             .Select(p => p.Spec).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct())
                    specBox.Items.Add(spec);
                // 目录里已经改过规格名时，把原值补进下拉，否则 Pick 会退回「不限规格」，
                // 保存就变成新增一条通吃价、旧那条还留着
                if (!string.IsNullOrWhiteSpace(editing.Spec) && !specBox.Items.Contains(editing.Spec))
                    specBox.Items.Add(editing.Spec);
                Pick(specBox, string.IsNullOrWhiteSpace(editing.Spec) ? "（不限规格）" : editing.Spec);

                unitBox.Items.Clear();
                foreach (string unit in catalog.Where(p => Same(p.Item, editing.Item))
                             .Select(p => p.PriceUnit).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct())
                    unitBox.Items.Add(unit);
                if (!unitBox.Items.Contains(editing.Unit)) unitBox.Items.Add(editing.Unit);
                Pick(unitBox, editing.Unit);
                priceBox.Value = (double)editing.Price;
            }
            else
            {
                if (_presetItem.Length > 0)
                {
                    for (int i = 0; i < itemBox.Items.Count; i++)
                        if (Same(itemBox.Items[i] as string, _presetItem)) { itemBox.SelectedIndex = i; break; }
                    _presetItem = "";
                }
                if (itemBox.SelectedIndex < 0 && itemBox.Items.Count > 0) itemBox.SelectedIndex = 0;
                SyncSpecs();
            }

            var hint = new TextBlock
            {
                Text = isEdit
                    ? "只改单价、备注和有效期；要换项目/规格，删掉这一行重加。"
                    : "只填单价，不支持按比例打折；规格留「不限规格」＝该品类通吃价。",
                FontSize = 11,
                Foreground = Res("Ink3Brush"),
                VerticalAlignment = VerticalAlignment.Bottom,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 4)
            };

            var save = new Button
            {
                Content = isEdit ? "保存改价" : "保存",
                Style = Primary(),
                FontSize = 12,
                Padding = new Thickness(14, 4, 14, 4)
            };
            var cancel = new Button { Content = "取消", Style = Ghost(), FontSize = 12, Padding = new Thickness(12, 4, 12, 4) };

            save.Click += (_, _) =>
            {
                string item = itemBox.SelectedItem as string ?? "";
                string unit = unitBox.SelectedItem as string ?? "";
                if (item.Length == 0 || unit.Length == 0)
                {
                    hint.Text = "先选项目和单位（项目来自「基础资料 › 项目产品」）。";
                    hint.Foreground = Res("DangerBrush");
                    return;
                }
                if (double.IsNaN(priceBox.Value) || priceBox.Value <= 0)
                {
                    hint.Text = "协议单价要填大于 0 的数。";
                    hint.Foreground = Res("DangerBrush");
                    return;
                }

                string? from = NormalizeDate(fromBox.Text);
                string? until = NormalizeDate(untilBox.Text);
                if (from == null || until == null)
                {
                    hint.Text = "日期按 2026-01-01 这样写，或干脆留空（留空＝不限）。";
                    hint.Foreground = Res("DangerBrush");
                    return;
                }
                if (from.Length > 0 && until.Length > 0 && string.CompareOrdinal(from, until) > 0)
                {
                    hint.Text = "失效日不能早于生效日。";
                    hint.Foreground = Res("DangerBrush");
                    return;
                }

                var row = new PriceAgreement
                {
                    OwnerType = ownerType,
                    Owner = owner,
                    Item = item,
                    Spec = specBox.SelectedIndex <= 0 ? "" : specBox.SelectedItem as string ?? "",
                    Unit = unit,
                    Price = (decimal)priceBox.Value,
                    Note = (noteBox.Text ?? "").Trim(),
                    ValidFrom = from,
                    ValidUntil = until
                };
                if (!TnyerpDb.SaveAgreement(row))
                {
                    hint.Text = "写入失败，请稍后重试。";
                    hint.Foreground = Res("DangerBrush");
                    return;
                }
                Audit.Log("协议价", ownerType == PriceAgreement.OwnerGroup ? "保存分组价" : "保存客户协议价",
                    owner, row.Item + " · " + row.SpecText + " · " + row.PriceText);
                _formOpen = false;
                _editing = null;
                ReloadAll(false);
                Controls.Toast.Show(this, owner + " · " + row.Item + " ¥" + row.Price.ToString("N2") + "/" + row.Unit
                    + (isEdit ? "（已覆盖原价）" : ""), isEdit ? "协议价已更新" : "协议价已保存");
            };
            cancel.Click += (_, _) => { _formOpen = false; _editing = null; RenderPane(); };

            var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8, Margin = new Thickness(0, 0, 0, 10) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            void Place(FrameworkElement el, int row, int col)
            {
                Grid.SetRow(el, row);
                Grid.SetColumn(el, col);
                grid.Children.Add(el);
            }
            Place(itemBox, 0, 0);
            Place(specBox, 0, 1);
            Place(unitBox, 0, 2);
            Place(priceBox, 0, 3);
            Place(noteBox, 0, 4);
            Place(fromBox, 1, 0);
            Place(untilBox, 1, 1);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Bottom };
            actions.Children.Add(save);
            actions.Children.Add(cancel);
            actions.Children.Add(hint);
            Grid.SetRow(actions, 2);
            Grid.SetColumnSpan(actions, 5);
            grid.Children.Add(actions);

            return new Border
            {
                Background = Res("TableHeaderBrush"),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 10),
                Child = grid
            };
        }

        // ─────────────────────────── 按钮

        private void OnAddAgreement(object sender, RoutedEventArgs e)
        {
            _editing = null;
            _formOpen = !_formOpen;
            RenderPane();
        }

        // ─────────────────────────── 左卡：就地建组 / 改名

        private void OnNewGroupHere(object sender, RoutedEventArgs e)
        {
            // 新建和改名共用一张表单，切换时把另一边的编辑态清掉
            _groupEditFrom = "";
            _groupFormOpen = !_groupFormOpen;
            RenderGroupFormHost();
        }

        /// <summary>改名：打开左卡表单并预填这个组的名字和备注。</summary>
        private void OnRenameGroup(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_groupName)) return;
            _groupEditFrom = _groupName;
            _groupFormOpen = true;
            RenderGroupFormHost();
        }

        /// <summary>删除：组里还挂着客户就不让删（按钮已置灰，这里是二次兜底）。</summary>
        private void OnDeleteGroup(object sender, RoutedEventArgs e)
        {
            var g = _groups.FirstOrDefault(x => Same(x.Name, _groupName));
            if (g == null) return;
            if (g.CustomerCount > 0)
            {
                Controls.Toast.Show(this, "「" + g.Name + "」还挂着 " + g.CustomerCount + " 家客户，先在客户档案里把客户改到别的组", "不能删除");
                return;
            }
            if (!TnyerpDb.DeleteCustomerGroup(g.Name))
            {
                Controls.Toast.Show(this, "删除失败，请稍后重试", "未能删除");
                return;
            }
            Audit.Log("协议价", "删除客户分组", g.Name, "同时清掉该组协议价");
            _groupFormOpen = false;
            _groupEditFrom = "";
            _groupName = "";
            ReloadAll(false);
            Controls.Toast.Show(this, "「" + g.Name + "」及其分组价已删除", "分组已删除");
        }

        private void RenderGroupFormHost()
        {
            bool show = _groupFormOpen && _tab == PageGroup;
            GroupFormHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            GroupFormHost.Child = show ? BuildCompactGroupForm(_groupEditFrom) : null;
            NewGroupButton.Content = _groupFormOpen ? "收起" : "＋ 新建分组";
        }

        /// <summary>左卡宽 286，建组表单只能竖排；建完直接选中新组，右表立刻可以填价。</summary>
        private FrameworkElement BuildCompactGroupForm(string editing)
        {
            bool renaming = !string.IsNullOrWhiteSpace(editing);
            var current = renaming ? _groups.FirstOrDefault(g => Same(g.Name, editing)) : null;
            var nameBox = new TextBox
            {
                Header = "分组名",
                Text = renaming ? editing : "",
                PlaceholderText = "如：教育局",
                MinHeight = 32,
                FontSize = 12
            };
            var noteBox = new TextBox
            {
                Header = "备注（可选）",
                Text = current?.Note ?? "",
                PlaceholderText = "如：教育系统年框，只对宣传类让价",
                MinHeight = 32,
                FontSize = 12
            };
            var hint = new TextBlock
            {
                FontSize = 11,
                Foreground = Res("Ink3Brush"),
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed
            };
            var save = new Button
            {
                Content = renaming ? "保存改名" : "建组",
                Style = Primary(),
                FontSize = 12,
                Padding = new Thickness(12, 4, 12, 4)
            };
            var cancel = new Button
            {
                Content = "取消",
                Style = Ghost(),
                FontSize = 12,
                Padding = new Thickness(10, 4, 10, 4)
            };

            save.Click += (_, _) =>
            {
                string name = (nameBox.Text ?? "").Trim();
                hint.Visibility = Visibility.Visible;
                hint.Foreground = Res("DangerBrush");
                if (name.Length == 0) { hint.Text = "分组名不能空。"; return; }
                // 改名时允许名字不动，只改备注；其它组重名才拦
                if (_groups.Any(g => Same(g.Name, name) && !(renaming && Same(g.Name, editing))))
                {
                    hint.Text = "已经有同名分组，换一个名字或直接选它。";
                    return;
                }

                var group = new CustomerGroup { Name = name, Note = (noteBox.Text ?? "").Trim() };
                if (!TnyerpDb.SaveCustomerGroup(group, renaming ? editing : null))
                {
                    hint.Text = "写入失败，请稍后重试。";
                    return;
                }
                Audit.Log("协议价", renaming ? "重命名客户分组" : "新建客户分组",
                    name, renaming ? "原：" + editing : group.Note);
                _groupName = name;
                _groupFormOpen = false;
                _groupEditFrom = "";
                _formOpen = false;
                ReloadAll(false);
                Controls.Toast.Show(this, renaming
                        ? "「" + name + "」已改名，分组价保留" + (Same(name, editing) ? "" : "，组内客户照常继承")
                        : "「" + name + "」已建好，右边整目录铺开，填价后保存",
                    renaming ? "分组已改名" : "分组已新建");
            };
            cancel.Click += (_, _) =>
            {
                _groupFormOpen = false;
                _groupEditFrom = "";
                RenderGroupFormHost();
            };

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            actions.Children.Add(save);
            actions.Children.Add(cancel);

            var stack = new StackPanel { Spacing = 6 };
            stack.Children.Add(nameBox);
            stack.Children.Add(noteBox);
            stack.Children.Add(actions);
            stack.Children.Add(hint);
            return stack;
        }

        /// <summary>离屏验收：切页签后再拍（--shot-detail=agreements）。</summary>
        /// <summary>
        /// 离屏验收（只改内存，不落库）：客户页造两行归组客户——一行挂 2 条专属价（显示「协 2」），
        /// 一行归组但没价（只显示组名，不写「无专属价」），旁边留一行「未归组」做对照。
        /// </summary>
        internal void ShotLeftRows()
        {
            _tab = 1;
            _formOpen = false;
            _editing = null;
            if (_customers.Count >= 3)
            {
                _customers[0].GroupName = "企业单位";
                _customers[1].GroupName = "企业单位";
                _customers[2].GroupName = "";
                _counts[PriceAgreement.OwnerCustomer + "|" + _customers[0].Name] = 2;
                _counts.Remove(PriceAgreement.OwnerCustomer + "|" + _customers[1].Name);
                _counts.Remove(PriceAgreement.OwnerCustomer + "|" + _customers[2].Name);
            }

            RenderTabs();
            RenderOwners();
            RenderPane();
        }

        /// <summary>
        /// 离屏验收（只改内存，不落库）：造两条「原客户已改名 / 已删除」的专属价，核对未认领入口与右栏。
        /// </summary>
        internal void ShotOrphans()
        {
            _tab = PageCustomer;
            _formOpen = false;
            _editing = null;
            _all.Add(new PriceAgreement
            {
                Id = -1, OwnerType = PriceAgreement.OwnerCustomer, Owner = "城东小学（旧名）",
                Item = "户外写真", Spec = "600×900 覆膜", Unit = "㎡", Price = 22m, Note = "改名前的年框价"
            });
            _all.Add(new PriceAgreement
            {
                Id = -2, OwnerType = PriceAgreement.OwnerCustomer, Owner = "妍彩图文（已删除）",
                Item = "名片", Spec = "", Unit = "盒", Price = 18m
            });
            _orphanMode = true;
            _customerName = "";
            RenderTabs();
            RenderOwners();
            RenderPane();
        }

        /// <summary>
        /// 离屏验收（只改内存）：在当前客户下造一条有效期内、一条已过期的专属价，
        /// 看右栏有没有把有效期写出来、过期的有没有变红。
        /// </summary>
        internal void ShotValidity()
        {
            _tab = PageCustomer;
            _formOpen = false;
            _editing = null;
            _orphanMode = false;
            string owner = _all.FirstOrDefault(a => Same(a.OwnerType, PriceAgreement.OwnerCustomer))?.Owner
                           ?? "城东小学";
            _customerName = owner;
            _all.Add(new PriceAgreement
            {
                Id = -3, OwnerType = PriceAgreement.OwnerCustomer, Owner = owner,
                Item = "户外写真", Spec = "600×900 覆膜", Unit = "㎡", Price = 22m,
                Note = "2026 年度价", ValidFrom = "2026-01-01", ValidUntil = "2026-12-31"
            });
            _all.Add(new PriceAgreement
            {
                Id = -4, OwnerType = PriceAgreement.OwnerCustomer, Owner = owner,
                Item = "名片", Spec = "", Unit = "盒", Price = 18m,
                Note = "去年的年框，已到期", ValidFrom = "2025-01-01", ValidUntil = "2025-12-31"
            });
            RenderTabs();
            RenderOwners();
            RenderPane();
        }

        /// <summary>离屏截图用：在客户专属页签下打开表单，看清「生效日/失效日」两个输入框。</summary>
        internal void ShotCustomerForm()
        {
            _tab = PageCustomer;
            _orphanMode = false;
            if (string.IsNullOrWhiteSpace(_customerName))
                _customerName = _all.FirstOrDefault(a => Same(a.OwnerType, PriceAgreement.OwnerCustomer))?.Owner ?? "";
            _editing = _all.FirstOrDefault(a => Same(a.OwnerType, PriceAgreement.OwnerCustomer) && Same(a.Owner, _customerName));
            _formOpen = true;
            RenderTabs();
            RenderOwners();
            RenderPane();
        }

        internal void ShotSetTab(int index)
        {
            _tab = index;
            _formOpen = false;
            _editing = null;
            _groupFormOpen = false;
            _groupEditFrom = "";
            RenderTabs();
            RenderGroupFormHost();
            RenderOwners();
            RenderPane();
        }

        /// <summary>离屏截图用：打开表单（edit=false 新增，true 改现有第一条）。</summary>
        internal void ShotForm(bool edit)
        {
            _formOpen = true;
            _editing = edit
                ? _all.FirstOrDefault(a => Same(a.OwnerType, PriceAgreement.OwnerGroup) && Same(a.Owner, _groupName))
                : null;
            RenderPane();
        }

        /// <summary>离屏截图用：打开左卡的就地建组表单。</summary>
        internal void ShotLeftGroupForm()
        {
            _tab = PageGroup;
            _groupEditFrom = "";
            _groupFormOpen = true;
            RenderGroupFormHost();
            RenderOwners();
            RenderPane();
        }

        /// <summary>离屏截图用：左卡表单切成「改名」形态。</summary>
        internal void ShotLeftRenameForm()
        {
            _tab = PageGroup;
            _groupEditFrom = _groupName;
            _groupFormOpen = true;
            RenderGroupFormHost();
            RenderOwners();
            RenderPane();
        }

        /// <summary>
        /// 离屏自检（--shot-detail=agreement-rename）：把一个空分组改名再改回来，
        /// 验证左卡「保存改名」走的 SaveCustomerGroup(oldName) 这条路真的落库。会写库，跑完还原备份。
        /// </summary>
        internal string ShotRenameProof()
        {
            var g = _groups.FirstOrDefault(x => x.CustomerCount == 0);
            if (g == null) return "RENAME PROOF: 没有空分组可试";
            string oldName = g.Name;
            string temp = oldName + "__t";
            bool forward = TnyerpDb.SaveCustomerGroup(new CustomerGroup { Name = temp, Note = g.Note }, oldName);
            bool back = forward && TnyerpDb.SaveCustomerGroup(new CustomerGroup { Name = oldName, Note = g.Note }, temp);
            ReloadAll(false);
            bool exists = _groups.Any(x => Same(x.Name, oldName));
            bool ghost = _groups.Any(x => Same(x.Name, temp));
            return "RENAME PROOF: " + oldName + " → " + temp + " → " + oldName
                + " | 改过去=" + forward + " 改回来=" + back
                + " | 原名在=" + exists + " 残留临时名=" + ghost
                + " | 现存=" + string.Join("/", _groups.Select(x => x.Name));
        }

        /// <summary>
        /// 离屏自检（--shot-detail=agreement-batch）：给当前分组填两条草稿再走真实的批量保存，
        /// 用来确认「铺开表 → 草稿 → 落库」这条链没断。会写库，只能对着备份库跑。
        /// </summary>
        internal string ShotBatchProof()
        {
            _tab = PageGroup;
            if (string.IsNullOrWhiteSpace(_groupName))
                _groupName = _groups.FirstOrDefault()?.Name ?? "";
            if (string.IsNullOrWhiteSpace(_groupName)) return "没有分组，跳过";

            var picks = _catalog.Where(p => p.PriceUnit == "㎡").Take(1)
                        .Concat(_catalog.Where(p => p.PriceUnit == "盒").Take(1))
                        .ToList();
            if (picks.Count == 0) picks = _catalog.Take(2).ToList();

            var lines = new List<string>();
            foreach (var p in picks)
            {
                string unit = p.PriceUnit;
                string key = DraftKey(_groupName, p.Item, p.Spec ?? "", unit);
                decimal price = Math.Round(p.Price * 0.8m, 2);
                _draft[key] = new Draft
                {
                    Group = _groupName,
                    Item = p.Item,
                    Spec = p.Spec ?? "",
                    Unit = unit,
                    Text = price.ToString("0.##")
                };
                lines.Add(p.Item + " → ¥" + price.ToString("N2") + "/" + unit);
            }

            var (ok, del, bad, touched) = SaveBatchCore();
            var after = TnyerpDb.LoadAgreements(PriceAgreement.OwnerGroup, _groupName);
            return "分组=" + _groupName + " 写入=" + ok + " 清除=" + del + " 跳过=" + bad
                   + " | 输入: " + string.Join("，", lines)
                   + " | 回读: " + (after.Count == 0 ? "空"
                       : string.Join("，", after.Select(a => a.Item + " ¥" + a.Price.ToString("N2") + "/" + a.Unit)));
        }
    }
}