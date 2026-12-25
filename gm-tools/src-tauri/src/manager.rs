//! Installs, updates and runs the Meru server without building anything. Everything lives in %LOCALAPPDATA%\MeruServer:
//!
//!   server\current\    published server (from the GitHub release zip)
//!   server\previous\   last working version, restored if an update does not start
//!   userdata\          the player's things: meru.db, data\scenes, data\scene-urls.json, captures\, logs. Updates never touch it.
//!   backups\           copy of meru.db before every update and import (last 10)
//!   logs\server.log    output of the server
//!   state.json         installed version + settings
//!
//! Updates come from the "latest" GitHub release of REPO, described by its manifest.json (scripts/build-release.ps1). A
//! manifest.json next to this exe (a release folder built on this PC) works the same way without internet; the newest one wins.
//! Every file is checked against the SHA-256 in the manifest before anything on disk is replaced.

use reqwest::Client;
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::collections::HashMap;
use std::fs;
use std::io::{Read, Seek, SeekFrom, Write};
use std::path::{Path, PathBuf};
use std::process::{Child, Command, Stdio};
use std::sync::Mutex;
use std::time::Duration;
use tauri::{AppHandle, Emitter, Manager as _, State};

#[path = "android.rs"]
pub mod android;
#[path = "apk.rs"]
mod apk;
#[path = "game.rs"]
mod game;

#[cfg(windows)]
use std::os::windows::{io::AsRawHandle, process::CommandExt};
#[cfg(windows)]
const CREATE_NO_WINDOW: u32 = 0x0800_0000;

pub const REPO: &str = "jhon1466/Meru";
pub const APP_VERSION: &str = match option_env!("MERU_BUILD_VERSION") {
    Some(v) => v,
    None => "dev",
};
/// The plugin inside the game looks for the server here.
const PORT: u16 = 5000;
const SERVER_ZIP: &str = "meru-server-win-x64.zip";
const SERVER_EXE: &str = "Meru.exe";
const APP_EXE: &str = "Meru-GM-Tools.exe";
const KEEP_BACKUPS: usize = 10;

fn port() -> u16 {
    // only for tests: another port while the real server is running
    if cfg!(debug_assertions) {
        if let Some(p) = std::env::var("MERU_TEST_PORT").ok().and_then(|p| p.parse().ok()) {
            return p;
        }
    }
    PORT
}
pub fn server_url() -> String {
    format!("http://127.0.0.1:{}", port())
}

// ---- State ----

#[derive(Serialize, Deserialize, Clone)]
#[serde(rename_all = "camelCase")]
pub struct Settings {
    #[serde(default)]
    server_version: Option<String>,
    #[serde(default)]
    game_dir: Option<String>,
    /// Version of the game installed, the one before it (still on disk) and the one the player went back from.
    #[serde(default)]
    game_package: Option<String>,
    #[serde(default)]
    game_previous: Option<String>,
    #[serde(default)]
    game_skip: Option<String>,
    #[serde(default = "yes")]
    auto_update: bool,
}
fn yes() -> bool {
    true
}
impl Default for Settings {
    fn default() -> Self {
        Settings { server_version: None, game_dir: None, game_package: None, game_previous: None, game_skip: None, auto_update: true }
    }
}

struct Running {
    child: Child,
    token: String,
    capture: bool,
    _job: Option<win32job::Job>,
}

#[derive(Default)]
pub struct Manager {
    server: Mutex<Option<Running>>,
    busy: Mutex<bool>,
    /// Newest version found and when (unix seconds).
    latest: Mutex<Option<(String, u64)>>,
    /// Why GitHub gave no version, if so.
    web_note: Mutex<Option<String>>,
    game: Mutex<game::GameInfo>,
}

impl Manager {
    pub fn token(&self) -> Option<String> {
        self.mode().filter(|(_, capture)| !capture).map(|(token, _)| token)
    }
    fn mode(&self) -> Option<(String, bool)> {
        let mut guard = self.server.lock().unwrap();
        if let Some(r) = guard.as_mut() {
            if matches!(r.child.try_wait(), Ok(None)) {
                return Some((r.token.clone(), r.capture));
            }
            *guard = None;
        }
        None
    }
}

/// Only one install, import or start at a time.
struct Busy<'a>(&'a Manager);
impl<'a> Busy<'a> {
    fn take(m: &'a Manager) -> Result<Self, String> {
        let mut b = m.busy.lock().unwrap();
        if *b {
            return Err("Espera: ya hay otra tarea en curso.".into());
        }
        *b = true;
        Ok(Busy(m))
    }
}
impl Drop for Busy<'_> {
    fn drop(&mut self) {
        *self.0.busy.lock().unwrap() = false;
    }
}

#[derive(Deserialize, Clone)]
struct AssetInfo {
    sha256: String,
}
#[derive(Deserialize, Clone)]
struct Manifest {
    version: String,
    assets: HashMap<String, AssetInfo>,
}
enum Source {
    Web(HashMap<String, String>),
    Folder(PathBuf),
}
struct Release {
    manifest: Manifest,
    source: Source,
}

