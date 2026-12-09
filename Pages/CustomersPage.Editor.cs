using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TNYERP.Data;
using TNYERP.Models;
using TNYERP.Services;

namespace TNYERP.Pages
{
    /// <summary>
    /// 「编辑客户」的标签页版本（v0.9.45）：基本信息 / 联系人 / 协议价 / 账户与流水。
    /// 只有「基本信息」走保存按钮；联系人、协议价是即时落库，免得改了还要记得再点保存。
    /// </summary>
    public sealed partial class CustomersPage
    {
        private Brush Res(string key) => (Brush)Application.Current.Resources[key];

        /// <summary>字段标题统一用 TextBlock 画：ContentDialog 里的默认前景色在离屏渲染时不可见，
        /// 而且各控件自带的 Header 字号偏大，这里统一 12px、Ink2。</summary>
        private TextBlock Head(string text) => new TextBlock
        {
            Text = text,
            FontSize = 12,
            Foreground = Res("Ink2Brush"),
            Margin = new Thickness(0, 0, 0, 4)
        };

        /// <summary>打开编辑弹窗。<paramref name="initialTab"/> 指定先停在哪一页（0 基本信息 / 1 联系人 / 2 协议价 / 3 账户与流水），
        /// 行菜单的「联系人」就是靠它一步到位，不再单开一个小弹窗。</summary>
        private async System.Threading.Tasks.Task<bool> ShowCustomerEditorTabs(Customer existing, int initialTab = 0)
        {
            if (existing == null) return false;

            string oldName = existing.Name;
            bool saved = false;

            // ───────── 基本信息 ─────────
            var nameBox = new TextBox { Header = Head("客户名称 *"), Text = existing.Name };
            var contactBox = new TextBox { Header = Head("联系人"), Text = existing.Contact };
            var phoneBox = new TextBox { Header = Head("电话"), Text = existing.Phone };

            var settlementBox = new ComboBox { Header = Head("结算方式"), HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var s in new[] { "现结", "月结 30 天", "预付 50%", "内部" }) settlementBox.Items.Add(s);
            settlementBox.SelectedItem = existing.Settlement;
            if (settlementBox.SelectedIndex < 0) settlementBox.SelectedIndex = 0;

            var groupBox = new ComboBox { Header = Head("客户分组（协议价按组继承）"), HorizontalAlignment = HorizontalAlignment.Stretch };
            void FillGroups()
            {
                string keep = groupBox.SelectedItem as string ?? existing.GroupName ?? "";
                groupBox.Items.Clear();
                groupBox.Items.Add(NoGroup);
                foreach (var g in TnyerpDb.LoadCustomerGroups()) groupBox.Items.Add(g.Name);
                if (!string.IsNullOrWhiteSpace(keep) && groupBox.Items.Contains(keep)) groupBox.SelectedItem = keep;
                else groupBox.SelectedIndex = 0;
            }
            FillGroups();

            var tierBox = new ComboBox { Header = Head("客户分级"), HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var s in new[] { AutoTier, CustomerTier.HighValue, CustomerTier.Normal, CustomerTier.Dormant })
                tierBox.Items.Add(s);
            tierBox.SelectedIndex = existing.ManualTier
                ? Math.Max(0, new[] { AutoTier, CustomerTier.HighValue, CustomerTier.Normal, CustomerTier.Dormant }.ToList().IndexOf(existing.Tier))
                : 0;

            var enabledSwitch = new ToggleSwitch
            {
                Header = Head("状态"),
                OnContent = "启用",
                OffContent = "停用",
                IsOn = existing.Enabled,
                VerticalAlignment = VerticalAlignment.Bottom
            };

            var ruleHint = new TextBlock
            {
                Text = "规则分级：" + CustomerTier.Compute(existing) + " · 累计 " + existing.SpendText
                       + " · 最近 " + existing.LastOrderText
                       + " · 高价值阈值 ¥" + CustomerTier.HighValueThreshold.ToString("N0"),
                FontSize = 11,
                Foreground = Res("Ink3Brush"),
                TextWrapping = TextWrapping.Wrap
            };

            var error = new TextBlock
            {
                Foreground = Res("DangerBrush"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed
            };

            var basic = new Grid { ColumnSpacing = 12, RowSpacing = 10, Margin = new Thickness(2, 12, 2, 0) };
            basic.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            basic.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < 3; i++) basic.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            AddEditorField(basic, nameBox, 0, 0);
            AddEditorField(basic, contactBox, 0, 1);
            AddEditorField(basic, phoneBox, 1, 0);
            AddEditorField(basic, settlementBox, 1, 1);
            AddEditorField(basic, groupBox, 2, 0);
            AddEditorField(basic, tierBox, 2, 1);

            var basicPane = new StackPanel { Spacing = 10 };
            basicPane.Children.Add(basic);
            basicPane.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 14,
                Children = { enabledSwitch, ruleHint }
            });
            basicPane.Children.Add(new TextBlock
            {
                Text = "这一页改完点「保存修改」生效；右边三页的改动是即时写入的，关掉窗口也不会丢。",
                FontSize = 11,
                Foreground = Res("Ink3Brush"),
                TextWrapping = TextWrapping.Wrap
            });
            basicPane.Children.Add(error);

