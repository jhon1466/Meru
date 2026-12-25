//! Updates of the game itself. The official page publishes the address of the Windows zip and its name changes with every version
//! (1204_2_1_…, 1215_4_1_…). Only the files that differ from the installed ones are downloaded, straight out of that zip, and each
//! one is checked against its CRC before anything is replaced. The replaced files stay in <game>\.meru-update\old to go back.

use super::*;
use flate2::write::DeflateDecoder;

const PAGE_API: &str = "https://www.ero-labs.com/api/getSingleHGame";
const GAME_ID: &str = "283";
const WORK: &str = ".meru-update";

#[derive(Default, Clone)]
pub struct GameInfo {
    pub latest: Option<String>,
    /// Bytes to download, when the installed files are not the latest ones.
    pub pending: Option<u64>,
    pub note: Option<String>,
    pub checked_at: u64,
}

#[derive(Clone)]
struct Entry {
    name: String,
    method: u16,
    crc: u32,
    packed: u64,
    size: u64,
    offset: u64,
}

/// "https://…/1215_4_1_MuvLuvGirlsGardenX.zip" → "1215_4_1"
pub fn label(url: &str) -> String {
    let file = url.rsplit('/').next().unwrap_or(url).split('?').next().unwrap_or("").trim_end_matches(".zip").trim_end_matches(".apk");
    let numbers: Vec<&str> = file.split('_').take_while(|x| !x.is_empty() && x.chars().all(|c| c.is_ascii_digit())).collect();
    if numbers.is_empty() { file.into() } else { numbers.join("_") }
}

async fn latest_url() -> Result<String, String> {
    // only for tests: a zip of this PC
    if cfg!(debug_assertions) {
        if let Ok(url) = std::env::var("MERU_TEST_GAME_URL") {
            return Ok(url);
        }
    }
    official_url("windows_url", ".zip").await
}

/// An address of the official download page: "windows_url" or "android_url".
pub async fn official_url(field: &str, extension: &str) -> Result<String, String> {
    let page: serde_json::Value = http()
        .get(format!("{PAGE_API}?id={GAME_ID}&lang=en"))
        .timeout(Duration::from_secs(20))
        .send()
        .await
        .and_then(|r| r.error_for_status())
        .map_err(|_| "No se pudo consultar la página oficial del juego.".to_string())?
        .json()
        .await
        .map_err(|_| "La página oficial del juego respondió algo inesperado.".to_string())?;
    let url = page["data"][0][field].as_str().unwrap_or("");
    if url.starts_with("https://") && url.split('?').next().unwrap_or("").ends_with(extension) {
        Ok(url.into())
    } else {
        Err("La página oficial no da el enlace del juego.".into())
    }
}

async fn range(client: &Client, url: &str, from: u64, to: u64) -> Result<reqwest::Response, String> {
    let r = client.get(url).header("Range", format!("bytes={from}-{to}")).send().await.map_err(|x| format!("Se cortó la descarga del juego: {x}"))?;
    if r.status().as_u16() == 206 { Ok(r) } else { Err(format!("El servidor de descarga del juego respondió {}.", r.status().as_u16())) }
}