fn base_dir() -> PathBuf {
    // only for tests: another folder instead of the real one
    if cfg!(debug_assertions) {
        if let Some(dir) = std::env::var_os("MERU_TEST_BASE") {
            return PathBuf::from(dir);
        }
    }
    std::env::var_os("LOCALAPPDATA").map(PathBuf::from).unwrap_or_else(std::env::temp_dir).join("MeruServer")
}
fn p(rel: &str) -> PathBuf {
    base_dir().join(rel)
}
fn server_exe() -> PathBuf {
    p("server").join("current").join(SERVER_EXE)
}
fn unix(t: std::time::SystemTime) -> u64 {
    t.duration_since(std::time::UNIX_EPOCH).map(|d| d.as_secs()).unwrap_or(0)
}
fn e<E: std::fmt::Display>(err: E) -> String {
    err.to_string()
}

fn load_settings() -> Settings {
    fs::read_to_string(p("state.json")).ok().and_then(|s| serde_json::from_str(&s).ok()).unwrap_or_default()
}
fn save_settings(s: &Settings) -> Result<(), String> {
    fs::create_dir_all(base_dir()).map_err(e)?;
    let tmp = p("state.json.tmp");
    fs::write(&tmp, serde_json::to_vec_pretty(s).map_err(e)?).map_err(e)?;
    fs::rename(tmp, p("state.json")).map_err(e)
}

/// logs\\app.log: problems of this app itself.
pub fn app_log(line: &str) {
    let ts = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map(|d| d.as_secs()).unwrap_or(0);
    let _ = fs::create_dir_all(p("logs"));
    if let Ok(mut f) = fs::OpenOptions::new().create(true).append(true).open(p("logs").join("app.log")) {
        let _ = writeln!(f, "{ts} {APP_VERSION} {line}");
    }
}

fn progress(app: &AppHandle, stage: &str, pct: f64, message: impl Into<String>) {
    let _ = app.emit("manager-progress", serde_json::json!({ "stage": stage, "pct": pct, "message": message.into() }));
}

fn hidden(cmd: &mut Command) -> &mut Command {
    #[cfg(windows)]
    cmd.creation_flags(CREATE_NO_WINDOW);
    cmd
}

// ---- Releases ----

pub fn http() -> Client {
    Client::builder().user_agent(format!("Meru-GM-Tools/{APP_VERSION}")).build().expect("http client")
}

fn version_key(v: &str) -> Vec<u64> {
    v.split(|c: char| !c.is_ascii_digit()).filter(|x| !x.is_empty()).map(|x| x.parse().unwrap_or(0)).collect()
}

fn folder_release() -> Option<Release> {
    let dir = if cfg!(debug_assertions) && std::env::var_os("MERU_TEST_RELEASE").is_some() {
        PathBuf::from(std::env::var_os("MERU_TEST_RELEASE")?)
    } else {
        std::env::current_exe().ok()?.parent()?.to_path_buf()
    };
    let text = fs::read_to_string(dir.join("manifest.json")).ok()?;
    let manifest = serde_json::from_str(text.trim_start_matches('\u{feff}')).ok()?;
    dir.join(SERVER_ZIP).exists().then_some(Release { manifest, source: Source::Folder(dir) })
}

/// Ok(None): the repository has no release yet.
async fn web_release() -> Result<Option<Release>, String> {
    let client = http();
    let response = client
        .get(format!("https://api.github.com/repos/{REPO}/releases/latest"))
        .header("Accept", "application/vnd.github+json")
        .timeout(Duration::from_secs(20))
        .send()
        .await
        .map_err(|_| "No se pudo conectar con GitHub. Revisa tu internet.".to_string())?;
    if response.status().as_u16() == 404 {
        return Ok(None);
    }
    let rel: serde_json::Value = response.error_for_status().map_err(|x| format!("GitHub respondió con un error: {x}"))?.json().await.map_err(e)?;
    let urls: HashMap<String, String> = rel["assets"]
        .as_array()
        .into_iter()
        .flatten()
        .filter_map(|a| Some((a["name"].as_str()?.to_string(), a["browser_download_url"].as_str()?.to_string())))
        .collect();
    let url = urls.get("manifest.json").ok_or("La última versión de GitHub no tiene manifest.json.")?;
    let text = client.get(url).send().await.map_err(e)?.error_for_status().map_err(e)?.text().await.map_err(e)?;
    let manifest = serde_json::from_str(text.trim_start_matches('\u{feff}')).map_err(|x| format!("manifest.json no es válido: {x}"))?;
    Ok(Some(Release { manifest, source: Source::Web(urls) }))
}

async fn newest_release(m: &Manager) -> Result<Release, String> {
    let folder = folder_release();
    let web = web_release().await;
    *m.web_note.lock().unwrap() = match &web {
        Ok(Some(_)) => None,
        Ok(None) => Some("GitHub no tiene versiones publicadas".into()),
        Err(err) => Some(err.clone()),
    };
    match (web, folder) {
        (Ok(Some(w)), Some(f)) => Ok(if version_key(&f.manifest.version) > version_key(&w.manifest.version) { f } else { w }),
        (Ok(Some(w)), None) => Ok(w),
        (_, Some(f)) => Ok(f),
        (Ok(None), None) => Err(format!("Todavía no hay ninguna versión publicada en github.com/{REPO}.")),
        (Err(err), None) => Err(err),
    }
}

