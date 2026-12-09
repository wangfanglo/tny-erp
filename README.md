## 特能印图文快印 ERP v0.9.80（2026-12-09）

面向图文快印门店的本地单机 ERP：开单、报价、工单、生产、外协、客户、协议价、收银财务一体化。数据保存在本机，不联网、不上传。
<img width="684" height="481" alt="63f7d80b5b732478111de535bb959860_0Y7fqWRJgW43fs8KTUkgBQieCKPq0D6j7vNPhFEc1i8e5hcEQRAE4a6D6P8H8ZgrrE8tD9cAAAAASUVORK5CYII=" src="https://github.com/user-attachments/assets/d48d50a2-01af-46c0-8531-b86dd8b1ecfb" />
<img width="1484" height="924" alt="34a9065a8c69d00ef167f64fb759c63c_wFbCPwAHnstswAAAABJRU5ErkJggg==" src="https://github.com/user-attachments/assets/a6d0a4f2-6ab6-4308-b99a-ce76572836d9" />
<img width="1484" height="924" alt="f775969ac2315e1c7626299173cb7777_ZmAuSZIkSZIkSdLIwFySJEmSJEmSpJGBuSRJkiRJkiRJIwNzSZIkSZIkSZKGYfgLhff1aaR667kAAAAASUVORK5CYII=" src="https://github.com/user-attachments/assets/aa0049e1-96e3-4043-9605-f11945480fd4" />

### 本次更新

**新增**
- （例：产品 Excel 导入，13 类 105 条常用模板）
- （例：新手手册 HTML / PDF，随安装包放到桌面）

**改进**
- （例：版本号改为动态读取，界面不再硬编码）
- （例：登录首装强制改掉默认密码 888888）

**修复**
- （例：临时图标异常退出残留）

### 安装

1. 下载 `TNYERP-Setup-X.Y.Z.exe`，双击安装。
2. 默认目录 `D:\Program Files\TNYERP`，安装包自带运行库，无需另装 .NET / Windows App SDK。
3. 首次登录：管理员 / 初始密码 `888888`，进门必须改密。
4. 完整教程见桌面“特能印帮助及导入模板”文件夹里的新手手册，或仓库 README。

### 从旧版本升级

- 直接覆盖安装即可，业务数据保存在 `%LOCALAPPDATA%\TNYERP\data\tnyerp.db`，不会被安装包覆盖。
- 升级前建议先到“系统设置 › 账套与备份”点一次“立即备份整账套”。

### 文件

| 文件 | 说明 |
|---|---|
| `TNYERP-Setup-X.Y.Z.exe` | 完整安装包（含运行库，私有部署） |
| `TNYERP新手使用手册.pdf` | 离线图文手册 |
| `特能印-项目产品导入模板.xlsx` | 13 类 105 条常用产品模板 |

### 已知问题 / 说明

- 系统没有密码找回入口，请务必记住改后的密码。
- 部分旧账套的界面布局记忆可能需要点右上角齿轮“恢复默认列宽”。
- 本项目免费提供、按现状使用，不提供售后与数据恢复服务。

### 许可与赞助

MIT License，可免费商用、修改、分发。赞助完全自愿，“关于”页两张二维码是唯一官方入口，不构成服务承诺。
