<div align="center">

<img src="assets/logo.png" alt="Meru" width="160" />

# Meru

**Muv-Luv Girls Garden X（PC）プライベートサーバー（GM Tools 付き）**

[![Release](https://img.shields.io/github/v/release/jhon1466/Meru?style=for-the-badge&color=b5173f&label=release)](https://github.com/jhon1466/Meru/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/jhon1466/Meru/total?style=for-the-badge&color=52525b)](https://github.com/jhon1466/Meru/releases)
[![Last commit](https://img.shields.io/github/last-commit/jhon1466/Meru?style=for-the-badge&color=a3a3a3)](https://github.com/jhon1466/Meru/commits)

![.NET](https://img.shields.io/badge/.NET-10.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)
![C#](https://img.shields.io/badge/C%23-server-239120?style=for-the-badge)
![SQLite](https://img.shields.io/badge/SQLite-database-003B57?style=for-the-badge&logo=sqlite&logoColor=white)
![Rust](https://img.shields.io/badge/Rust-GM%20Tools-B7410E?style=for-the-badge&logo=rust&logoColor=white)
![BepInEx](https://img.shields.io/badge/BepInEx-6-4B5563?style=for-the-badge)
![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?style=for-the-badge)

<a href="https://github.com/jhon1466/Meru/releases/latest"><img src="https://img.shields.io/badge/Meru%20GM%20Tools%20%E3%82%92%E3%83%80%E3%82%A6%E3%83%B3%E3%83%AD%E3%83%BC%E3%83%89-b5173f?style=for-the-badge&logo=github&logoColor=white" alt="Meru GM Tools をダウンロード" /></a>
<a href="https://discord.gg/sfPVdxpv98"><img src="https://img.shields.io/badge/Discord%20%E3%81%AB%E5%8F%82%E5%8A%A0-5865F2?style=for-the-badge&logo=discord&logoColor=white" alt="Discord" /></a>
<a href="https://ko-fi.com/jhon1466"><img src="https://img.shields.io/badge/Ko--fi%20%E3%81%A7%E6%94%AF%E6%8F%B4-FF5E5B?style=for-the-badge&logo=ko-fi&logoColor=white" alt="Ko-fi で支援" /></a>

[Español](README.md) · [English](README.en.md) · [中文](README.zh.md) · **日本語**

</div>

<div align="center">

<a href="https://discord.gg/sfPVdxpv98"><img src="https://img.shields.io/badge/Discord-Discord%20%E3%81%AB%E5%8F%82%E5%8A%A0-5865F2?style=for-the-badge&logo=discord&logoColor=white&labelColor=404EED" alt="Discord" height="40" /></a>

質問・不具合・アイデアがあれば **Discord サーバー**へどうぞ。最新情報のお知らせ、不具合の報告、インストールのサポートを行っています。

</div>

> **Meru は無料・非商用です。** 誰かから購入した場合は詐欺です。返金を求め、販売者を通報してください。公式の配布元はこのリポジトリだけです。

---

**Muv-Luv Girls Garden X** の EROLABS 版 PC クライアント（バージョン **95**）向けプライベートサーバーです。C#（.NET 10）と SQLite データベースで書かれており、すべてをインストール・更新・管理するデスクトップアプリ **Meru GM Tools**（Tauri + Rust + SolidJS）が付属します。

> 教育・保存目的の非営利プロジェクトです。KMS、EROLABS、Muv-Luv の権利者とは一切関係がありません。**ゲームクライアント、画像、音声、シーンは含まれていません**。PC クライアントはご自身で用意してください。このゲームは 18 歳以上が対象です。

---

## おすすめ：Meru GM Tools

**.NET のインストールもビルドも不要です。** 各バージョンは GitHub がビルドし、Meru GM Tools がダウンロードと検証を行って `%LOCALAPPDATA%\MeruServer` にインストールします。セーブデータには触れません。

1. [Releases](https://github.com/jhon1466/Meru/releases) から `Meru-GM-Tools.exe` をダウンロードして開きます。管理者権限を求められます。
2. ゲームが自動で見つからない場合は、**Server → Game** でゲームフォルダを選びます。BepInEx と Meru プラグインは自動でインストールされます。
3. **Start server** を押します。
4. **Open the game** を押します。初回はログイン画面でアカウントを作成してください。EROLABS のアカウントではなく、ローカルアカウントです。

初回の起動は BepInEx がファイルを準備するため、数分かかります。

公式サーバーに戻るには、サーバーを停止して通常どおりゲームを開くだけです。Meru が停止していれば、プラグインは何も変更しません。

---

## Meru GM Tools

| 画面 | できること |
|---|---|
| **Server** | 起動、停止、ゲームを開く、サーバーとゲームの更新、バックアップ |
| **Accounts** | プロフィール、各キャラクターのレベル・レアリティ・好感度、パスワード、日次制限、アカウント削除 |
| **Give** | キャラクター、アイテム、メモリー、ジェム、お金の配布 |
| **Codes** | ゲーム内で使えるギフトコードの作成 |
| **Scenes** | ストーリーの A/B ルートの選択、エピソードの解放、ファイルがないエピソードの確認、新しいシーンの検索 |
| **Android** | スマホ用 APK の作成と USB インストール |
| **Log** | サーバーの動作とエラー |

表示言語は**スペイン語と英語**です。

### Android

**Android → Create APK** で、GM Tools が公式 APK をダウンロードし、サーバーと PC 内のシーンを追加します。その後 USB でインストールするか、ファイルをスマホにコピーします。ゲームは PC なしで動作し、アカウントは独立しており、公式版と共存できます。ゲーム内の EROLABS フローティングボタンから、スマホ用 GM Tools（アカウント、キャラクター、付与、シーン、パスワード、アカウントの切り替えと削除、言語）を開けます。スマホのサーバーもここから更新できます。ゲーム本体の更新には新しい APK が必要です。Android 8 以降、64 ビット ARM、画像と音声のためのインターネット接続が必要です。

> アプリをアンインストールするとスマホのセーブデータは消えます。新しいバージョンは上書きインストールでき、データは保持されます。

### 更新

- **サーバーと GM Tools：** 15 分ごとに確認します。サーバー停止中は自動で、または **Update** ボタンでインストールします。事前にセーブデータをバックアップします。
- **ゲーム：** 公式ページを 1 時間ごとに確認し、変更されたファイルだけをダウンロードします。前のバージョンに戻すこともできます。
- **シーン：** サーバー起動時と 1 時間ごとに確認します。

---

## 状況

### 動作するもの
- [x] 登録、ログイン、複数のローカルアカウント
- [x] SQLite へのセーブと、更新前の自動バックアップ
- [x] キャラクター：レベル、レアリティ、好感度、モジュール、ギア、OS、Level Link
- [x] 編成、メモリー、背景、音楽、プロフィール
- [x] ストーリー、シミュレーション、迷宮、演習
- [x] ガチャ、ウィッシュリスト、ジェムとゴールドのショップ
- [x] ミッション、パス、ログインボーナス、ボランティア、日次リセット
- [x] フレンド、サークル、ランキング、ギフトコード
- [x] ファイルがないエピソードはエラーにならずロック表示
- [x] PC なしで Android でプレイ

### 未対応
- [ ] Total War、Zartum War、MG Battle、Grand Prix、合同演習
- [ ] サークルバトルとミニゲーム
- [ ] 迷宮のデバフ変更
- [ ] 不足しているシーン（主にメモリー）
- [ ] オフラインプレイ：画像と音声は公式 CDN から取得します

---

## 手動ビルド

開発する場合にのみ必要です。

| 必要なもの | 詳細 |
|---|---|
| システム | Windows 10/11 x64 |
| [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) | サーバーとプラグイン |
| [Node.js](https://nodejs.org) 24 と [Rust](https://rustup.rs) | GM Tools |

```powershell
# GM Tools + サーバー（release フォルダに出力）
powershell -ExecutionPolicy Bypass -File scripts/build-release.ps1

# サーバーのみ
dotnet run --project src/Meru
```

### 構成

| パス | 内容 |
|---|---|
| `src/Meru` | ASP.NET Core サーバーと GM API（`/api/gm/*`、この PC からのみ） |
| `src/Meru.ClientRedirect` | ゲームを Meru に接続する BepInEx プラグイン |
| `gm-tools` | Meru GM Tools（Tauri 2 + Astro + SolidJS） |
| `android` | Android の起動画面とサーバーランチャー |
| `data` | サーバーが使うゲームのデータテーブル |
| `scripts` | リリース一式のビルド |
| `.github/workflows` | ビルドと Releases への公開 |

技術的な詳細は [`docs/DESARROLLO.md`](docs/DESARROLLO.md)（スペイン語）にあります。

---

## クレジット

- takoyune 氏の [GardenSandbox-Scenes](https://github.com/takoyune/GardenSandbox-Scenes)：シーンのアーカイブ。
- [BepInEx](https://github.com/BepInEx/BepInEx)：プラグインの読み込み。
- [KDAB](https://github.com/KDAB/android_openssl) がビルドした [OpenSSL](https://www.openssl.org) と [SQLite](https://sqlite.org)：Android 版サーバー。

---

## ライセンス

Meru は **PolyForm Noncommercial License 1.0.0** で公開されています（[`LICENSE`](LICENSE) を参照）。

個人利用、研究、趣味のプロジェクト、その他の非商用目的での利用は許可されています。**商用利用**（ソフトウェアの販売、有料製品への同梱、有料サービスでの運用）には作者の書面による許可が必要です。

このライセンスの対象は Meru のコードです。ゲーム、キャラクター、名称、データ、画像はそれぞれの権利者に帰属します。