/// Brings one file of the release to `dest`, checked against the manifest.
async fn fetch(app: &AppHandle, rel: &Release, name: &str, dest: &Path, label: &str) -> Result<(), String> {
    let expected = &rel.manifest.assets.get(name).ok_or(format!("La versión no incluye {name}."))?.sha256;
    if let Some(dir) = dest.parent() {
        fs::create_dir_all(dir).map_err(e)?;
    }
    let tmp = dest.with_extension("part");
    let mut file = fs::File::create(&tmp).map_err(e)?;
    let mut hasher = Sha256::new();
    match &rel.source {
        Source::Folder(dir) => {
            progress(app, "download", 50.0, format!("Copiando {label}…"));
            let mut src = fs::File::open(dir.join(name)).map_err(e)?;
            let mut buf = vec![0u8; 1 << 20];
            loop {
                let n = src.read(&mut buf).map_err(e)?;
                if n == 0 {
                    break;
                }
                file.write_all(&buf[..n]).map_err(e)?;
                hasher.update(&buf[..n]);
            }
        }
        Source::Web(urls) => {
            let url = urls.get(name).ok_or(format!("La versión no incluye {name}."))?;
            let mut resp = http()
                .get(url)
                .send()
                .await
                .and_then(|r| r.error_for_status())
                .map_err(|x| format!("No se pudo descargar {label}: {x}"))?;
            let total = resp.content_length().unwrap_or(0) as f64;
            let (mut done, mut last) = (0f64, 0f64);
            while let Some(chunk) = resp.chunk().await.map_err(|x| format!("Se cortó la descarga de {label}: {x}"))? {
                file.write_all(&chunk).map_err(e)?;
                hasher.update(&chunk);
                done += chunk.len() as f64;
                if total > 0.0 && done / total - last >= 0.01 {
                    last = done / total;
                    progress(app, "download", last * 100.0, format!("Descargando {label}…"));
                }
            }
        }
    }
    drop(file);
    if !format!("{:x}", hasher.finalize()).eq_ignore_ascii_case(expected) {
        let _ = fs::remove_file(&tmp);
        return Err(format!("{label}: el archivo llegó dañado (SHA-256 distinto). No se instaló nada."));
    }
    fs::rename(&tmp, dest).map_err(e)
}

/// Copies meru.db (with the server stopped) to backups\ and keeps the last ones.
fn backup_database() -> Result<(), String> {
    let db = p("userdata").join("meru.db");
    if !db.exists() {
        return Ok(());
    }
    let ts = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map(|d| d.as_secs()).unwrap_or(0);
    let dest = p("backups").join(format!("meru-{ts}"));
    copy_database(&db, &dest).map_err(|x| format!("No se pudo respaldar tu partida: {x}. No se cambió nada."))?;
    let mut olds: Vec<PathBuf> = fs::read_dir(p("backups")).map_err(e)?.filter_map(|x| x.ok().map(|x| x.path())).filter(|x| x.is_dir()).collect();
    olds.sort();
    while olds.len() > KEEP_BACKUPS {
        let _ = fs::remove_dir_all(olds.remove(0));
    }
    Ok(())
}

/// The SQLite file and its -wal/-shm companions, into the folder `dest`.
fn copy_database(db: &Path, dest: &Path) -> std::io::Result<()> {
    fs::create_dir_all(dest)?;
    fs::copy(db, dest.join("meru.db"))?;
    for ext in ["-wal", "-shm"] {
        let src = PathBuf::from(format!("{}{ext}", db.display()));
        let target = dest.join(format!("meru.db{ext}"));
        if src.exists() {
            fs::copy(src, target)?;
        } else if target.exists() {
            fs::remove_file(target)?;
        }
    }
    Ok(())
}

async fn install_server(app: &AppHandle, m: &Manager, rel: &Release) -> Result<bool, String> {
    let v = &rel.manifest.version;
    let installed = load_settings().server_version.filter(|_| server_exe().exists());
    if installed.as_ref().is_some_and(|i| version_key(i) >= version_key(v)) {
        return Ok(false);
    }
    let zip_path = p("downloads").join(SERVER_ZIP);
    fetch(app, rel, SERVER_ZIP, &zip_path, "el servidor").await?;
    progress(app, "install", 60.0, "Instalando el servidor…");
    let staging = p("server").join("staging");
    let _ = fs::remove_dir_all(&staging);
    let mut z = zip::ZipArchive::new(fs::File::open(&zip_path).map_err(e)?).map_err(e)?;
    z.extract(&staging).map_err(e)?;
    let _ = fs::remove_file(&zip_path);
    if !staging.join(SERVER_EXE).exists() || !staging.join("data").exists() {
        return Err("El paquete del servidor está incompleto. No se cambió nada.".into());
    }

    let was = m.mode().map(|(_, capture)| capture);
    stop_server_inner(m);
    backup_database()?;
    let (current, previous) = (p("server").join("current"), p("server").join("previous"));
    let _ = fs::remove_dir_all(&previous);
    if current.exists() {
        fs::rename(&current, &previous).map_err(|x| format!("No se pudo reemplazar el servidor: {x}"))?;
    }
    if let Err(err) = fs::rename(&staging, &current) {
        let _ = fs::rename(&previous, &current);
        return Err(format!("No se pudo instalar la versión nueva ({err}). Sigue la anterior."));
    }
    let mut settings = load_settings();
    settings.server_version = Some(v.clone());
    save_settings(&settings)?;

    if let Some(capture) = was {
        if let Err(err) = start_server_inner(app, m, capture).await {
            stop_server_inner(m);
            if previous.exists() {
                let _ = fs::remove_dir_all(&current);
                let _ = fs::rename(&previous, &current);
                let mut settings = load_settings();
                settings.server_version = installed;
                let _ = save_settings(&settings);
                let _ = start_server_inner(app, m, capture).await;
            }
            return Err(format!("La versión {v} no arrancó y se volvió a la anterior. Motivo: {err}"));
        }
    }
    Ok(true)
}