            // ───────── 联系人 ─────────
            var contactsPane = BuildContactsPane(existing, out _, 780);

            // ───────── 协议价 ─────────
            var pricePane = BuildAgreementPane(existing, groupBox);

            // ───────── 账户与流水 ─────────
            var accountPane = BuildAccountPane(existing);

            var tabs = new TabView
            {
                Height = 470,
                IsAddTabButtonVisible = false,
                TabWidthMode = TabViewWidthMode.SizeToContent,
                CanReorderTabs = false
            };

            foreach (var (header, content) in new (string, FrameworkElement)[]
                     {
                         ("基本信息", basicPane), ("联系人", contactsPane),
                         ("协议价", pricePane), ("账户与流水", accountPane)
                     })
            {
                var item = new TabViewItem
                {
                    Header = header,
                    IsClosable = false,
                    Content = new ScrollViewer
                    {
                        Content = content,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
                    }
                };
                tabs.TabItems.Add(item);
            }

            var contentRoot = new StackPanel { Width = 820, Children = { tabs } };
            ShotRoot = contentRoot;
            ShotTabs = tabs;

            var dialog = new ContentDialog
            {
                Title = "编辑客户 · " + existing.Name,
                Content = contentRoot,
                PrimaryButtonText = "保存修改",
                CloseButtonText = "关闭",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.XamlRoot
            };
            dialog.Resources["ContentDialogMinWidth"] = 880.0;
            dialog.Resources["ContentDialogMaxWidth"] = 960.0;
            ShotDialog = dialog;

            // 主按钮跟着页签走：只有在「基本信息」才叫「保存修改」。
            // 其余三页是即时落库的，按钮只是「看完关掉」，所以显示「完成」——避免用户以为必须回第一页再保存。
            void SyncPrimary()
            {
                // ContentDialog 开着的时候只改文案，DefaultButton 不跟着动，免得运行时改焦点出岔子
                dialog.PrimaryButtonText = tabs.SelectedIndex == 0 ? "保存修改" : "完成";
            }
            tabs.SelectionChanged += (_, _) => SyncPrimary();
            SyncPrimary();

            // 在非基本信息页点「完成」：基本信息没动过就直接关，不写库、不留审计噪音。
            bool BasicChanged()
            {
                string group = (groupBox.SelectedItem as string ?? NoGroup) == NoGroup ? "" : (groupBox.SelectedItem as string);
                string tierChoice = tierBox.SelectedItem as string ?? AutoTier;
                return !string.Equals((nameBox.Text ?? "").Trim(), existing.Name ?? "", StringComparison.Ordinal)
                       || !string.Equals((contactBox.Text ?? "").Trim(), existing.Contact ?? "", StringComparison.Ordinal)
                       || !string.Equals((phoneBox.Text ?? "").Trim(), existing.Phone ?? "", StringComparison.Ordinal)
                       || !string.Equals(settlementBox.SelectedItem as string ?? "", existing.Settlement ?? "", StringComparison.Ordinal)
                       || !string.Equals(group ?? "", existing.GroupName ?? "", StringComparison.Ordinal)
                       || !string.Equals(tierChoice, AutoTier, StringComparison.Ordinal) != existing.ManualTier
                       || enabledSwitch.IsOn != existing.Enabled;
            }

            dialog.PrimaryButtonClick += (_, args) =>
            {
                // 「完成」分支：只有基本信息被动过才走保存，否则纯关闭
                if (tabs.SelectedIndex != 0 && !BasicChanged()) return;

                string name = (nameBox.Text ?? "").Trim();
                if (name.Length == 0)
                {
                    ShowError(error, "客户名称不能为空。");
                    args.Cancel = true;
                    return;
                }
                if (_all.Any(x => x != existing && string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)))
                {
                    ShowError(error, name + " 已在客户档案里，请直接搜索后开单。");
                    args.Cancel = true;
                    return;
                }

