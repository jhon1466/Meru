<div align="center">

<img src="assets/logo.png" alt="Meru" width="160" />

# Meru

**Muv-Luv Girls Garden X (PC) private server with GM Tools**

[![Release](https://img.shields.io/github/v/release/jhon1466/Meru?style=for-the-badge&color=b5173f&label=release)](https://github.com/jhon1466/Meru/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/jhon1466/Meru/total?style=for-the-badge&color=52525b)](https://github.com/jhon1466/Meru/releases)
[![Last commit](https://img.shields.io/github/last-commit/jhon1466/Meru?style=for-the-badge&color=a3a3a3)](https://github.com/jhon1466/Meru/commits)

![.NET](https://img.shields.io/badge/.NET-10.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)
![C#](https://img.shields.io/badge/C%23-server-239120?style=for-the-badge)
![SQLite](https://img.shields.io/badge/SQLite-database-003B57?style=for-the-badge&logo=sqlite&logoColor=white)
![Rust](https://img.shields.io/badge/Rust-GM%20Tools-B7410E?style=for-the-badge&logo=rust&logoColor=white)
![BepInEx](https://img.shields.io/badge/BepInEx-6-4B5563?style=for-the-badge)
![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?style=for-the-badge)

<a href="https://github.com/jhon1466/Meru/releases/latest"><img src="https://img.shields.io/badge/Download%20Meru%20GM%20Tools-b5173f?style=for-the-badge&logo=github&logoColor=white" alt="Download Meru GM Tools" /></a>
<a href="https://discord.gg/sfPVdxpv98"><img src="https://img.shields.io/badge/Join%20Discord-5865F2?style=for-the-badge&logo=discord&logoColor=white" alt="Discord" /></a>
<a href="https://ko-fi.com/jhon1466"><img src="https://img.shields.io/badge/Support%20me%20on%20Ko--fi-FF5E5B?style=for-the-badge&logo=ko-fi&logoColor=white" alt="Support me on Ko-fi" /></a>

[Español](README.md) · **English** · [中文](README.zh.md) · [日本語](README.ja.md)

</div>

<div align="center">

<a href="https://discord.gg/sfPVdxpv98"><img src="https://img.shields.io/badge/Discord-Join%20Discord-5865F2?style=for-the-badge&logo=discord&logoColor=white&labelColor=404EED" alt="Discord" height="40" /></a>

Questions, bugs or ideas? Join the **Discord server**: news are announced there, bugs get reported and you can get help installing.

</div>

> **Meru is free and noncommercial.** If someone sold it to you, you were scammed: ask for a refund and report the seller. The only official download is this repository.

---

A private **Muv-Luv Girls Garden X** server for the EROLABS PC client (version **95**), written in C# (.NET 10) with an SQLite database, plus **Meru GM Tools**, a desktop app (Tauri + Rust + SolidJS) that installs, updates and manages everything.

> Nonprofit project made for educational and preservation purposes. It is not affiliated with KMS, EROLABS or the Muv-Luv rights holders. **It does not include the game client, nor its images, voices or scenes**: you need your own PC client. The game is for adults (18+) only.

---

## Recommended: Meru GM Tools

**No need to install .NET or build anything.** GitHub builds every version, and Meru GM Tools downloads, verifies and installs it into `%LOCALAPPDATA%\MeruServer` without touching your save.

1. Download `Meru-GM-Tools.exe` from [Releases](https://github.com/jhon1466/Meru/releases) and open it. It asks for administrator rights.
2. In **Server → Game**, choose the game folder if it was not found automatically. BepInEx and the Meru plugin are installed there for you.
3. Press **Start server**.
4. Press **Open the game**. In the login window, create your account the first time. It is a local account, not your EROLABS one.

The first launch takes a few minutes because BepInEx prepares its files.

To return to the official server, stop the server and open the game as usual: with Meru off, the plugin changes nothing.

---

## Meru GM Tools

| Section | What it does |
|---|---|
| **Server** | Start, stop, open the game, update the server and the game, backups |
| **Accounts** | Profile, level, rarity and affection of each character, password, daily limits and account deletion |
| **Give** | Characters, items, memories, gems and money |
| **Codes** | Create gift codes to redeem in the game |
| **Scenes** | Choose route A or B of the story, unlock episodes, see which ones lack their file and look for new scenes |
| **Android** | Create the APK for the phone and install it by USB |
| **Log** | Server activity and errors |

Available in **Spanish and English**.

### Android

In **Android → Create APK**, GM Tools downloads the official APK and adds the server and the scenes of your PC. It then installs it by USB, or you copy the file to the phone. The game works without the PC, with its own accounts, and can live next to the official one. Inside the game, EROLABS' floating button opens a GM Tools for the phone: account, characters, deliveries, scenes, password, switching or deleting the account, and language. The server on the phone is updated from there too; a new version of the game does need another APK. Requires Android 8 or later, 64-bit ARM, and internet for images and voices.

> Uninstalling the app deletes the save on the phone. New versions install over the old one and keep it.

### Updates

- **Server and GM Tools:** checked every 15 minutes. They install themselves while the server is off, or with the **Update** button. The save is backed up first.
- **Game:** the official page is checked every hour and only the changed files are downloaded. You can go back to the previous version.
- **Scenes:** checked when the server starts and every 15 minutes.

---

## Status

### Working
- [x] Registration, login and several local accounts
- [x] Save stored in SQLite, backed up before every update
- [x] Characters: level, rarity, affection, modules, gears, OS and Level Link
- [x] Parties, memories, backgrounds, music and profile
- [x] Story, simulations, maze and Exercises
- [x] Gacha, wish list and gem/gold shop
- [x] Missions, passes, login bonuses, volunteering and daily reset
- [x] Friends, circles, rankings and gift codes
- [x] Episodes without a file show as locked instead of failing
- [x] Play on Android without the PC

### Pending
- [ ] Total War, Zartum War, MG Battle, Grand Prix and Joint Exercises
- [ ] Circle battles and minigames
- [ ] Changing maze afflictions
- [ ] Missing scenes, mostly from memories
- [ ] Playing offline: images and voices come from the official CDN

---

## Building by hand

Only needed for development.

| Requirement | Detail |
|---|---|
| System | Windows 10/11 x64 |
| [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) | server and plugin |
| [Node.js](https://nodejs.org) 24 and [Rust](https://rustup.rs) | GM Tools |

```powershell
# GM Tools + server, into the release folder
powershell -ExecutionPolicy Bypass -File scripts/build-release.ps1

# Server only
dotnet run --project src/Meru
```

### Structure

| Path | Contents |
|---|---|
| `src/Meru` | ASP.NET Core server and GM API (`/api/gm/*`, this PC only) |
| `src/Meru.ClientRedirect` | BepInEx plugin that connects the game to Meru |
| `gm-tools` | Meru GM Tools (Tauri 2 + Astro + SolidJS) |
| `android` | Start screen and server launcher for Android |
| `data` | Game tables used by the server |
| `scripts` | Full release build |
| `.github/workflows` | Build and publishing to Releases |

Technical details are in [`docs/DESARROLLO.md`](docs/DESARROLLO.md) (Spanish).

---

## Credits

- [GardenSandbox-Scenes](https://github.com/takoyune/GardenSandbox-Scenes) by takoyune: scene archive.
- [BepInEx](https://github.com/BepInEx/BepInEx): plugin loading.
- [OpenSSL](https://www.openssl.org) built by [KDAB](https://github.com/KDAB/android_openssl) and [SQLite](https://sqlite.org): server on Android.

---

## License

Meru is released under the **PolyForm Noncommercial License 1.0.0** (see [`LICENSE`](LICENSE)).

Personal use, research, hobby projects and any other noncommercial purpose are allowed. **Any commercial use** (selling the software, bundling it into a paid product or running it as part of a paid service) requires a written license from the author.

The license covers Meru's code. The game, its characters, names, data and images belong to their owners.