/// Replaces this exe with the one of the release and opens it again. Builds without a version never replace themselves.
async fn self_update(app: &AppHandle, m: &Manager, rel: &Release) -> Result<(), String> {
    if APP_VERSION == "dev" || version_key(&rel.manifest.version) <= version_key(APP_VERSION) || !rel.manifest.assets.contains_key(APP_EXE) {
        return Ok(());
    }
    // The server closes with this app: wait until nobody is playing.
    if m.mode().is_some() {
        return Ok(());
    }
    let exe = std::env::current_exe().map_err(e)?;
    let new = exe.with_extension("new");
    fetch(app, rel, APP_EXE, &new, "GM Tools").await?;
    let old = exe.with_extension("old");
    let _ = fs::remove_file(&old);
    fs::rename(&exe, &old).map_err(e)?; // Windows allows it while running
    if let Err(err) = fs::rename(&new, &exe) {
        let _ = fs::rename(&old, &exe);
        return Err(e(err));
    }
    progress(app, "done", 100.0, "GM Tools actualizado; se abre de nuevo…");
    Command::new(&exe).env_remove("MERU_OPEN_RETRY").spawn().map_err(e)?;
    app.exit(0);
    Ok(())
}

async fn update_all(app: &AppHandle, m: &Manager) -> Result<String, String> {
    progress(app, "check", 0.0, "Buscando actualizaciones…");
    let result = async {
        let rel = newest_release(m).await?;
        *m.latest.lock().unwrap() = Some((rel.manifest.version.clone(), unix(std::time::SystemTime::now())));
        let changed = install_server(app, m, &rel).await?;
        self_update(app, m, &rel).await?;
        let v = &rel.manifest.version;
        Ok(if changed { format!("Servidor instalado: versión {v}.") } else { format!("Sin actualizaciones. Última publicada: {v}.") })
    }
    .await;
    match &result {
        Ok(msg) => progress(app, "done", 100.0, msg.clone()),
        Err(err) => progress(app, "error", 0.0, String::clone(err)),
    }
    result
}

const WEB_CHECK: Duration = Duration::from_secs(15 * 60);
const GAME_CHECK: Duration = Duration::from_secs(60 * 60);

/// Looks for a new version at startup, every 15 minutes on GitHub and every 30 seconds next to this exe, also with the server on.
/// It is only installed by itself while the server is off: with the server on, the window shows it.
pub fn spawn_auto_updater(app: AppHandle) {
    if let Ok(exe) = std::env::current_exe() {
        let _ = fs::remove_file(exe.with_extension("old"));
    }
    tauri::async_runtime::spawn(async move {
        tokio::time::sleep(Duration::from_secs(2)).await; // let the window listen first
        let mut last_web: Option<std::time::Instant> = None;
        let mut failed: Option<String> = None;
        let mut last_game: Option<std::time::Instant> = None;
        let mut game_failed: Option<String> = None;
        loop {
            let m = app.state::<Manager>();
            if last_web.is_none_or(|t| t.elapsed() >= WEB_CHECK) {
                last_web = Some(std::time::Instant::now());
                if let Ok(rel) = newest_release(&m).await {
                    *m.latest.lock().unwrap() = Some((rel.manifest.version, unix(std::time::SystemTime::now())));
                }
            } else if let Some(rel) = folder_release() {
                let mut latest = m.latest.lock().unwrap();
                if latest.as_ref().is_none_or(|l| version_key(&rel.manifest.version) > version_key(&l.0)) {
                    *latest = Some((rel.manifest.version, unix(std::time::SystemTime::now())));
                }
            }
            let found = m.latest.lock().unwrap().as_ref().map(|l| l.0.clone());
            if let Some(v) = found {
                let s = load_settings();
                let server_old = !server_exe().exists() || s.server_version.as_deref().is_none_or(|i| version_key(&v) > version_key(i));
                let app_old = APP_VERSION != "dev" && version_key(&v) > version_key(APP_VERSION);
                if s.auto_update && m.mode().is_none() && (server_old || app_old) && failed.as_ref() != Some(&v) {
                    if let Ok(_busy) = Busy::take(&m) {
                        if update_all(&app, &m).await.is_err() {
                            failed = Some(v); // not again and again; the button still works
                        }
                    };
                }
            }
            if last_game.is_none_or(|t| t.elapsed() >= GAME_CHECK) {
                last_game = Some(std::time::Instant::now());
                game::check(&m).await;
            }
            let info = m.game.lock().unwrap().clone();
            if let (Some(v), Some(_)) = (info.latest, info.pending) {
                let s = load_settings();
                let closed = s.game_dir.as_deref().is_some_and(|d| !game::is_open(Path::new(d)));
                if s.auto_update && closed && m.mode().is_none() && s.game_skip.as_ref() != Some(&v) && game_failed.as_ref() != Some(&v) {
                    if let Ok(_busy) = Busy::take(&m) {
                        if game::update(&app, &m).await.is_err() {
                            game_failed = Some(v);
                        }
                    };
                }
            }
            tokio::time::sleep(Duration::from_secs(30)).await;
        }
    });
}