/// The list of files at the end of the zip.
async fn entries(client: &Client, url: &str) -> Result<Vec<Entry>, String> {
    let bad = || "El zip oficial del juego tiene un formato inesperado.".to_string();
    let total: u64 = range(client, url, 0, 0).await?.headers().get("content-range").and_then(|h| h.to_str().ok()?.rsplit('/').next()?.parse().ok()).ok_or_else(bad)?;
    let from = total.saturating_sub(66_000);
    let tail = range(client, url, from, total - 1).await?.bytes().await.map_err(e)?;
    let end = tail.windows(4).rposition(|w| w == b"PK\x05\x06").filter(|i| i + 22 <= tail.len()).ok_or_else(bad)?;
    let (u16at, u32at) = (|b: &[u8], i: usize| u16::from_le_bytes([b[i], b[i + 1]]), |b: &[u8], i: usize| u32::from_le_bytes([b[i], b[i + 1], b[i + 2], b[i + 3]]));
    let (count, len, start) = (u16at(&tail, end + 10), u32at(&tail, end + 12) as u64, u32at(&tail, end + 16) as u64);
    if start == u32::MAX as u64 || len == 0 || start + len > total {
        return Err(bad());
    }
    let dir = range(client, url, start, start + len - 1).await?.bytes().await.map_err(e)?;
    let (mut list, mut o) = (vec![], 0usize);
    for _ in 0..count {
        if o + 46 > dir.len() || &dir[o..o + 4] != b"PK\x01\x02" {
            return Err(bad());
        }
        let (n, x, c) = (u16at(&dir, o + 28) as usize, u16at(&dir, o + 30) as usize, u16at(&dir, o + 32) as usize);
        let name = String::from_utf8_lossy(dir.get(o + 46..o + 46 + n).ok_or_else(bad)?).replace('/', "\\");
        let entry = Entry { method: u16at(&dir, o + 10), crc: u32at(&dir, o + 16), packed: u32at(&dir, o + 20) as u64, size: u32at(&dir, o + 24) as u64, offset: u32at(&dir, o + 42) as u64, name };
        o += 46 + n + x + c;
        if entry.name.ends_with('\\') {
            continue;
        }
        if entry.name.contains(':') || entry.name.split('\\').any(|s| s.is_empty() || s == "..") || !matches!(entry.method, 0 | 8) {
            return Err(bad());
        }
        list.push(entry);
    }
    if list.iter().any(|x| x.name == "GameAssembly.dll") { Ok(list) } else { Err(bad()) }
}

fn matches(path: &Path, entry: &Entry) -> bool {
    if fs::metadata(path).map(|m| m.len()).ok() != Some(entry.size) {
        return false;
    }
    let Ok(mut f) = fs::File::open(path) else { return false };
    let (mut h, mut buf) = (crc32fast::Hasher::new(), vec![0u8; 1 << 20]);
    loop {
        match f.read(&mut buf) {
            Ok(0) => return h.finalize() == entry.crc,
            Ok(n) => h.update(&buf[..n]),
            Err(_) => return false,
        }
    }
}

async fn differing(dir: &Path, list: Vec<Entry>) -> Result<Vec<Entry>, String> {
    let dir = dir.to_path_buf();
    tauri::async_runtime::spawn_blocking(move || list.into_iter().filter(|x| !matches(&dir.join(&x.name), x)).collect()).await.map_err(e)
}

/// Looks at the official page; when the version is not the one noted as installed, compares the files.
pub async fn check(m: &Manager) {
    let Some(dir) = load_settings().game_dir.map(PathBuf::from).filter(|d| game_exe(d).is_some()) else { return };
    let result = async {
        let url = latest_url().await?;
        let name = label(&url);
        let known = m.game.lock().unwrap().clone();
        let pending = if load_settings().game_package.as_ref() == Some(&name) {
            None
        } else if known.latest.as_ref() == Some(&name) && known.pending.is_some() {
            known.pending
        } else {
            let diff = differing(&dir, entries(&http(), &url).await?).await?;
            if diff.is_empty() {
                let mut s = load_settings();
                s.game_package = Some(name.clone());
                save_settings(&s)?;
                None
            } else {
                Some(diff.iter().map(|x| x.packed).sum::<u64>().max(1))
            }
        };
        Ok::<_, String>((name, pending))
    }
    .await;
    let mut info = m.game.lock().unwrap();
    match result {
        Ok((name, pending)) => *info = GameInfo { latest: Some(name), pending, note: None, checked_at: unix(std::time::SystemTime::now()) },
        Err(err) => info.note = Some(err),
    }
}

/// Windows refuses to open a running program for writing.
pub fn is_open(dir: &Path) -> bool {
    [game_exe(dir), Some(dir.join("GameAssembly.dll"))].into_iter().flatten().any(|f| f.exists() && fs::OpenOptions::new().append(true).open(f).is_err())
}

