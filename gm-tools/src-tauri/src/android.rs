//! The game for Android phones: takes the official APK, adds the Meru server for Android and the scenes of this PC (apk.rs), and
//! installs it by USB if asked. The game then plays without this PC, with its own save in the phone.

use super::*;

const ANDROID_ZIP: &str = "meru-android-arm64.zip";
const ADB_URL: &str = "https://dl.google.com/android/repository/platform-tools-latest-windows.zip";

fn dir() -> PathBuf {
    p("android")
}
fn adb() -> PathBuf {
    dir().join("platform-tools").join("adb.exe")
}
fn output() -> PathBuf {
    dir().join("Meru.apk")
}

/// android\state.json: what the finished APK contains.
#[derive(Serialize, Deserialize, Clone, Default)]
#[serde(rename_all = "camelCase", default)]
pub struct Built {
    game: String,
    meru: String,
    scenes: usize,
    created: u64,
    size: u64,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
pub struct AndroidStatus {
    built: Option<Built>,
    file: String,
    latest_game: Option<String>,
    latest_meru: Option<String>,
    note: Option<String>,
}

fn built() -> Option<Built> {
    output().exists().then(|| fs::read_to_string(dir().join("state.json")).ok().and_then(|s| serde_json::from_str(&s).ok()))?
}

fn scenes_dir() -> PathBuf {
    p("userdata").join("data").join("scenes")
}

#[tauri::command]
pub async fn android_status(m: State<'_, Manager>) -> Result<AndroidStatus, String> {
    let url = game::official_url("android_url", ".apk").await;
    let latest_meru = m.latest.lock().unwrap().as_ref().map(|x| x.0.clone());
    Ok(AndroidStatus {
        built: built(),
        file: output().display().to_string(),
        latest_game: url.as_ref().ok().map(|u| game::label(u)),
        latest_meru,
        note: url.err(),
    })
}

/// The official APK, downloaded once per version. Returns its path and version.
async fn official(app: &AppHandle) -> Result<(PathBuf, String), String> {
    let url = game::official_url("android_url", ".apk").await?;
    let version = game::label(&url);
    let file = dir().join(format!("oficial-{version}.apk"));
    if file.exists() {
        return Ok((file, version));
    }
    let tmp = file.with_extension("part");
    download(app, &url, &tmp, "el juego oficial para Android", 70.0).await?;
    apk::check(&tmp)?;
    for old in fs::read_dir(dir()).into_iter().flatten().flatten().filter(|x| x.file_name().to_string_lossy().starts_with("oficial-") && x.path() != tmp) {
        let _ = fs::remove_file(old.path());
    }
    fs::rename(&tmp, &file).map_err(e)?;
    Ok((file, version))
}

async fn download(app: &AppHandle, url: &str, to: &Path, label: &str, up_to: f64) -> Result<(), String> {
    fs::create_dir_all(to.parent().unwrap()).map_err(e)?;
    let mut resp = http().get(url).send().await.and_then(|r| r.error_for_status()).map_err(|x| format!("No se pudo descargar {label}: {x}"))?;
    let total = resp.content_length().unwrap_or(0);
    let mut file = fs::File::create(to).map_err(e)?;
    let (mut done, mut last) = (0u64, 0u64);
    while let Some(chunk) = resp.chunk().await.map_err(|x| format!("Se cortó la descarga de {label}: {x}"))? {
        file.write_all(&chunk).map_err(e)?;
        done += chunk.len() as u64;
        if total > 0 && done - last > total / 100 {
            last = done;
            progress(app, "download", done as f64 / total as f64 * up_to, format!("Descargando {label}: {} de {} MB", done >> 20, total >> 20));
        }
    }
    if total > 0 && done != total {
        return Err(format!("La descarga de {label} quedó incompleta. Inténtalo otra vez."));
    }
    Ok(())
}

/// `pick`: use an official APK of this PC instead of downloading it.
#[tauri::command]
pub async fn android_build(app: AppHandle, m: State<'_, Manager>, pick: bool) -> Result<String, String> {
    let chosen = if pick {
        let Some(file) = rfd::AsyncFileDialog::new().set_title("APK oficial de Muv-Luv Girls Garden X").add_filter("APK", &["apk"]).pick_file().await else {
            return Ok(String::new());
        };
        Some(file.path().to_path_buf())
    } else {
        None
    };
    let _busy = Busy::take(&m)?;
    let result = build(&app, &m, chosen).await;
    match &result {
        Ok(msg) => progress(&app, "done", 100.0, msg.clone()),
        Err(err) => progress(&app, "error", 0.0, err.clone()),
    }
    result
}

async fn build(app: &AppHandle, m: &Manager, chosen: Option<PathBuf>) -> Result<String, String> {
    progress(app, "download", 0.0, "Preparando el APK…");
    let (input, version) = match chosen {
        Some(file) => {
            apk::check(&file)?;
            let version = game::label(&file.display().to_string().replace('\\', "/"));
            (file, version)
        }
        None => official(app).await?,
    };
    let rel = newest_release(m).await?;
    let payload = dir().join(ANDROID_ZIP);
    fetch(app, &rel, ANDROID_ZIP, &payload, "el servidor para Android").await?;
    let handle = app.clone();
    let source = payload.clone();
    tauri::async_runtime::spawn_blocking(move || {
        let mut last = 0.0;
        apk::patch(&input, &source, &scenes_dir(), &output(), &dir().join("key"), |pct| {
            if pct - last >= 1.0 {
                last = pct;
                progress(&handle, "install", pct, "Parcheando el APK…");
            }
        })
    })
    .await
    .map_err(e)??;
    let _ = fs::remove_file(&payload);
    let scenes = fs::read_dir(scenes_dir()).into_iter().flatten().flatten().filter(|x| x.path().extension().is_some_and(|s| s == "bin")).count();
    let state = Built { game: version, meru: rel.manifest.version, scenes, created: unix(std::time::SystemTime::now()), size: fs::metadata(output()).map(|x| x.len()).unwrap_or(0) };
    fs::write(dir().join("state.json"), serde_json::to_vec_pretty(&state).map_err(e)?).map_err(e)?;
    Ok("APK listo.".into())
}

fn run_adb(args: &[&str]) -> Result<String, String> {
    let out = hidden(Command::new(adb()).args(args).stdin(Stdio::null())).output().map_err(|x| format!("No se pudo usar adb: {x}"))?;
    Ok(format!("{}{}", String::from_utf8_lossy(&out.stdout), String::from_utf8_lossy(&out.stderr)))
}

#[tauri::command]
pub async fn android_install(app: AppHandle, m: State<'_, Manager>) -> Result<String, String> {
    let _busy = Busy::take(&m)?;
    let result = install(&app).await;
    match &result {
        Ok(msg) => progress(&app, "done", 100.0, msg.clone()),
        Err(err) => progress(&app, "error", 0.0, err.clone()),
    }
    result
}

async fn install(app: &AppHandle) -> Result<String, String> {
    if !output().exists() {
        return Err("Crea primero el APK.".into());
    }
    if !adb().exists() {
        let file = dir().join("adb.zip");
        download(app, ADB_URL, &file, "adb, la herramienta de Google para instalar por USB", 40.0).await?;
        zip::ZipArchive::new(fs::File::open(&file).map_err(e)?).map_err(e)?.extract(dir()).map_err(e)?;
        let _ = fs::remove_file(&file);
    }
    progress(app, "install", 45.0, "Buscando el teléfono…");
    let list = tauri::async_runtime::spawn_blocking(|| run_adb(&["devices"])).await.map_err(e)??;
    let phones: Vec<(&str, &str)> = list.lines().skip_while(|l| !l.starts_with("List of devices")).skip(1).filter_map(|l| l.split_once('\t')).map(|(a, b)| (a, b.trim())).collect();
    let ready: Vec<&str> = phones.iter().filter(|x| x.1 == "device").map(|x| x.0).collect();
    let serial = match ready[..] {
        [one] => one.to_string(),
        [] if phones.iter().any(|x| x.1 == "unauthorized") => return Err("El teléfono pide permiso: acepta «Permitir depuración USB» en su pantalla e inténtalo otra vez.".into()),
        [] => return Err("No se encontró ningún teléfono. Conéctalo por USB y activa la depuración USB en las opciones de desarrollador.".into()),
        _ => return Err("Hay varios teléfonos conectados. Deja solo uno.".into()),
    };
    progress(app, "install", 60.0, "Instalando en el teléfono. Si pregunta, acepta en su pantalla…");
    let file = output().display().to_string();
    let text = tauri::async_runtime::spawn_blocking(move || run_adb(&["-s", &serial, "install", "-r", &file])).await.map_err(e)??;
    if text.contains("Success") {
        return Ok("Instalado. Abre «Meru» en el teléfono.".into());
    }
    Err(match () {
        _ if text.contains("UPDATE_INCOMPATIBLE") => "El teléfono tiene un Meru creado en otro PC. Desinstálalo antes de instalar este; al hacerlo se borra la partida de ese teléfono.".into(),
        _ if text.contains("NO_MATCHING_ABIS") => "Este dispositivo no sirve: el juego necesita un teléfono ARM de 64 bits.".into(),
        _ if text.contains("OLDER_SDK") => "El teléfono necesita Android 8 o posterior.".into(),
        _ if text.contains("INSUFFICIENT_STORAGE") => "El teléfono no tiene espacio suficiente.".into(),
        _ if text.contains("USER_RESTRICTED") || text.contains("ABORTED") => "El teléfono rechazó la instalación. Acéptala en su pantalla o activa «Instalar vía USB».".into(),
        _ => format!("No se pudo instalar: {}", text.lines().rev().find(|l| !l.trim().is_empty()).unwrap_or("sin detalles").trim()),
    })
}

/// Shows the APK in the file explorer, to send it to the phone another way.
#[tauri::command]
pub fn android_reveal() {
    let _ = Command::new("explorer").arg(format!("/select,{}", output().display())).spawn();
}