// ---- Server process ----

async fn health() -> Option<String> {
    let v: serde_json::Value = http().get(format!("{}/meru/health", server_url())).timeout(Duration::from_millis(1500)).send().await.ok()?.json().await.ok()?;
    (v["server"] == "meru").then(|| v["mode"].as_str().unwrap_or("").to_string())
}

async fn start_server_inner(app: &AppHandle, m: &Manager, capture: bool) -> Result<(), String> {
    match m.mode() {
        Some((_, c)) if c == capture => return Ok(()),
        Some(_) => stop_server_inner(m),
        None => {}
    }
    if std::net::TcpListener::bind(("127.0.0.1", port())).is_err() {
        return Err(match health().await {
            Some(_) => "Ya hay un servidor Meru abierto en otra ventana. Ciérralo y vuelve a intentar.".into(),
            None => format!("Otro programa está usando el puerto {}. Ciérralo y vuelve a intentar.", port()),
        });
    }
    let mut settings = load_settings();
    if settings.game_dir.as_deref().is_none_or(|d| game_exe(Path::new(d)).is_none()) {
        settings.game_dir = find_game().map(|d| d.display().to_string());
        save_settings(&settings)?;
    }
    let userdata = p("userdata");
    fs::create_dir_all(&userdata).map_err(e)?;
    fs::create_dir_all(p("logs")).map_err(e)?;
    let mut bytes = [0u8; 24];
    getrandom::getrandom(&mut bytes).map_err(e)?;
    let token: String = bytes.iter().map(|b| format!("{b:02x}")).collect();
    let log = fs::File::create(p("logs").join("server.log")).map_err(e)?;
    let exe = server_exe();
    let mut cmd = Command::new(&exe);
    if capture {
        cmd.arg("--capture");
    }
    progress(app, "server", 40.0, "Iniciando el servidor…");
    let child = hidden(
        cmd.current_dir(exe.parent().unwrap())
            .env("Urls", server_url())
            .env("Meru__Home", &userdata)
            .env("Meru__GameDirectory", settings.game_dir.clone().unwrap_or_default())
            .env("ConnectionStrings__DefaultConnection", format!("Data Source={}", userdata.join("meru.db").display()))
            .env("MERU_GM_TOKEN", &token)
            .stdout(log.try_clone().map_err(e)?)
            .stderr(log)
            .stdin(Stdio::null()),
    )
    .spawn()
    .map_err(|x| format!("No se pudo iniciar el servidor: {x}"))?;
    // Windows closes the server when this app ends, even if it crashes or is killed.
    let job = (|| {
        let mut info = win32job::ExtendedLimitInfo::new();
        info.limit_kill_on_job_close();
        let job = win32job::Job::create_with_limit_info(&info)?;
        job.assign_process(child.as_raw_handle() as isize)?;
        Ok::<_, win32job::JobError>(job)
    })()
    .ok();
    *m.server.lock().unwrap() = Some(Running { child, token, capture, _job: job });
    // The first start may download BepInEx for the game, so give it time.
    for i in 0..180 {
        tokio::time::sleep(Duration::from_secs(1)).await;
        if m.mode().is_none() {
            let log = log_tail(200);
            let reason = log
                .lines()
                .find(|l| l.contains("Exception"))
                .or_else(|| log.lines().rev().find(|l| !l.trim().is_empty()))
                .unwrap_or("sin detalles")
                .trim()
                .to_string();
            return Err(format!("El servidor se cerró al iniciar: {reason}"));
        }
        if health().await.is_some() {
            progress(app, "done", 100.0, if capture { "Servidor en modo captura." } else { "Servidor encendido." });
            return Ok(());
        }
        if i == 10 {
            progress(app, "server", 60.0, "Preparando el juego (la primera vez tarda un poco)…");
        }
    }
    stop_server_inner(m);
    Err("El servidor no respondió en 3 minutos.".into())
}

pub fn stop_server_inner(m: &Manager) {
    if let Some(mut r) = m.server.lock().unwrap().take() {
        let _ = r.child.kill();
        let _ = r.child.wait();
    }
}

// ---- Game ----

fn game_exe(dir: &Path) -> Option<PathBuf> {
    if !dir.join("GameAssembly.dll").exists() {
        return None;
    }
    fs::read_dir(dir).ok()?.filter_map(|x| x.ok().map(|x| x.path())).find(|f| {
        let name = f.file_name().unwrap_or_default().to_string_lossy().to_lowercase();
        name.starts_with("muv_luv_girlsgarden") && name.ends_with(".exe")
    })
}

