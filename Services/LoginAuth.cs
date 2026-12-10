using System;
using System.Collections.Generic;
using System.Linq;
using TNYERP.Models;

namespace TNYERP.Services
{
    /// <summary>
    /// 登录校验（v0.9.71）：员工档案里早就存了 PBKDF2 密码，但一直没有界面去用它，
    /// 等于「设了密码却谁都能进」。这里把校验抽成纯函数，界面只管显示，单测只管对错。
    /// </summary>
    public static class LoginAuth
    {
        /// <summary>首次安装时默认管理员的初始密码；登录窗在没改过之前会把它写在界面上。</summary>
        public const string DefaultAdminPassword = "888888";

        /// <summary>这个账号是不是还在用初始密码——是的话登录窗要提示怎么改。</summary>
        public static bool UsesDefaultPassword(Employee employee) =>
            employee != null && employee.HasPassword
            && PasswordHasher.Verify(DefaultAdminPassword, employee.PasswordHash, employee.PasswordSalt);

        /// <summary>
        /// 强制改密时的取密码规则（v0.9.73）：至少 6 位、两遍一致、不能还是默认密码。
        /// 通过返回 null，否则返回给用户看的中文原因。
        /// </summary>
        public static string ValidateNewPassword(string password, string confirm)
        {
            string a = (password ?? "").Trim();
            string b = (confirm ?? "").Trim();
            if (a.Length < 6) return "新密码至少 6 位。";
            if (string.Equals(a, DefaultAdminPassword, StringComparison.Ordinal)) return "不能用默认密码，换一个。";
            if (!string.Equals(a, b, StringComparison.Ordinal)) return "两次输入不一致。";
            return null;
        }

        public enum Result
        {
            Ok,             // 通过
            NoUser,         // 没选/没有这个员工
            Disabled,       // 已停用
            NoPassword,     // 还没设密码，进不去
            WrongPassword   // 密码错
        }

        /// <summary>按姓名找人并校验密码。姓名与密码前后空格会被去掉。</summary>
        public static Result Verify(IEnumerable<Employee> employees, string name, string password, out Employee found)
        {
            // out 只有一个含义：真正通过的人。失败一律 null，调用方不用再去看 result 才敢用它。
            found = null;
            string who = (name ?? "").Trim();
            if (who.Length == 0) return Result.NoUser;

            var person = (employees ?? Enumerable.Empty<Employee>())
                .FirstOrDefault(e => e != null && string.Equals((e.Name ?? "").Trim(), who, StringComparison.OrdinalIgnoreCase));
            if (person == null) return Result.NoUser;
            if (!person.Active) return Result.Disabled;
            if (!person.HasPassword) return Result.NoPassword;

            if (!PasswordHasher.Verify((password ?? "").Trim(), person.PasswordHash, person.PasswordSalt))
                return Result.WrongPassword;

            found = person;
            return Result.Ok;
        }

        /// <summary>失败时说给用户听的一句话；成功返回空串。</summary>
        public static string Message(Result result, string name)
        {
            switch (result)
            {
                case Result.NoUser:
                    return "先选一个员工账号。";
                case Result.Disabled:
                    return "「" + name + "」已停用，找管理员在「系统设置 › 员工管理」里恢复。";
                case Result.NoPassword:
                    return "「" + name + "」还没设登录密码，请管理员在「系统设置 › 员工管理」里设置。";
                case Result.WrongPassword:
                    return "密码不对，再试一次。";
                default:
                    return "";
            }
        }
    }

    /// <summary>当前登录的人。主窗口按它的角色决定左栏能看到什么。</summary>
    public static class Session
    {
        public static Employee Operator { get; private set; }

        public static bool SignedIn => Operator != null;

        public static string OperatorName => Operator?.Name ?? "";

        /// <summary>员工角色，统一成标题栏那四个叫法；店长/管理员都算「管理员（全部）」。</summary>
        public static string RoleText
        {
            get
            {
                string role = (Operator?.Role ?? "").Trim();
                if (Operator?.IsAdmin == true || role == "管理员" || role == "店长" || role.Length == 0)
                    return "管理员（全部）";
                return role;
            }
        }

        /// <summary>管理员可以切角色看别的岗位视角，其他人只能看自己的。</summary>
        public static bool CanSwitchRole => Operator == null || Operator.IsAdmin || RoleText == "管理员（全部）";

        public static void SignIn(Employee employee) => Operator = employee;

        public static void SignOut() => Operator = null;
    }
}