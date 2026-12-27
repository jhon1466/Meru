<div align="center">

<img src="assets/logo.png" alt="Meru" width="160" />

# Meru

**Muv-Luv Girls Garden X（PC）私服，附带 GM Tools**

[![Release](https://img.shields.io/github/v/release/jhon1466/Meru?style=for-the-badge&color=b5173f&label=release)](https://github.com/jhon1466/Meru/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/jhon1466/Meru/total?style=for-the-badge&color=52525b)](https://github.com/jhon1466/Meru/releases)
[![Last commit](https://img.shields.io/github/last-commit/jhon1466/Meru?style=for-the-badge&color=a3a3a3)](https://github.com/jhon1466/Meru/commits)

![.NET](https://img.shields.io/badge/.NET-10.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)
![C#](https://img.shields.io/badge/C%23-server-239120?style=for-the-badge)
![SQLite](https://img.shields.io/badge/SQLite-database-003B57?style=for-the-badge&logo=sqlite&logoColor=white)
![Rust](https://img.shields.io/badge/Rust-GM%20Tools-B7410E?style=for-the-badge&logo=rust&logoColor=white)
![BepInEx](https://img.shields.io/badge/BepInEx-6-4B5563?style=for-the-badge)
![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?style=for-the-badge)

<a href="https://github.com/jhon1466/Meru/releases/latest"><img src="https://img.shields.io/badge/%E4%B8%8B%E8%BD%BD%20Meru%20GM%20Tools-b5173f?style=for-the-badge&logo=github&logoColor=white" alt="下载 Meru GM Tools" /></a>
<a href="https://discord.gg/sfPVdxpv98"><img src="https://img.shields.io/badge/%E5%8A%A0%E5%85%A5%20Discord-5865F2?style=for-the-badge&logo=discord&logoColor=white" alt="Discord" /></a>
<a href="https://ko-fi.com/jhon1466"><img src="https://img.shields.io/badge/%E5%9C%A8%20Ko--fi%20%E6%94%AF%E6%8C%81%E6%88%91-FF5E5B?style=for-the-badge&logo=ko-fi&logoColor=white" alt="在 Ko-fi 支持我" /></a>

[Español](README.md) · [English](README.en.md) · **中文** · [日本語](README.ja.md)

</div>

<div align="center">

<a href="https://discord.gg/sfPVdxpv98"><img src="https://img.shields.io/badge/Discord-%E5%8A%A0%E5%85%A5%20Discord-5865F2?style=for-the-badge&logo=discord&logoColor=white&labelColor=404EED" alt="Discord" height="40" /></a>

有疑问、发现错误或有想法？欢迎加入 **Discord 服务器**：这里会发布更新公告、反馈问题并提供安装帮助。

</div>

> **Meru 免费且禁止商用。** 如果有人把它卖给你（闲鱼、淘宝或其他店铺），你被骗了：请申请退款并举报卖家。唯一的官方下载渠道是本仓库。

---

适用于 **Muv-Luv Girls Garden X** EROLABS PC 客户端（版本 **95**）的私服，使用 C#（.NET 10）和 SQLite 数据库编写；另附 **Meru GM Tools**，一款负责安装、更新和管理一切的桌面应用（Tauri + Rust + SolidJS）。

> 本项目为非营利项目，仅用于学习与保存目的。与 KMS、EROLABS 及 Muv-Luv 版权方无任何关联。**不包含游戏客户端，也不包含其图片、语音或剧情场景**：你需要自备 PC 客户端。本游戏仅限 18 岁以上人士。

---

## 推荐方式：Meru GM Tools

**无需安装 .NET，也无需自己编译。** 每个版本由 GitHub 编译，Meru GM Tools 会下载、校验并安装到 `%LOCALAPPDATA%\MeruServer`，不会改动你的存档。

1. 从 [Releases](https://github.com/jhon1466/Meru/releases) 下载 `Meru-GM-Tools.exe` 并打开。程序会请求管理员权限。
2. 如果没有自动找到游戏，请在 **Server → Game** 中选择游戏文件夹。BepInEx 和 Meru 插件会自动安装到该文件夹。
3. 点击 **Start server**。
4. 点击 **Open the game**。首次使用时，在登录窗口中创建账号。这是本地账号，不是你的 EROLABS 账号。

首次启动游戏需要几分钟，因为 BepInEx 要准备文件。

想回到官方服务器时，停止服务器并照常打开游戏即可：Meru 关闭时，插件不会做任何改动。

---

## Meru GM Tools

| 页面 | 用途 |
|---|---|
| **Server** | 启动、停止、打开游戏、更新服务器和游戏、备份 |
| **Accounts** | 个人资料，每个角色的等级、稀有度和好感度，密码，每日限制，删除账号 |
| **Give** | 发放角色、道具、回忆、宝石和金钱 |
| **Codes** | 创建可在游戏内兑换的礼包码 |
| **Scenes** | 选择主线剧情的 A/B 路线、解锁剧情、查看缺少文件的剧情并查找新场景 |
| **Android** | 生成手机版 APK 并通过 USB 安装 |
| **Log** | 服务器活动与错误 |

界面语言：**西班牙语和英语**。

### Android

在 **Android → Create APK** 中，GM Tools 会下载官方 APK，并加入服务器和你电脑上的剧情文件，然后通过 USB 安装，或由你把文件复制到手机。游戏无需电脑即可运行，拥有独立账号，并可与官方版共存。在游戏中点击 EROLABS 悬浮按钮，即可打开手机版 GM Tools：账号、角色、发放、剧情、修改密码、切换或删除账号以及语言。手机上的服务器也可在此更新；游戏本体更新时则需要重新生成 APK。需要 Android 8 或更高版本、64 位 ARM，以及用于加载图片和语音的网络。

> 卸载应用会删除手机上的存档。新版本可直接覆盖安装并保留存档。

### 更新

- **服务器和 GM Tools：** 每 15 分钟检查一次。服务器关闭时自动安装，也可点击 **Update** 按钮。安装前会先备份存档。
- **游戏：** 每小时检查一次官方页面，只下载有变动的文件，并可退回上一版本。
- **场景：** 服务器启动时及每 15 分钟检查一次。

---

## 状态

### 可用
- [x] 注册、登录和多个本地账号
- [x] 存档保存在 SQLite 中，每次更新前自动备份
- [x] 角色：等级、稀有度、好感度、模块、齿轮、OS 和 Level Link
- [x] 队伍、回忆、背景、音乐和个人资料
- [x] 主线剧情、模拟战、迷宫和演习
- [x] 抽卡、心愿单，以及宝石和金币商店
- [x] 任务、通行证、登录奖励、志愿活动和每日重置
- [x] 好友、社团、排行榜和礼包码
- [x] 缺少文件的剧情会显示为锁定，而不会报错
- [x] 无需电脑即可在 Android 上游玩

### 待完成
- [ ] Total War、Zartum War、MG Battle、Grand Prix 和联合演习
- [ ] 社团战和小游戏
- [ ] 更改迷宫的负面效果
- [ ] 缺失的场景（主要是回忆剧情）
- [ ] 离线游玩：图片和语音来自官方 CDN

---

## 手动编译

仅在需要开发时使用。

| 需求 | 说明 |
|---|---|
| 系统 | Windows 10/11 x64 |
| [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) | 服务器和插件 |
| [Node.js](https://nodejs.org) 24 和 [Rust](https://rustup.rs) | GM Tools |

```powershell
# GM Tools + 服务器，输出到 release 文件夹
powershell -ExecutionPolicy Bypass -File scripts/build-release.ps1

# 仅服务器
dotnet run --project src/Meru
```

### 结构

| 路径 | 内容 |
|---|---|
| `src/Meru` | ASP.NET Core 服务器和 GM API（`/api/gm/*`，仅限本机） |
| `src/Meru.ClientRedirect` | 将游戏连接到 Meru 的 BepInEx 插件 |
| `gm-tools` | Meru GM Tools（Tauri 2 + Astro + SolidJS） |
| `android` | Android 启动界面与服务器启动器 |
| `data` | 服务器使用的游戏数据表 |
| `scripts` | 完整版本的编译脚本 |
| `.github/workflows` | 编译并发布到 Releases |

技术细节见 [`docs/DESARROLLO.md`](docs/DESARROLLO.md)（西班牙语）。

---

## 致谢

- takoyune 的 [GardenSandbox-Scenes](https://github.com/takoyune/GardenSandbox-Scenes)：场景存档。
- [BepInEx](https://github.com/BepInEx/BepInEx)：插件加载。
- 由 [KDAB](https://github.com/KDAB/android_openssl) 编译的 [OpenSSL](https://www.openssl.org) 与 [SQLite](https://sqlite.org)：Android 服务器。

---

## 许可证

Meru 采用 **PolyForm Noncommercial License 1.0.0** 发布（见 [`LICENSE`](LICENSE)）。

允许个人使用、研究、业余项目及任何其他非商业用途。**任何商业用途**（出售本软件、将其捆绑进付费产品或用于付费服务）都需要获得作者的书面许可。

本许可证适用于 Meru 的代码。游戏及其角色、名称、数据和图片归各自所有者所有。