/// Looks for the game in the usual places: two levels under Desktop, Downloads, Documents and the root of every drive.
fn find_game() -> Option<PathBuf> {
    let mut roots: Vec<PathBuf> = vec![];
    if let Some(home) = std::env::var_os("USERPROFILE").map(PathBuf::from) {
        roots.extend(["Desktop", "Downloads", "Documents", "Games"].map(|d| home.join(d)));
    }
    for letter in 'C'..='Z' {
        let drive = PathBuf::from(format!("{letter}:\\"));
        if drive.exists() {
            roots.extend(["", "Games", "Juegos", "Descargas", "Program Files", "Program Files (x86)"].map(|d| drive.join(d)));
        }
    }
    let children = |d: &Path| -> Vec<PathBuf> {
        fs::read_dir(d).map(|r| r.filter_map(|x| x.ok()).filter(|x| x.file_type().is_ok_and(|t| t.is_dir())).map(|x| x.path()).collect()).unwrap_or_default()
    };
    for root in roots {
        for dir in children(&root) {
            if game_exe(&dir).is_some() {
                return Some(dir);
            }
            if let Some(found) = children(&dir).into_iter().find(|d| game_exe(d).is_some()) {
                return Some(found);
            }
        }
    }
    None
}

// ---- Import from a source-code installation ----

/// A Meru folder used until now with "dotnet run": it holds src\Meru\meru.db and data\scenes.
fn find_source() -> Option<PathBuf> {
    let home = std::env::var_os("USERPROFILE").map(PathBuf::from)?;
    ["Desktop", "Documents"].iter().flat_map(|d| ["meru", "Meru"].map(|n| home.join(d).join(n))).find(|d| d.join("src\\Meru\\meru.db").exists())
}

fn import_from(dir: &Path) -> Result<String, String> {
    let db = dir.join("src").join("Meru").join("meru.db");
    if !db.exists() {
        return Err("En esa carpeta no está src\\Meru\\meru.db.".into());
    }
    backup_database()?;
    copy_database(&db, &p("userdata")).map_err(|x| format!("No se pudo copiar la partida: {x}"))?;
    let (from, to) = (dir.join("data"), p("userdata").join("data"));
    fs::create_dir_all(to.join("scenes")).map_err(e)?;
    let mut scenes = 0;
    for f in fs::read_dir(from.join("scenes")).into_iter().flatten().filter_map(|x| x.ok().map(|x| x.path())) {
        if f.extension().is_some_and(|x| x == "bin") {
            fs::copy(&f, to.join("scenes").join(f.file_name().unwrap())).map_err(e)?;
            scenes += 1;
        }
    }
    for name in ["scene-urls.json", "serial-codes.json"] {
        if from.join(name).exists() {
            fs::copy(from.join(name), to.join(name)).map_err(e)?;
        }
    }
    Ok(format!("Partida y {scenes} escenas copiadas."))
}

// ---- Commands ----

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Status {
    app_version: String,
    server_version: Option<String>,
    auto_update: bool,
    installed: bool,
    running: bool,
    capture: bool,
    busy: bool,
    data_dir: String,
    game_dir: Option<String>,
    plugin_ready: bool,
    /// The plugin in the game is the one of the installed server.
    plugin_current: bool,
    bepinex: bool,
    address: String,
    save_bytes: u64,
    save_modified: u64,
    backups: usize,
    last_backup: u64,
    latest_version: Option<String>,
    update_available: bool,
    web_note: Option<String>,
    game_version: Option<String>,
    game_latest: Option<String>,
    game_previous: Option<String>,
    game_pending: Option<u64>,
    game_note: Option<String>,
    game_checked_at: u64,
    checked_at: u64,
    has_save: bool,
    import_from: Option<String>,
    repo: String,
}

#[tauri::command]
pub fn manager_status(m: State<'_, Manager>) -> Status {
    let s = load_settings();
    let mode = m.mode();
    let db = p("userdata").join("meru.db");
    let has_save = db.exists();
    let files: Vec<_> = ["", "-wal"].iter().filter_map(|x| fs::metadata(format!("{}{x}", db.display())).ok()).filter(|f| f.len() > 0).collect();
    let backups: Vec<u64> = fs::read_dir(p("backups"))
        .into_iter()
        .flatten()
        .filter_map(|x| x.ok()?.file_name().to_string_lossy().strip_prefix("meru-")?.parse().ok())
        .collect();
    let (bepinex, plugin_ready, plugin_current) = s.game_dir.as_deref().map(|d| game_state(Path::new(d))).unwrap_or_default();
    let latest = m.latest.lock().unwrap().clone();
    let game = m.game.lock().unwrap().clone();
    Status {
        game_version: s.game_package,
        game_latest: game.latest,
        game_previous: s.game_previous,
        game_pending: game.pending,
        game_note: game.note,
        game_checked_at: game.checked_at,
        plugin_current,
        bepinex,
        address: format!("127.0.0.1:{}", port()),
        save_bytes: files.iter().map(|f| f.len()).sum(),
        save_modified: files.iter().filter_map(|f| f.modified().ok()).map(unix).max().unwrap_or(0),
        backups: backups.len(),
        last_backup: backups.into_iter().max().unwrap_or(0),
        web_note: m.web_note.lock().unwrap().clone(),
        update_available: latest.as_ref().is_some_and(|l| s.server_version.as_deref().is_some_and(|v| version_key(&l.0) > version_key(v))),
        latest_version: latest.as_ref().map(|l| l.0.clone()),
        checked_at: latest.map(|l| l.1).unwrap_or(0),
        app_version: APP_VERSION.into(),
        installed: server_exe().exists(),
        running: mode.is_some(),
        capture: mode.is_some_and(|(_, c)| c),
        busy: *m.busy.lock().unwrap(),
        data_dir: base_dir().display().to_string(),
        plugin_ready,
        game_dir: s.game_dir,
        server_version: s.server_version,
        auto_update: s.auto_update,
        has_save,
        import_from: find_source().map(|d| d.display().to_string()),
        repo: REPO.into(),
    }
}