                string settlement = settlementBox.SelectedItem as string ?? "现结";
                string group = (groupBox.SelectedItem as string ?? NoGroup) == NoGroup ? "" : (groupBox.SelectedItem as string);
                string tierChoice = tierBox.SelectedItem as string ?? AutoTier;
                bool manual = tierChoice != AutoTier;

                var draft = new Customer
                {
                    Id = existing.Id,
                    Name = name,
                    Contact = (contactBox.Text ?? "").Trim(),
                    Phone = (phoneBox.Text ?? "").Trim(),
                    Settlement = settlement,
                    GroupName = group ?? "",
                    Tier = manual ? tierChoice : CustomerTier.Compute(existing.Spend, existing.LastOrder),
                    ManualTier = manual,
                    Spend = existing.Spend,
                    Stored = existing.Stored,
                    LastOrder = existing.LastOrder,
                    CreatedAt = existing.CreatedAt ?? DateTime.Now,
                    Enabled = enabledSwitch.IsOn
                };

                if (!TnyerpDb.UpdateCustomer(draft, oldName))
                {
                    ShowError(error, "客户修改未写入数据库，请稍后重试。");
                    args.Cancel = true;
                    return;
                }

                bool renamed = !string.Equals(oldName, name, StringComparison.OrdinalIgnoreCase);
                CopyCustomer(draft, existing);
                var mirror = SampleData.Customers.FirstOrDefault(x => string.Equals(x.Name, oldName, StringComparison.OrdinalIgnoreCase));
                if (mirror != null) CopyCustomer(draft, mirror);
                else SampleData.Customers.Add(draft);
                ReloadCustomersFromDb();
                if (renamed) RenameReferencesInMemory(oldName, name);
                SyncPrimaryContactFromCustomer(draft);
                Audit.Log("客户", renamed ? "编辑客户并改名" : "编辑客户", draft.Name,
                    draft.Contact + " · " + draft.Phone + " · " + draft.Settlement
                    + (string.IsNullOrWhiteSpace(draft.GroupName) ? "" : " · 分组 " + draft.GroupName)
                    + " · " + draft.Tier + (draft.ManualTier ? "（手动指定）" : "（规则）"));