struct Checked {
    file: fs::File,
    crc: crc32fast::Hasher,
    size: u64,
}
impl Write for Checked {
    fn write(&mut self, b: &[u8]) -> std::io::Result<usize> {
        self.file.write_all(b)?;
        self.crc.update(b);
        self.size += b.len() as u64;
        Ok(b.len())
    }
    fn flush(&mut self) -> std::io::Result<()> {
        self.file.flush()
    }
}

async fn download(client: &Client, url: &str, x: &Entry, dest: &Path, mut on_bytes: impl FnMut(u64)) -> Result<(), String> {
    fs::create_dir_all(dest.parent().unwrap()).map_err(e)?;
    let out = Checked { file: fs::File::create(dest).map_err(e)?, crc: crc32fast::Hasher::new(), size: 0 };
    // The header before the data has its own length
    let head = range(client, url, x.offset, x.offset + 29).await?.bytes().await.map_err(e)?;
    if head.len() < 30 || &head[..4] != b"PK\x03\x04" {
        return Err("El zip oficial del juego tiene un formato inesperado.".into());
    }
    let start = x.offset + 30 + u16::from_le_bytes([head[26], head[27]]) as u64 + u16::from_le_bytes([head[28], head[29]]) as u64;
    let mut plain = Some(out);
    let mut packed = (x.method == 8).then(|| DeflateDecoder::new(plain.take().unwrap()));
    if x.packed > 0 {
        let mut r = range(client, url, start, start + x.packed - 1).await?;
        while let Some(chunk) = r.chunk().await.map_err(|x| format!("Se cortó la descarga del juego: {x}"))? {
            match (&mut packed, &mut plain) {
                (Some(d), _) => d.write_all(&chunk).map_err(e)?,
                (_, Some(o)) => o.write_all(&chunk).map_err(e)?,
                _ => unreachable!(),
            }
            on_bytes(chunk.len() as u64);
        }
    }
    let out = match packed {
        Some(d) => d.finish().map_err(e)?,
        None => plain.unwrap(),
    };
    if out.size == x.size && out.crc.finalize() == x.crc { Ok(()) } else { Err(format!("{} llegó dañado.", x.name)) }
}

fn move_file(from: &Path, to: &Path) -> std::io::Result<()> {
    fs::create_dir_all(to.parent().unwrap())?;
    fs::rename(from, to)
}

/// Puts the files of `new` in the game and leaves the ones they replace in `old`. If one fails, everything goes back.
fn swap(dir: &Path, names: &[String], new: &Path, old: &Path) -> Result<(), String> {
    let mut done: Vec<(&String, bool)> = vec![];
    let result = names.iter().try_for_each(|n| {
        let target = dir.join(n);
        let had = target.exists();
        if had {
            move_file(&target, &old.join(n))?;
        }
        done.push((n, had));
        move_file(&new.join(n), &target)
    });
    let Err(err) = result else { return Ok(()) };
    for (n, had) in done.into_iter().rev() {
        let target = dir.join(n);
        if target.exists() {
            let _ = move_file(&target, &new.join(n));
        }
        if had {
            let _ = move_file(&old.join(n), &target);
        }
    }
    Err(format!("No se pudo reemplazar un archivo del juego: {err}. El juego quedó como estaba."))
}

fn files_in(root: &Path, dir: &Path, list: &mut Vec<String>) {
    for f in fs::read_dir(dir).into_iter().flatten().filter_map(|x| x.ok().map(|x| x.path())) {
        if f.is_dir() {
            files_in(root, &f, list);
        } else if let Ok(name) = f.strip_prefix(root) {
            list.push(name.display().to_string());
        }
    }
}

fn game_dir_closed() -> Result<PathBuf, String> {
    let dir = load_settings().game_dir.map(PathBuf::from).filter(|d| game_exe(d).is_some()).ok_or("Elige primero la carpeta del juego.")?;
    if is_open(&dir) { Err("Cierra el juego para actualizarlo.".into()) } else { Ok(dir) }
}