#[tauri::command]
pub async fn manager_update(app: AppHandle, m: State<'_, Manager>) -> Result<String, String> {
    let _busy = Busy::take(&m)?;
    update_all(&app, &m).await
}

#[tauri::command]
pub async fn manager_game_check(app: AppHandle, m: State<'_, Manager>) -> Result<String, String> {
    let _busy = Busy::take(&m)?;
    progress(&app, "game", 30.0, "Buscando una versión nueva del juego…");
    game::check(&m).await;
    let info = m.game.lock().unwrap().clone();
    let result = match (info.note, info.latest, info.pending) {
        (Some(err), ..) => Err(err),
        (_, Some(v), Some(_)) => Ok(format!("Hay una versión nueva del juego: {v}.")),
        (_, Some(v), None) => Ok(format!("El juego ya está en la última versión: {v}.")),
        _ => Err("Elige primero la carpeta del juego.".into()),
    };
    match &result {
        Ok(msg) => progress(&app, "done", 100.0, msg.clone()),
        Err(err) => progress(&app, "error", 0.0, String::clone(err)),
    }
    result
}

#[tauri::command]
pub async fn manager_game_update(app: AppHandle, m: State<'_, Manager>) -> Result<String, String> {
    let _busy = Busy::take(&m)?;
    game::update(&app, &m).await
}

#[tauri::command]
pub async fn manager_game_restore(app: AppHandle, m: State<'_, Manager>) -> Result<String, String> {
    let _busy = Busy::take(&m)?;
    game::restore(&app, &m)
}

/// Does everything that is missing: install, bring the existing save the first time, prepare the game and start.
#[tauri::command]
pub async fn manager_start(app: AppHandle, m: State<'_, Manager>, capture: bool) -> Result<String, String> {
    let _busy = Busy::take(&m)?;
    let result = async {
        if !server_exe().exists() {
            update_all(&app, &m).await?;
        }
        let mut note = String::new();
        if !p("userdata").join("meru.db").exists() {
            if let Some(dir) = find_source() {
                if health().await.is_some() {
                    return Err("Ya hay un servidor Meru abierto en otra ventana. Ciérralo para copiar tu partida.".to_string());
                }
                progress(&app, "import", 30.0, "Copiando tu partida…");
                note = import_from(&dir)? + " ";
            }
        }
        start_server_inner(&app, &m, capture).await?;
        Ok(note + if capture { "Servidor en modo captura." } else { "Servidor encendido." })
    }
    .await;
    if let Err(err) = &result {
        progress(&app, "error", 0.0, String::clone(err));
    }
    result
}

#[tauri::command]
pub fn manager_stop(m: State<'_, Manager>) {
    stop_server_inner(&m);
}

#[tauri::command]
pub fn manager_set_auto_update(auto_update: bool) -> Result<(), String> {
    let mut s = load_settings();
    s.auto_update = auto_update;
    save_settings(&s)
}

#[tauri::command]
pub async fn manager_pick_game_dir(app: AppHandle, m: State<'_, Manager>) -> Result<String, String> {
    let Some(dir) = rfd::AsyncFileDialog::new().set_title("Carpeta del juego").pick_folder().await else {
        return Ok(String::new());
    };
    if game_exe(dir.path()).is_none() {
        return Err("En esa carpeta no está el juego (muv_luv_girlsgardenx_cl.exe).".into());
    }
    let mut s = load_settings();
    let chosen = dir.path().display().to_string();
    if s.game_dir.as_ref() != Some(&chosen) {
        (s.game_package, s.game_previous, s.game_skip) = (None, None, None);
        *m.game.lock().unwrap() = Default::default();
    }
    s.game_dir = Some(chosen);
    save_settings(&s)?;
    if !server_exe().exists() {
        return Ok("Carpeta guardada. BepInEx y el plugin se instalan junto con el servidor.".into());
    }
    prepare_game(&app, &m).await
}

/// Installs BepInEx and the plugin in the game folder, with the installed server's own code.
#[tauri::command]
pub async fn manager_prepare_game(app: AppHandle, m: State<'_, Manager>) -> Result<String, String> {
    prepare_game(&app, &m).await
}

