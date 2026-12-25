#![windows_subsystem = "windows"]

use reqwest::{Method, StatusCode};
use serde_json::{json, Value};
use tauri::{Manager as _, State};

mod manager;

/// Calls the GM API of the local server started by this app. The token never reaches the interface.
#[tauri::command]
async fn gm_request(m: State<'_, manager::Manager>, method: String, path: String, body: Option<Value>, language: String) -> Result<Value, String> {
    let token = m.token().ok_or("Primero inicia el servidor en modo normal.")?;
    let method = match method.as_str() {
        "GET" => Method::GET,
        "POST" => Method::POST,
        _ => return Err("Método no permitido.".into()),
    };
    if path.is_empty() || !path.chars().all(|c| c.is_ascii_alphanumeric() || c == '/' || c == '-') {
        return Err("La ruta no es válida.".into());
    }
    let mut request = manager::http()
        .request(method, format!("{}/api/gm/{path}", manager::server_url()))
        .header("X-GM-Token", token)
        .header("X-Meru-Lang", if language == "en" { "en" } else { "es" })
        .timeout(std::time::Duration::from_secs(60));
    if let Some(payload) = body {
        request = request.json(&payload);
    }
    let response = request.send().await.map_err(|_| "El servidor todavía no responde.".to_string())?;
    let status = response.status();
    let text = response.text().await.map_err(|e| e.to_string())?;
    let value: Value = serde_json::from_str(&text).unwrap_or_else(|_| json!({}));
    if !status.is_success() {
        return Err(match value.get("error").and_then(Value::as_str) {
            Some(message) => message.to_string(),
            None => format!("El servidor respondió {} {}.", status.as_u16(), StatusCode::canonical_reason(&status).unwrap_or("")),
        });
    }
    Ok(value)
}

const RETRY: &str = "MERU_OPEN_RETRY";
const MAX_RETRIES: u32 = 20;

/// Windows sometimes answers "resource in use" (0x800700AA) for a while when a WebView2 window is created. A failed attempt leaves
/// this process unusable, so it opens itself again; from the fourth attempt with another WebView2 folder. Returns false to stop here.
fn open_window(app: &tauri::App) -> bool {
    let attempt: u32 = std::env::var(RETRY).ok().and_then(|n| n.parse().ok()).unwrap_or(0);
    let result = (|| {
        // only for tests: the first attempts fail
        if cfg!(debug_assertions) && std::env::var("MERU_TEST_FAIL").ok().and_then(|n| n.parse::<u32>().ok()).is_some_and(|n| attempt < n) {
            return Err("fallo de prueba".to_string());
        }
        let config = app.config().app.windows.first().ok_or("falta la ventana en la configuración")?;
        let mut window = tauri::WebviewWindowBuilder::from_config(app.handle(), config).map_err(|e| e.to_string())?;
        if attempt >= 3 {
            window = window.data_directory(std::env::temp_dir().join(format!("meru-gm-tools-{}", std::process::id())));
        }
        window.build().map(|_| ()).map_err(|e| e.to_string())
    })();
    let Err(error) = result else {
        if attempt > 0 {
            manager::app_log(&format!("ventana abierta en el intento {}", attempt + 1));
        }
        return true;
    };
    manager::app_log(&format!("intento {}: no se pudo abrir la ventana: {error}", attempt + 1));
    if attempt < MAX_RETRIES {
        std::thread::sleep(std::time::Duration::from_millis(1200));
        if let Ok(exe) = std::env::current_exe() {
            if std::process::Command::new(exe).env(RETRY, (attempt + 1).to_string()).spawn().is_ok() {
                return false;
            }
        }
    }
    rfd::MessageDialog::new()
        .set_level(rfd::MessageLevel::Error)
        .set_title("Meru GM Tools")
        .set_description(format!("Windows no dejó abrir la ventana. Reinicia el PC y vuelve a intentar.\n\nMotivo: {error}"))
        .show();
    false
}

fn main() {
    tauri::Builder::default()
        .manage(manager::Manager::default())
        .setup(|app| {
            if !open_window(app) {
                std::process::exit(0);
            }
            manager::spawn_auto_updater(app.handle().clone());
            Ok(())
        })
        .invoke_handler(tauri::generate_handler![
            gm_request,
            manager::manager_status,
            manager::manager_update,
            manager::manager_start,
            manager::manager_stop,
            manager::manager_set_auto_update,
            manager::manager_pick_game_dir,
            manager::manager_prepare_game,
            manager::manager_game_check,
            manager::manager_game_update,
            manager::manager_game_restore,
            manager::manager_play,
            manager::manager_import,
            manager::manager_log_tail,
            manager::manager_open_folder,
            manager::android::android_status,
            manager::android::android_build,
            manager::android::android_install,
            manager::android::android_reveal,
        ])
        .build(tauri::generate_context!())
        .expect("no se pudo iniciar Meru GM Tools")
        .run(|app, event| {
            if let tauri::RunEvent::Exit = event {
                manager::stop_server_inner(&app.state::<manager::Manager>());
            }
        });
}