                saved = true;
                CustomerTier.RefreshAll(_all);
                ApplyFilter();
            };

            // 行菜单「联系人」直接停在第 2 页
            tabs.SelectedIndex = Math.Clamp(initialTab, 0, tabs.TabItems.Count - 1);
            SyncPrimary();

            await dialog.ShowAsync();
            return saved;
        }

        private const string NoGroup = "（不分组）";

        // ── 离屏验收钩子：浮层内容不在页面可视树里，--shot-detail=customer 靠这两个引用逐页渲染 ──
        public static FrameworkElement ShotRoot { get; private set; }
        public static TabView ShotTabs { get; private set; }
        public static ContentDialog ShotDialog { get; private set; }

        internal void ShotOpenEditor()
        {
            var target = CustomerTable.SelectedItem as Customer ?? _rows.FirstOrDefault();
            if (target == null) return;
            _ = ShowCustomerEditorTabs(target);
        }

        /// <summary>离屏验收：走行菜单「联系人」那条路，验证停在第二页、主按钮变「完成」。</summary>
        internal void ShotOpenContacts()
        {
            var target = CustomerTable.SelectedItem as Customer ?? _rows.FirstOrDefault();
            if (target == null) return;
            _ = ShowCustomerEditorTabs(target, 1);
        }

        /// <summary>
        /// 协议价页：先定「这家客户归哪个组」，再维护客户专属价，下面列出从组继承来的价。
        /// 取价顺序在页面里写明白，避免以后有人以为客户价被分组价覆盖了。
        /// </summary>
        private FrameworkElement BuildAgreementPane(Customer customer, ComboBox groupBox)
        {
            var root = new StackPanel { Spacing = 8, Margin = new Thickness(2, 12, 2, 0), Width = 780 };

            var head = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = GridLength.Auto } } };
            var headText = new TextBlock
            {
                Text = "客户专属价（优先级最高，覆盖分组价）",
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Res("InkBrush"),
                VerticalAlignment = VerticalAlignment.Center
            };
            var addBtn = new Button
            {
                Content = "＋ 添加协议价",
                Style = (Style)Application.Current.Resources["GhostButtonStyle"],
                FontSize = 12,
                Padding = new Thickness(10, 4, 10, 4)
            };
            // 客户归了组才有分组价可维护；没归组时按钮置灰并说明原因
            var groupBtn = new Button
            {
                Content = "去维护分组价",
                Style = (Style)Application.Current.Resources["GhostButtonStyle"],
                FontSize = 12,
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(8, 0, 0, 0),
                IsEnabled = !string.IsNullOrWhiteSpace(customer.GroupName)
            };
            ToolTipService.SetToolTip(groupBtn, string.IsNullOrWhiteSpace(customer.GroupName)
                ? "这家客户还没归组，先在「基本信息」选个分组"
                : "按分组批量让价，组内客户自动继承");
            groupBtn.Click += (_, _) =>
            {
                string group = customer.GroupName ?? "";
                if (group.Length == 0) return;
                ShotDialog?.Hide();
                App.MainWindowRef?.GoToAgreements(group: group);
            };
            Grid.SetColumn(addBtn, 1);
            head.Children.Add(headText);
            head.Children.Add(addBtn);
            Grid.SetColumn(groupBtn, 2);
            head.Children.Add(groupBtn);
            root.Children.Add(head);

            var list = new StackPanel { Spacing = 0 };
            root.Children.Add(AgreementHeader());
            root.Children.Add(list);

            var hint = new TextBlock
            {
                Text = "取价：专属 → 分组 → 目录；规格空＝通用价",
                FontSize = 11,
                Foreground = Res("Ink3Brush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            };
            root.Children.Add(hint);

            var groupTitle = new TextBlock
            {
                Text = "继承自分组",
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Res("InkBrush"),
                Margin = new Thickness(0, 10, 0, 2)
            };
            root.Children.Add(groupTitle);
            var groupList = new StackPanel { Spacing = 0 };
            root.Children.Add(AgreementHeader());
            root.Children.Add(groupList);

            // 行内新增表单：ContentDialog 里不能再弹 ContentDialog，所以就地展开
            var form = new Border
            {
                Visibility = Visibility.Collapsed,
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 4, 0, 6),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                BorderBrush = Res("LineBrush")
            };

            var catalog = OrderProductCatalog.Load();
            var itemBox = new ComboBox { Header = "项目", MinWidth = 190 };
            foreach (string item in catalog.Select(p => p.Item).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct())
                itemBox.Items.Add(item);
            var specBox = new ComboBox { Header = "规格", MinWidth = 170 };
            var unitBox = new ComboBox { Header = "单位", MinWidth = 80 };
            var priceBox = new NumberBox { Header = "协议单价", SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, SmallChange = 1 };
            var noteBox = new TextBox { Header = "备注", PlaceholderText = "如：年框合同 / 学校项目" };

            void SyncSpecs()
            {
                specBox.Items.Clear();
                specBox.Items.Add("（不限规格）");
                string item = itemBox.SelectedItem as string ?? "";
                foreach (string spec in catalog.Where(p => string.Equals(p.Item, item, StringComparison.OrdinalIgnoreCase))
                             .Select(p => p.Spec).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct())
                    specBox.Items.Add(spec);
                specBox.SelectedIndex = 0;

                unitBox.Items.Clear();
                foreach (string unit in catalog.Where(p => string.Equals(p.Item, item, StringComparison.OrdinalIgnoreCase))
                             .Select(p => p.Unit).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct())
                    unitBox.Items.Add(unit);
                if (unitBox.Items.Count > 0) unitBox.SelectedIndex = 0;
            }

            void SyncPrice()
            {
                string item = itemBox.SelectedItem as string ?? "";
                string spec = specBox.SelectedIndex <= 0 ? "" : specBox.SelectedItem as string;
                string unit = unitBox.SelectedItem as string ?? "";
                var plan = catalog.FirstOrDefault(p => string.Equals(p.Item, item, StringComparison.OrdinalIgnoreCase)
                                                       && string.Equals(p.Spec ?? "", spec ?? "", StringComparison.OrdinalIgnoreCase)
                                                       && string.Equals(p.Unit, unit, StringComparison.OrdinalIgnoreCase))
                           ?? catalog.FirstOrDefault(p => string.Equals(p.Item, item, StringComparison.OrdinalIgnoreCase)
                                                          && string.Equals(p.Unit, unit, StringComparison.OrdinalIgnoreCase));
                if (plan != null && double.IsNaN(priceBox.Value)) priceBox.Value = (double)plan.Price;
            }

            itemBox.SelectionChanged += (_, _) => { SyncSpecs(); };
            specBox.SelectionChanged += (_, _) => SyncPrice();
            unitBox.SelectionChanged += (_, _) => SyncPrice();
            if (itemBox.Items.Count > 0) itemBox.SelectedIndex = 0;

            var saveBtn = new Button { Content = "保存这一行", Style = (Style)Application.Current.Resources["PrimaryButtonStyle"], FontSize = 12, Padding = new Thickness(12, 4, 12, 4) };
            var cancelBtn = new Button { Content = "取消", Style = (Style)Application.Current.Resources["GhostButtonStyle"], FontSize = 12, Padding = new Thickness(10, 4, 10, 4) };

            var formGrid = new Grid { ColumnSpacing = 8, RowSpacing = 8, Margin = new Thickness(0, 2, 0, 8) };
            formGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
            formGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            formGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
            formGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
            formGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
            for (int i = 0; i < 2; i++) formGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            AddEditorField(formGrid, itemBox, 0, 0);
            AddEditorField(formGrid, specBox, 0, 1);
            AddEditorField(formGrid, unitBox, 0, 2);
            AddEditorField(formGrid, priceBox, 0, 3);
            AddEditorField(formGrid, noteBox, 0, 4);
            Grid.SetColumnSpan(saveBtn, 1);
            var formActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { saveBtn, cancelBtn } };
            Grid.SetColumn(formActions, 3);
            Grid.SetColumnSpan(formActions, 2);
            Grid.SetRow(formActions, 1);
            formGrid.Children.Add(formActions);
            form.Child = formGrid;
            root.Children.Insert(2, form);

            void RenderRows()
            {
                list.Children.Clear();
                var mine = TnyerpDb.LoadAgreements(PriceAgreement.OwnerCustomer, customer.Name);
                if (mine.Count == 0)
                {
                    list.Children.Add(new TextBlock
                    {
                        Text = "还没给这家客户单独定价，默认走" + (string.IsNullOrWhiteSpace(customer.GroupName) ? "项目产品目录价。" : "「" + customer.GroupName + "」的分组价。"),
                        FontSize = 12,
                        Foreground = Res("Ink3Brush"),
                        Padding = new Thickness(6, 10, 6, 10)
                    });
                }
                foreach (var a in mine) list.Children.Add(AgreementRow(a, null, RenderRows));

                groupList.Children.Clear();
                string group = customer.GroupName ?? "";
                if (string.IsNullOrWhiteSpace(group))
                {
                    groupList.Children.Add(new TextBlock
                    {
                        Text = "这家客户还没归组。归组后自动继承该组协议价，「基本信息」页可改。",
                        FontSize = 12,
                        Foreground = Res("Ink3Brush"),
                        Padding = new Thickness(6, 8, 6, 8)
                    });
                    return;
                }
                var inherited = TnyerpDb.LoadAgreements(PriceAgreement.OwnerGroup, group);
                if (inherited.Count == 0)
                {
                    groupList.Children.Add(new TextBlock
                    {
                        Text = "「" + group + "」还没有维护分组价。",
                        FontSize = 12,
                        Foreground = Res("Ink3Brush"),
                        Padding = new Thickness(6, 8, 6, 8)
                    });
                    return;
                }
                foreach (var a in inherited) groupList.Children.Add(AgreementRow(a, group, null, true));
            }

            addBtn.Click += (_, _) =>
            {
                form.Visibility = Visibility.Visible;
                priceBox.Value = double.NaN;
                noteBox.Text = "";
                SyncSpecs();
                itemBox.Focus(FocusState.Programmatic);
            };
            cancelBtn.Click += (_, _) => form.Visibility = Visibility.Collapsed;
            saveBtn.Click += (_, _) =>
            {
                string item = itemBox.SelectedItem as string ?? "";
                string unit = unitBox.SelectedItem as string ?? "";
                if (string.IsNullOrWhiteSpace(item) || string.IsNullOrWhiteSpace(unit))
                {
                    hint.Text = "先选项目与单位（项目和单位来自「基础资料 › 项目产品」）。";
                    hint.Foreground = Res("DangerBrush");
                    return;
                }
                if (double.IsNaN(priceBox.Value) || priceBox.Value <= 0)
                {
                    hint.Text = "协议单价要填大于 0 的数。";
                    hint.Foreground = Res("DangerBrush");
                    return;
                }

                var row = new PriceAgreement
                {
                    OwnerType = PriceAgreement.OwnerCustomer,
                    Owner = customer.Name,
                    Item = item,
                    Spec = specBox.SelectedIndex <= 0 ? "" : specBox.SelectedItem as string ?? "",
                    Unit = unit,
                    Price = (decimal)priceBox.Value,
                    Note = (noteBox.Text ?? "").Trim()
                };
                if (!TnyerpDb.SaveAgreement(row))
                {
                    hint.Text = "写入失败，请稍后重试。";
                    hint.Foreground = Res("DangerBrush");
                    return;
                }
                Audit.Log("协议价", "保存客户协议价", customer.Name, row.Item + " · " + row.SpecText + " · " + row.PriceText);
                hint.Foreground = Res("Ink3Brush");
                hint.Text = "取价：专属 → 分组 → 目录；规格空＝通用价";
                form.Visibility = Visibility.Collapsed;
                RenderRows();
            };

            // 分组改了（基本信息页下拉）要同步这一页的继承列表
            groupBox.SelectionChanged += (_, _) =>
            {
                string picked = (groupBox.SelectedItem as string ?? NoGroup) == NoGroup ? "" : groupBox.SelectedItem as string;
                if (string.Equals(picked ?? "", customer.GroupName ?? "", StringComparison.OrdinalIgnoreCase)) return;
                customer.GroupName = picked ?? "";
                RenderRows();
            };

            RenderRows();
            return root;
        }

        /// <summary>协议价列宽：项目 / 规格 / 单位 / 单价 / 备注，最后一列放操作。</summary>
        private static readonly double[] AgreementCols = { 132, 152, 52, 92, 158 };

        /// <summary>协议价表头，跟 AgreementRow 共用列宽，避免新同事看不出哪列是什么。</summary>
        private FrameworkElement AgreementHeader()
        {
            var grid = new Grid
            {
                ColumnSpacing = 10,
                Padding = new Thickness(6, 4, 6, 4),
                BorderThickness = new Thickness(0, 0, 0, 1),
                BorderBrush = Res("LineBrush")
            };
            foreach (double w in AgreementCols)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            void H(int col, string text, TextAlignment align = TextAlignment.Left, int span = 1)
            {
                var block = new TextBlock
                {
                    Text = text,
                    FontSize = 11,
                    Foreground = Res("Ink3Brush"),
                    TextAlignment = align,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = col == 3 ? new Thickness(0, 0, 10, 0) : new Thickness(0)
                };
                Grid.SetColumn(block, col);
                Grid.SetColumnSpan(block, span);
                grid.Children.Add(block);
            }
            H(0, "项目");
            H(1, "规格");
            H(2, "单位");
            H(3, "协议单价", TextAlignment.Right);
            H(4, "备注");
            H(5, "来源 / 操作", TextAlignment.Right);
            return grid;
        }

        /// <summary>一行协议价：项目 / 规格 / 单位 / 单价 / 备注 / 操作。「继承自分组」的行只读。</summary>
        private FrameworkElement AgreementRow(PriceAgreement a, string groupName, Action reload, bool inherited = false)
        {
            var grid = new Grid
            {
                ColumnSpacing = 10,
                Padding = new Thickness(6, 7, 6, 7),
                BorderThickness = new Thickness(0, 0, 0, 1),
                BorderBrush = Res("LineBrush")
            };
            foreach (double w in AgreementCols)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            void Cell(int col, string text, bool bold = false, bool right = false)
            {
                var block = new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(text) ? "—" : text,
                    FontSize = 12,
                    FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                    Foreground = bold ? Res("InkBrush") : Res("Ink2Brush"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextAlignment = right ? TextAlignment.Right : TextAlignment.Left,
                    Margin = col == 3 ? new Thickness(0, 0, 10, 0) : new Thickness(0)
                };
                Grid.SetColumn(block, col);
                grid.Children.Add(block);
            }

            Cell(0, a.Item, true);
            Cell(1, a.SpecText);
            Cell(2, a.Unit);
            Cell(3, "¥" + a.Price.ToString("N2"), true, true);
            Cell(4, a.Note);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
            if (inherited)
            {
                actions.Children.Add(new TextBlock
                {
                    Text = "分组价",
                    FontSize = 11,
                    Foreground = Res("Ink3Brush"),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            else
            {
                var del = new Button
                {
                    Content = "删除",
                    Style = (Style)Application.Current.Resources["GhostButtonStyle"],
                    FontSize = 12,
                    MinWidth = 56,
                    Height = 30,
                    Padding = new Thickness(10, 0, 10, 0),
                    VerticalContentAlignment = VerticalAlignment.Center
                };
                del.Click += (_, _) =>
                {
                    if (!TnyerpDb.DeleteAgreement(a.Id)) return;
                    Audit.Log("协议价", "删除客户协议价", a.Owner, a.Item + " · " + a.SpecText + " · " + a.PriceText);
                    reload?.Invoke();
                };
                actions.Children.Add(del);
            }
            Grid.SetColumn(actions, 5);
            Grid.SetColumnSpan(actions, 2);
            grid.Children.Add(actions);
            return grid;
        }

        /// <summary>小表头：列宽 0 表示自适应剩余宽度，跟数据行保持一致。</summary>
        private FrameworkElement MiniHeader(double[] widths, string[] labels, TextAlignment[] aligns)
        {
            var grid = new Grid
            {
                ColumnSpacing = 8,
                Padding = new Thickness(6, 4, 6, 4),
                BorderThickness = new Thickness(0, 0, 0, 1),
                BorderBrush = Res("LineBrush")
            };
            for (int i = 0; i < widths.Length; i++)
                grid.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = widths[i] <= 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(widths[i])
                });
            for (int i = 0; i < labels.Length && i < widths.Length; i++)
            {
                var block = new TextBlock
                {
                    Text = labels[i],
                    FontSize = 11,
                    Foreground = Res("Ink3Brush"),
                    TextAlignment = aligns[i],
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(block, i);
                grid.Children.Add(block);
            }
            return grid;
        }

        /// <summary>长文本截断，避免一列把右边几列挤没。</summary>
        private static string ClipText(string text, int max)
        {
            if (string.IsNullOrWhiteSpace(text)) return "—";
            return text.Length <= max ? text : text.Substring(0, max - 1) + "…";
        }

        /// <summary>流水时间只显示「MM-dd HH:mm」，年份在本页没意义。</summary>
        private static string ShortTime(string at)
        {
            if (string.IsNullOrWhiteSpace(at)) return "—";
            return at.Length >= 16 ? at.Substring(5, 11) : at;
        }

        /// <summary>账户与流水：消费 / 储值 / 未收三个数 + 最近几单 + 最近几笔收款。</summary>
        private FrameworkElement BuildAccountPane(Customer customer)
        {
            var root = new StackPanel { Spacing = 12, Margin = new Thickness(2, 12, 2, 0), Width = 780 };

            decimal unpaid = TnyerpDb.LoadCustomerUnpaid(customer.Name);
            var orders = TnyerpDb.LoadOrdersOfCustomer(customer.Name, 6);
            var payments = TnyerpDb.LoadPaymentsByCustomer(customer.Name, 6);

            var kpi = new Grid { ColumnSpacing = 10 };
            for (int i = 0; i < 4; i++) kpi.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            void Kpi(int col, string label, string value, Brush brush)
            {
                var card = new Border
                {
                    Background = Res("CardBrush"),
                    BorderThickness = new Thickness(1),
                    BorderBrush = Res("LineBrush"),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12, 9, 12, 9)
                };
                card.Child = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        new TextBlock { Text = label, FontSize = 11, Foreground = Res("Ink3Brush") },
                        new TextBlock { Text = value, FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = brush }
                    }
                };
                Grid.SetColumn(card, col);
                kpi.Children.Add(card);
            }
            Kpi(0, "累计消费", customer.SpendText, Res("InkBrush"));
            Kpi(1, "储值余额", customer.StoredText, Res("InkBrush"));
            Kpi(2, "应收未收", "¥" + unpaid.ToString("N2"), unpaid > 0 ? Res("DangerBrush") : Res("InkBrush"));
            Kpi(3, "有效工单", orders.Count + " 单", Res("InkBrush"));
            root.Children.Add(kpi);

            root.Children.Add(new TextBlock
            {
                Text = "最近订单",
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Res("InkBrush"),
                Margin = new Thickness(0, 4, 0, 0)
            });

            var orderList = new StackPanel { Spacing = 0 };
            orderList.Children.Add(MiniHeader(new double[] { 132, 0, 92, 104, 66 }, new[] { "单号", "内容", "金额", "已收", "状态" },
                new[] { TextAlignment.Left, TextAlignment.Left, TextAlignment.Right, TextAlignment.Right, TextAlignment.Right }));
            if (orders.Count == 0)
            {
                orderList.Children.Add(new TextBlock { Text = "还没有开单记录。", FontSize = 12, Foreground = Res("Ink3Brush"), Padding = new Thickness(6, 8, 6, 8) });
            }
            foreach (var o in orders)
            {
                var row = new Grid
                {
                    ColumnSpacing = 8,
                    Padding = new Thickness(6, 7, 6, 7),
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    BorderBrush = Res("LineBrush"),
                    ColumnDefinitions =
                    {
                        new ColumnDefinition { Width = new GridLength(132) },
                        new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                        new ColumnDefinition { Width = new GridLength(92) },
                        new ColumnDefinition { Width = new GridLength(104) },
                        new ColumnDefinition { Width = new GridLength(66) }
                    }
                };
                var no = new TextBlock { Text = o.No, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Res("BrandBrush"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                var what = new TextBlock { Text = ClipText(o.Item + (string.IsNullOrWhiteSpace(o.Spec) ? "" : " · " + o.Spec), 30), FontSize = 12, Foreground = Res("Ink2Brush"), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center };
                var amount = new TextBlock { Text = "¥" + o.Amount.ToString("N2"), FontSize = 12, Foreground = Res("InkBrush"), TextAlignment = TextAlignment.Right, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
                var paid = new TextBlock { Text = "¥" + o.Paid.ToString("N2"), FontSize = 12, Foreground = o.Paid >= o.Amount ? Res("OkBrush") : Res("Ink3Brush"), TextAlignment = TextAlignment.Right, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
                var status = new TextBlock { Text = o.Status, FontSize = 11, Foreground = Res("Ink2Brush"), TextAlignment = TextAlignment.Right, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(no, 0); Grid.SetColumn(what, 1); Grid.SetColumn(amount, 2);
                Grid.SetColumn(paid, 3); Grid.SetColumn(status, 4);
                row.Children.Add(no); row.Children.Add(what); row.Children.Add(amount);
                row.Children.Add(paid); row.Children.Add(status);
                orderList.Children.Add(row);
            }
            root.Children.Add(orderList);

            root.Children.Add(new TextBlock
            {
                Text = "收款流水（最近 " + payments.Count + " 笔）",
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Res("InkBrush"),
                Margin = new Thickness(0, 6, 0, 0)
            });
            var payList = new StackPanel { Spacing = 0 };
            payList.Children.Add(MiniHeader(new double[] { 132, 150, 0, 96 }, new[] { "单号", "时间", "方式 / 备注", "金额" },
                new[] { TextAlignment.Left, TextAlignment.Left, TextAlignment.Left, TextAlignment.Right }));
            if (payments.Count == 0)
            {
                payList.Children.Add(new TextBlock { Text = "还没有收款记录。", FontSize = 12, Foreground = Res("Ink3Brush"), Padding = new Thickness(6, 8, 6, 8) });
            }
            foreach (var p in payments)
            {
                var row = new Grid
                {
                    ColumnSpacing = 8,
                    Padding = new Thickness(6, 6, 6, 6),
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    BorderBrush = Res("LineBrush"),
                    ColumnDefinitions =
                    {
                        new ColumnDefinition { Width = new GridLength(130) },
                        new ColumnDefinition { Width = new GridLength(150) },
                        new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                        new ColumnDefinition { Width = new GridLength(96) }
                    }
                };
                var no = new TextBlock { Text = p.OrderNo, FontSize = 12, Foreground = Res("Ink2Brush"), VerticalAlignment = VerticalAlignment.Center };
                var at = new TextBlock { Text = ShortTime(p.At), FontSize = 11, Foreground = Res("Ink3Brush"), VerticalAlignment = VerticalAlignment.Center };
                var method = new TextBlock { Text = string.IsNullOrWhiteSpace(p.Method) ? "—" : p.Method, FontSize = 12, Foreground = Res("Ink2Brush"), VerticalAlignment = VerticalAlignment.Center };
                var amount = new TextBlock { Text = "¥" + p.Amount.ToString("N2"), FontSize = 12, Foreground = Res("OkBrush"), TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(no, 0); Grid.SetColumn(at, 1); Grid.SetColumn(method, 2); Grid.SetColumn(amount, 3);
                row.Children.Add(no); row.Children.Add(at); row.Children.Add(method); row.Children.Add(amount);
                payList.Children.Add(row);
            }
            root.Children.Add(payList);

            return root;
        }
    }
}