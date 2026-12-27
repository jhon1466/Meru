# Meru: notas de desarrollo

Cómo usar Meru está en el [README](../README.md).

## Cómo se publican las versiones

Cada subida a `main` ejecuta [release.yml](../.github/workflows/release.yml), que compila todo con
[build-release.ps1](../scripts/build-release.ps1) y publica `manifest.json`, `meru-server-win-x64.zip`,
`meru-android-arm64.zip` y `Meru-GM-Tools.exe`. GM Tools
comprueba el SHA-256 de cada archivo antes de instalarlo y vuelve a la versión anterior si la nueva no arranca.

El mismo script compila en este PC y deja el resultado en `release\`; ese GM Tools instala desde su propia carpeta, sin internet.

`/api/gm/*` solo responde a este PC y con la clave que GM Tools crea en cada inicio.

## Android

[build-android.ps1](../scripts/build-android.ps1) crea `meru-android-arm64.zip`, que no contiene nada del juego:

- El mismo servidor, publicado para `linux-musl-arm64` y con el runtime de .NET para Android (`linux-bionic-arm64`), SQLite y OpenSSL 3.
- `libmeru.so` ([launcher.c](../android/native/launcher.c)): programa que carga .NET. Va en la carpeta de librerías porque Android solo deja ejecutar desde ahí.
- `classes.dex` ([Server.java](../android/java/com/meru/Server.java)): pantalla que extrae e inicia el servidor en `127.0.0.1:5757` y abre el juego.

GM Tools ([apk.rs](../gm-tools/src-tauri/src/apk.rs)) toma el APK oficial y cambia las direcciones del juego y del SDK, el nombre del paquete
(`com.meru.muvluvgg`) y la pantalla de inicio; añade lo anterior y las escenas del PC, y firma con una clave propia de cada PC
(`%LOCALAPPDATA%\MeruServer\android\key`). Con otra clave, Android no deja actualizar sin desinstalar.

Con `Meru:Phone` el inicio de sesión es [phone.html](../src/Meru/wwwroot/portal/phone.html), con usuario y contraseña como en el PC. «Continuar como meru» abre la
cuenta que creaban solas las primeras versiones. El registro está en
`Android/data/com.meru.muvluvgg/files/server.log`.

El botón flotante de EROLABS abre la misma dirección que el inicio de sesión. Con la partida ya abierta (`RealtimeHub.InGame`) el servidor
responde con [gm.html](../src/Meru/wwwroot/portal/gm.html), que usa `/api/gm`. Lo que cambia el GM, también desde el PC, llega al juego
abierto dentro de su siguiente respuesta ([LiveChanges.cs](../src/Meru/Services/Game/LiveChanges.cs)).

El servidor se actualiza desde esa página con [PhoneUpdater.cs](../src/Meru/Services/PhoneUpdater.cs): descarga `meru-android-arm64.zip` de la última
versión, lo comprueba y termina con el código 42; `Server.java` lo instala y reabre la app. Si el servidor nuevo no arranca, vuelve al del
APK. Sube `SHELL` en `Server.java` cuando un servidor nuevo necesite cambios en `android/`: esas versiones piden un APK nuevo.

Compilarlo a mano requiere el SDK de Android con el NDK y un JDK. Para probar el parcheador sin GM Tools:

```powershell
cargo run --release --example patch -- oficial.apk meru-android-arm64.zip escenas Meru.apk clave
```

## Cuentas nuevas

[NewPlayerBuilder.cs](../src/Meru/Services/Game/NewPlayerBuilder.cs) crea al jugador con lo inicial del juego, igual en PC y Android. Solo se añaden solos la lista
de deseos y los pases, que en el oficial se pagan con dinero real. **Dar todo** (GM Tools) entrega el resto.

Los textos que escribe `src-tauri` están en español; su inglés está en [messages.ts](../gm-tools/src/messages.ts).

## Ejecutar el servidor sin GM Tools (desarrollo)

### Modo servidor privado (normal)
```powershell
dotnet run --project src/Meru
```

### Modo captura (tráfico real contra tu cuenta oficial, sin proxy)
```powershell
dotnet run --project src/Meru -- --capture
```
En este modo el juego conecta **100% normal al servidor oficial** y guarda cada petición/respuesta `/api/...` ya decodificada (MessagePack / GZip / JSON → JSON legible) en `captures\<fecha>\`.

Por defecto escucha en `http://127.0.0.1:5000` y crea automáticamente la base de datos SQLite `meru.db`.

- Portal de Login / Registro (WebView2): `http://127.0.0.1:5000/portal/`
- Config del SDK de Erolabs emulado: `http://127.0.0.1:5000/conf/v2/config`

## Endpoints implementados

### Emulación EROLABS SDK v2.2.4
- `GET /conf/v2/config` — devuelve las URLs de config y del portal local (`/portal/`)
- `GET /api/v2/checkLoginUrl` — healthcheck del portal
- `GET /api/v2/user` — perfil de usuario del SDK (`userId`, `coins`, `guest: false`)
- `GET /api/v2/user/games/status/{gameId}` — estado de vinculación
- `POST /api/v2/account/game/bind` — vinculación de `gameAccount`
- `POST /api/v2/token/access` — renovación de `accessToken` / `refreshToken`
- `GET /api/v2/game/{gameId}/purchase/state` — verificación de entitlement
- `POST /portal/api/register` y `POST /portal/api/login` — registro y login con usuario/contraseña (PBKDF2)

### API del juego (MessagePack + JSON)
- `POST /api/Account/erolabs/auth` — valida `ErolabsAuthenticatePayload` (`AccessToken`, `DeviceId`) y devuelve `ErolabsAuthResult`
- `POST /api/Account/getHelloToken`
- `POST /api/Account/getAccessToken`
- `POST /api/Account/signIn`
- `POST /api/account/login`
- `GET /api/account/user/profile`
- `GET /api/episode/scenes/{sceneId}/dataSource` — URL firmada oficial o, si la escena nunca se descargó, aviso local
- `GET /meru-scenes/{sceneId}.bin` — escena local real (`data/scenes/`) o aviso de contenido no disponible

## Rutas A y B de la historia

Ocho capítulos tienen dos rutas. Cada uno tiene tres preguntas (`SceneBranch`); con dos respuestas hacia la segunda alumna, el contador
`EndingFactor` llega a 2 y el juego cambia los nodos del mapa por los de `OverrideLocationNodeMaster`. Los datos del juego no dicen qué
respuesta cuenta para cada ruta: la lista está en `StoryRouteService`. GM Tools cambia las tres respuestas a la vez.

## Escenas de historia y "memory episodes"

Las escenas (`/api/episode/scenes/{id}/dataSource`) son archivos `.bin` del CDN oficial que solo se pueden
descargar con una firma SAS que el servidor oficial genera para la cuenta que tiene el episodio desbloqueado.
Meru reutiliza todas las URLs firmadas que encuentra en `captures/` y en `data/scene-urls.json`.

El juego muestra bloqueados los episodios a los que les falta alguna escena (`Scene:LockMissing`, activado). El servidor entrega los
datos oficiales con ese único cambio (`MasterDataPatcher`). Al añadir el `.bin`, el episodio se abre en la siguiente entrada.

Al encender y cada 15 minutos, el servidor busca las escenas que faltan en `Scene:Repository` y añade solo las que son válidas (`SceneUpdater`). Si el repositorio corrige una escena que vino de ahí, la reemplaza; `scenes-sources.json` guarda el origen de cada una y las obtenidas de otra forma no se tocan.

El servidor privado desbloquea todos los recuerdos, así que el juego muestra episodios cuyas escenas nunca se
descargaron (la cuenta oficial no los tenía desbloqueados: el servidor oficial responde `400`). Antes, el cliente
recibía un error, lo ignoraba y se rompía con `InvalidOperationException: Sequence contains no elements`.

Ahora:
- Si existe `data/scenes/{sceneId}.bin`, Meru lo sirve directamente.
- Si no hay URL firmada, Meru sirve una escena mínima que explica el problema. `Meru.ClientRedirect` redirige las
  URLs `meru-scenes/...` al servidor local, así que el episodio abre y se cierra sin romper la partida.
- Para tener el contenido real: consigue el `.bin` (por ejemplo con `--capture` en una cuenta oficial que tenga el
  episodio desbloqueado) y déjalo en `data/scenes/{sceneId}.bin`, o añade su URL firmada a `data/scene-urls.json`.
- Se puede desactivar el aviso con `"Scene": { "Placeholder": false }` en `appsettings.json`.

El recolector (`SceneHarvester`) ya no se detiene cuando el servidor oficial responde `400` por episodios no
desbloqueados: los salta y sigue con el resto.

## Redirección automática del cliente (cero pasos manuales)

Al ejecutar `dotnet run --project src/Meru`, el propio servidor **Meru** hace todo automáticamente:

1. Compila **[Meru.ClientRedirect](../src/Meru.ClientRedirect/Plugin.cs)**.
2. Si **BepInEx 6 (Unity.IL2CPP win-x64)** no está instalado en `Meru:GameDirectory` (`<carpeta del juego>`), lo descarga e instala automáticamente sin tocar archivos originales del juego.
3. Copia `Meru.ClientRedirect.dll` en `BepInEx\plugins\` y crea `BepInEx\config\meru.client.redirect.cfg`.

### Cómo funciona al abrir el juego
- **Si Meru está encendido (`GET /meru/health` responde OK):** redirige automáticamente en memoria las URLs del SDK de Erolabs y del servidor del juego hacia `http://127.0.0.1:5000`.
- **Si Meru está apagado:** no aplica ningún patch y el juego entra 100% normal al **servidor oficial**, sin proxies ni cambios en archivos del juego.