async fn prepare_game(app: &AppHandle, m: &Manager) -> Result<String, String> {
    let _busy = Busy::take(m)?;
    let dir = load_settings().game_dir.ok_or("Elige primero la carpeta del juego.")?;
    if !server_exe().exists() {
        return Err("Instala primero el servidor.".into());
    }
    progress(app, "game", 40.0, "Instalando BepInEx y el plugin en el juego…");
    let target = dir.clone();
    let output = tauri::async_runtime::spawn_blocking(move || {
        let exe = server_exe();
        let mut cmd = Command::new(&exe);
        cmd.arg("--prepare-game").current_dir(exe.parent().unwrap()).env("Urls", server_url()).env("Meru__GameDirectory", target).stdin(Stdio::null());
        hidden(&mut cmd).output()
    })
    .await
    .map_err(e)?
    .map_err(e);
    let result = output.and_then(|o| {
        let (bepinex, _, current) = game_state(Path::new(&dir));
        if o.status.success() && bepinex && current {
            Ok("BepInEx y el plugin están instalados en el juego.".to_string())
        } else {
            let text = format!("{}{}", String::from_utf8_lossy(&o.stdout), String::from_utf8_lossy(&o.stderr));
            let reason = text.lines().rev().find(|l| !l.trim().is_empty()).unwrap_or("sin detalles").trim().to_string();
            Err(format!("No se pudo preparar el juego. Si está abierto, ciérralo. Detalle: {reason}"))
        }
    });
    match &result {
        Ok(msg) => progress(app, "done", 100.0, msg.clone()),
        Err(err) => progress(app, "error", 0.0, err.clone()),
    }
    result
}

/// (BepInEx installed, plugin present, plugin equal to the installed server's)
fn game_state(dir: &Path) -> (bool, bool, bool) {
    let plugin = fs::read(dir.join("BepInEx\\plugins\\Meru.ClientRedirect.dll")).ok();
    let own = fs::read(p("server").join("current\\ClientPlugin\\Meru.ClientRedirect.dll")).ok();
    (dir.join("winhttp.dll").exists() && dir.join("BepInEx\\core\\BepInEx.Unity.IL2CPP.dll").exists(), plugin.is_some(), plugin.is_some() && plugin == own)
}

#[tauri::command]
pub async fn manager_play(m: State<'_, Manager>) -> Result<String, String> {
    if m.mode().is_none() {
        return Err("Primero inicia el servidor: si no, el juego se conecta al oficial.".into());
    }
    let dir = load_settings().game_dir.ok_or("No encuentro el juego. Elige su carpeta.")?;
    let exe = game_exe(Path::new(&dir)).ok_or("No encuentro el juego. Elige su carpeta.")?;
    if !Path::new(&dir).join("BepInEx\\plugins\\Meru.ClientRedirect.dll").exists() {
        return Err("El juego todavía no está preparado. Detén el servidor e inícialo otra vez.".into());
    }
    Command::new(exe).current_dir(&dir).spawn().map_err(|x| format!("No se pudo abrir el juego: {x}"))?;
    Ok("Abriendo el juego…".into())
}

#[tauri::command]
pub async fn manager_import(app: AppHandle, m: State<'_, Manager>) -> Result<String, String> {
    let _busy = Busy::take(&m)?;
    if m.mode().is_some() || health().await.is_some() {
        return Err("Detén el servidor antes de copiar la partida.".into());
    }
    let dir = find_source().ok_or("No encuentro la carpeta de Meru en el Escritorio ni en Documentos.")?;
    progress(&app, "import", 30.0, "Copiando tu partida…");
    let result = import_from(&dir);
    match &result {
        Ok(msg) => progress(&app, "done", 100.0, msg.clone()),
        Err(err) => progress(&app, "error", 0.0, err.clone()),
    }
    result
}

fn log_tail(lines: usize) -> String {
    let mut text = String::new();
    if let Ok(mut f) = fs::File::open(p("logs").join("server.log")) {
        let len = f.metadata().map(|m| m.len()).unwrap_or(0);
        let _ = f.seek(SeekFrom::Start(len.saturating_sub(256 * 1024)));
        let mut buf = Vec::new();
        let _ = f.read_to_end(&mut buf);
        text = String::from_utf8_lossy(&buf).into_owned();
    }
    let all: Vec<&str> = text.lines().collect();
    all[all.len().saturating_sub(lines)..].join("\n")
}

#[tauri::command]
pub fn manager_log_tail(lines: Option<usize>) -> String {
    log_tail(lines.unwrap_or(150))
}

#[tauri::command]
pub fn manager_open_folder() {
    let _ = fs::create_dir_all(base_dir());
    let _ = Command::new("explorer").arg(base_dir()).spawn();
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn versions_compare_by_number() {
        assert!(version_key("1.0.10") > version_key("v1.0.9"));
        assert!(version_key("1.0.1") > version_key("0.9.26122510"));
        assert_eq!(version_key("v1.0.3"), version_key("1.0.3"));
    }

    #[test]
    fn database_copy_has_no_stale_wal() {
        let dir = std::env::temp_dir().join(format!("meru-test-{}", std::process::id()));
        let (src, dst) = (dir.join("a"), dir.join("b"));
        fs::create_dir_all(&src).unwrap();
        fs::create_dir_all(&dst).unwrap();
        fs::write(src.join("meru.db"), "new").unwrap();
        fs::write(dst.join("meru.db-wal"), "old").unwrap();
        copy_database(&src.join("meru.db"), &dst).unwrap();
        assert_eq!(fs::read_to_string(dst.join("meru.db")).unwrap(), "new");
        assert!(!dst.join("meru.db-wal").exists());
        fs::remove_dir_all(dir).unwrap();
    }
}
