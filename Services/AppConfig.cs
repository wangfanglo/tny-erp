using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using TNYERP.Data;
using TNYERP.Models;

namespace TNYERP.Services
{
    /// <summary>
    /// 本地账套配置：员工、打印模板、经营参数。
    /// 运行期全部读写 data\tnyerp.db；旧 config/*.json 仅在首次升级时导入一次并归档。
    /// </summary>
    public static class AppConfig
    {
        public static readonly string RootDir = AppPaths.RootDir;
        public static readonly string ConfigDir = AppPaths.ConfigDir;

        private static readonly JsonSerializerOptions LegacyJson = new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static ObservableCollection<Employee> Employees { get; private set; } = new();
        public static PrintTemplate Template { get; private set; } = new();
        public static ShopOptions Shop { get; private set; } = new();

        /// <summary>员工 / 模板 / 经营参数任一变化后触发，页面据此刷新。</summary>
        public static event Action Changed;

        static AppConfig() => Load();

        public static void Load()
        {
            Directory.CreateDirectory(ConfigDir);
            try
            {
                SettingsDb.Initialize();

                var employees = SettingsDb.LoadEmployees();
                if (employees.Count == 0)
                {
                    var legacy = ReadLegacy<List<Employee>>("employees.json");
                    employees = legacy ?? DefaultEmployees();
                    SettingsDb.SaveEmployees(employees);
                    if (legacy != null) ArchiveLegacy("employees.json");
                }
                Employees = new ObservableCollection<Employee>(employees);
                EnsureDefaultAdmin();

                Template = SettingsDb.LoadTemplate();
                if (Template == null)
                {
                    Template = ReadLegacy<PrintTemplate>("template.json") ?? new PrintTemplate();
                    SettingsDb.SaveTemplate(Template);
                    ArchiveLegacy("template.json");
                }

                Shop = SettingsDb.LoadShop();
                if (Shop == null)
                {
                    Shop = ReadLegacy<ShopOptions>("shop.json") ?? new ShopOptions();
                    SettingsDb.SaveShop(Shop);
                    ArchiveLegacy("shop.json");
                }
            }
            catch (Exception ex)
            {
                // 数据库不可用时本次会话退回旧 JSON/默认值，但绝不写回坏库。
                StorageAlert.Report("读取本机账套设置", ex);
                Employees = ReadLegacy<List<Employee>>("employees.json") is { Count: > 0 } saved
                    ? new ObservableCollection<Employee>(saved)
                    : new ObservableCollection<Employee>(DefaultEmployees());
                Template = ReadLegacy<PrintTemplate>("template.json") ?? new PrintTemplate();
                Shop = ReadLegacy<ShopOptions>("shop.json") ?? new ShopOptions();
            }
        }

        /// <summary>
        /// 首次安装只建一个管理员，并给初始密码——其余角色由管理员进系统后自己建。
        /// 登录窗只列「在职且已设密码」的账号，所以这里必须把密码一并种进去，否则首装无人可登。
        /// </summary>
        private static List<Employee> DefaultEmployees()
        {
            var (hash, salt) = PasswordHasher.Create(LoginAuth.DefaultAdminPassword);
            return new List<Employee>
            {
                new Employee
                {
                    Name = "管理员", Role = "管理员", Active = true, IsAdmin = true,
                    Joined = DateTime.Now.ToString("yyyy-MM-dd"),
                    PasswordHash = hash, PasswordSalt = salt
                }
            };
        }

        /// <summary>
        /// 老账套没有 IsAdmin 标记时，把第一个店长（或第一位员工）升级为默认管理员。
        /// 只允许一个默认管理员；其角色固定回最高权限，保证系统始终有可用的管理入口。
        /// </summary>
        private static void EnsureDefaultAdmin()
        {
            bool changed = false;
            var admins = Employees.Where(x => x.IsAdmin).ToList();
            Employee admin = admins.FirstOrDefault();

            if (admin == null)
            {
                admin = Employees.FirstOrDefault(x => x.Role == "店长" || x.Role == "管理员")
                        ?? Employees.FirstOrDefault();
                if (admin == null)
                {
                    admin = new Employee { Name = "管理员", Role = "管理员", Active = true, Joined = DateTime.Now.ToString("yyyy-MM-dd") };
                    Employees.Add(admin);
                }
                admin.IsAdmin = true;
                changed = true;
            }

            foreach (var extra in admins.Skip(1))
            {
                extra.IsAdmin = false;
                changed = true;
            }

            if (admin.Role != "管理员")
            {
                admin.Role = "管理员";
                changed = true;
            }

            if (changed) SaveEmployees();
        }

        public static void SaveEmployees()
        {
            try
            {
                SettingsDb.SaveEmployees(Employees);
            }
            catch (Exception ex)
            {
                StorageAlert.Report("保存员工到账套库", ex);
            }
            Changed?.Invoke();
        }

        public static void SaveTemplate()
        {
            try
            {
                SettingsDb.SaveTemplate(Template);
            }
            catch (Exception ex)
            {
                StorageAlert.Report("保存打印模板", ex);
            }
            Changed?.Invoke();
        }

        public static void SaveShop()
        {
            try
            {
                SettingsDb.SaveShop(Shop);
            }
            catch (Exception ex)
            {
                StorageAlert.Report("保存经营参数", ex);
            }
            Changed?.Invoke();
        }

        public static void ResetTemplate()
        {
            Template = new PrintTemplate();
            SaveTemplate();
        }

        public static void ResetShop()
        {
            Shop = new ShopOptions();
            SaveShop();
        }

        /// <summary>整账套备份（数据库 + 布局 + 导出配置）一张 zip，落到导出目录。</summary>
        public static string Backup()
        {
            Directory.CreateDirectory(Export.Dir);
            string file = Path.Combine(Export.Dir,
                "TNYERP账套_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".zip");
            try
            {
                if (File.Exists(file)) File.Delete(file);
                ZipFile.CreateFromDirectory(RootDir, file, CompressionLevel.Optimal, false, Encoding.UTF8);
                return file;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("备份失败：" + ex.Message, ex);
            }
        }

        /// <summary>读取旧版 JSON；只用于首次升级和数据库不可用时的只读兜底。</summary>
        internal static T ReadLegacy<T>(string name) where T : class
        {
            try
            {
                string path = Path.Combine(ConfigDir, name);
                if (!File.Exists(path)) return null;
                return JsonSerializer.Deserialize<T>(File.ReadAllText(path, Encoding.UTF8), LegacyJson);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>迁移成功或确认数据库已有数据后，把旧 JSON 改名归档，避免下次误读。</summary>
        internal static void ArchiveLegacy(string name)
        {
            try
            {
                string path = Path.Combine(ConfigDir, name);
                if (!File.Exists(path)) return;
                string backup = path + ".migrated-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Move(path, backup, false);
            }
            catch
            {
                // 归档失败不阻断迁移；数据库已经是运行期唯一数据源。
            }
        }
    }
}