pub async fn update(app: &AppHandle, m: &Manager) -> Result<String, String> {
    let result = async {
        let dir = game_dir_closed()?;
        progress(app, "game", 0.0, "Comparando el juego con la versión oficial…");
        let (client, url) = (http(), latest_url().await?);
        let name = label(&url);
        let diff = differing(&dir, entries(&client, &url).await?).await?;
        let (new, old) = (dir.join(WORK).join("new"), dir.join(WORK).join("old"));
        let total = diff.iter().map(|x| x.packed).sum::<u64>().max(1) as f64;
        let (mut done, mut last) = (0u64, -1f64);
        for x in &diff {
            let staged = new.join(&x.name);
            // Already here: from an interrupted download, or from the version left behind when going back
            if !matches(&staged, x) && !(matches(&old.join(&x.name), x) && move_file(&old.join(&x.name), &staged).is_ok()) {
                let mut attempt = 0;
                loop {
                    let mut got = 0u64;
                    let r = download(&client, &url, x, &staged, |n| {
                        got += n;
                        let pct = (done + got) as f64 / total * 100.0;
                        if pct - last >= 0.5 {
                            last = pct;
                            progress(app, "game", pct, format!("Descargando el juego {name}: {} de {} MB", (done + got) / 1_000_000, total as u64 / 1_000_000));
                        }
                    })
                    .await;
                    match r {
                        Ok(()) => break,
                        Err(err) if attempt >= 3 => return Err(err),
                        Err(_) => attempt += 1,
                    }
                    tokio::time::sleep(Duration::from_secs(2 * attempt)).await;
                    last = -1.0;
                }
            }
            done += x.packed;
        }
        let mut s = load_settings();
        if !diff.is_empty() {
            if is_open(&dir) {
                return Err("Cierra el juego para terminar de actualizarlo. Lo descargado se conserva.".into());
            }
            progress(app, "game", 100.0, "Instalando la versión nueva del juego…");
            let _ = fs::remove_dir_all(&old);
            swap(&dir, &diff.iter().map(|x| x.name.clone()).collect::<Vec<_>>(), &new, &old)?;
            let _ = fs::remove_dir_all(&new);
            s.game_previous = Some(s.game_package.take().unwrap_or_else(|| "anterior".into()));
        }
        s.game_package = Some(name.clone());
        s.game_skip = None;
        save_settings(&s)?;
        *m.game.lock().unwrap() = GameInfo { latest: Some(name.clone()), pending: None, note: None, checked_at: unix(std::time::SystemTime::now()) };
        Ok(if diff.is_empty() { format!("El juego ya está en la última versión: {name}.") } else { format!("Juego actualizado a {name}. La primera vez tarda unos minutos en abrir.") })
    }
    .await;
    finish(app, result)
}

/// Exchanges the installed files for the ones of the previous version. Automatic updates leave it alone until the next version.
pub fn restore(app: &AppHandle, m: &Manager) -> Result<String, String> {
    let result = (|| {
        let dir = game_dir_closed()?;
        let (old, aside) = (dir.join(WORK).join("old"), dir.join(WORK).join("aside"));
        let mut names = vec![];
        files_in(&old, &old, &mut names);
        let mut s = load_settings();
        let previous = s.game_previous.clone().filter(|_| !names.is_empty()).ok_or("No hay una versión anterior guardada.")?;
        let _ = fs::remove_dir_all(&aside);
        swap(&dir, &names, &old, &aside)?;
        let _ = fs::remove_dir_all(&old);
        fs::rename(&aside, &old).map_err(e)?;
        s.game_skip = s.game_package.take();
        s.game_previous = s.game_skip.clone();
        s.game_package = Some(previous.clone());
        save_settings(&s)?;
        m.game.lock().unwrap().pending = None;
        Ok(format!("El juego volvió a la versión {previous}."))
    })();
    finish(app, result)
}

fn finish(app: &AppHandle, result: Result<String, String>) -> Result<String, String> {
    match &result {
        Ok(msg) => progress(app, "done", 100.0, msg.clone()),
        Err(err) => progress(app, "error", 0.0, err.clone()),
    }
    result
}
