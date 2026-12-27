<div align="center">

<img src="assets/logo.png" alt="Meru" width="160" />

# Meru

**Servidor privado de Muv-Luv Girls Garden X (PC) con GM Tools**

[![Release](https://img.shields.io/github/v/release/jhon1466/Meru?style=for-the-badge&color=b5173f&label=release)](https://github.com/jhon1466/Meru/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/jhon1466/Meru/total?style=for-the-badge&color=52525b)](https://github.com/jhon1466/Meru/releases)
[![Last commit](https://img.shields.io/github/last-commit/jhon1466/Meru?style=for-the-badge&color=a3a3a3)](https://github.com/jhon1466/Meru/commits)

![.NET](https://img.shields.io/badge/.NET-10.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)
![C#](https://img.shields.io/badge/C%23-server-239120?style=for-the-badge)
![SQLite](https://img.shields.io/badge/SQLite-database-003B57?style=for-the-badge&logo=sqlite&logoColor=white)
![Rust](https://img.shields.io/badge/Rust-GM%20Tools-B7410E?style=for-the-badge&logo=rust&logoColor=white)
![BepInEx](https://img.shields.io/badge/BepInEx-6-4B5563?style=for-the-badge)
![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?style=for-the-badge)

<a href="https://github.com/jhon1466/Meru/releases/latest"><img src="https://img.shields.io/badge/Descargar%20Meru%20GM%20Tools-b5173f?style=for-the-badge&logo=github&logoColor=white" alt="Descargar Meru GM Tools" /></a>
<a href="https://discord.gg/sfPVdxpv98"><img src="https://img.shields.io/badge/%C3%9Anete%20a%20Discord-5865F2?style=for-the-badge&logo=discord&logoColor=white" alt="Discord" /></a>
<a href="https://ko-fi.com/jhon1466"><img src="https://img.shields.io/badge/Ap%C3%B3yame%20en%20Ko--fi-FF5E5B?style=for-the-badge&logo=ko-fi&logoColor=white" alt="Apóyame en Ko-fi" /></a>

**Español** · [English](README.en.md) · [中文](README.zh.md) · [日本語](README.ja.md)

</div>

<div align="center">

<a href="https://discord.gg/sfPVdxpv98"><img src="https://img.shields.io/badge/Discord-%C3%9Anete%20a%20Discord-5865F2?style=for-the-badge&logo=discord&logoColor=white&labelColor=404EED" alt="Discord" height="40" /></a>

¿Dudas, errores o ideas? Únete al **servidor de Discord**: ahí se anuncian las novedades, se reportan fallos y se ayuda con la instalación.

</div>

> **Meru es gratuito y no comercial.** Si alguien te lo vendió, te estafaron: pide el reembolso y denuncia al vendedor. La única descarga oficial es este repositorio.

---

Servidor privado de **Muv-Luv Girls Garden X** para el cliente de PC de EROLABS (versión **95**), escrito en C# (.NET 10) con base de datos SQLite, y **Meru GM Tools**, una app de escritorio (Tauri + Rust + SolidJS) que instala, actualiza y administra todo.

> Proyecto sin ánimo de lucro, hecho con fines educativos y de preservación. No está afiliado a KMS, a EROLABS ni a los titulares de Muv-Luv. **No incluye el cliente del juego, ni sus imágenes, voces o escenas**: necesitas tu propio cliente de PC. El juego es solo para mayores de 18 años.

---

## Forma recomendada: Meru GM Tools

**No hace falta instalar .NET ni compilar nada.** GitHub compila cada versión y Meru GM Tools la descarga, comprueba e instala en `%LOCALAPPDATA%\MeruServer`, sin tocar tu partida.

1. Descarga `Meru-GM-Tools.exe` de [Releases](https://github.com/jhon1466/Meru/releases) y ábrelo. Pide permisos de administrador.
2. En **Servidor → Juego**, elige la carpeta del juego si no la encontró solo. BepInEx y el plugin de Meru se instalan ahí automáticamente.
3. Pulsa **Iniciar servidor**.
4. Pulsa **Abrir el juego**. En la ventana de inicio de sesión, crea tu cuenta la primera vez. Es una cuenta local, no la de EROLABS.

La primera vez que abre el juego tarda unos minutos, porque BepInEx prepara sus archivos.

Para volver al servidor oficial, detén el servidor y abre el juego de la forma normal: con Meru apagado, el plugin no cambia nada.

---

## Meru GM Tools

| Sección | Para qué sirve |
|---|---|
| **Servidor** | Iniciar, detener, abrir el juego, actualizar el servidor y el juego, respaldos |
| **Cuentas** | Perfil, nivel, rareza y afecto de cada personaje, contraseña, límites diarios y borrar cuenta |
| **Entregar** | Personajes, objetos, recuerdos, gemas y dinero |
| **Códigos** | Crear códigos de regalo para canjear en el juego |
| **Escenas** | Elegir la ruta A o B de la historia, desbloquear episodios, ver cuáles no tienen archivo y buscar escenas nuevas |
| **Android** | Crear el APK para el teléfono e instalarlo por USB |
| **Registro** | Actividad y errores del servidor |

Disponible en **español e inglés**.

### Android

En **Android → Crear APK**, GM Tools descarga el APK oficial y le añade el servidor y las escenas de tu PC. Después lo instala por USB, o copias el archivo al teléfono. El juego funciona sin el PC, con sus propias cuentas, y puede convivir con el oficial. Dentro del juego, el botón flotante de EROLABS abre un GM Tools para el teléfono: cuenta, personajes, entregas, escenas, contraseña, cambiar o eliminar la cuenta e idioma. Desde ahí también se actualiza el servidor del teléfono; una versión nueva del juego sí necesita otro APK. Requiere Android 8 o posterior, ARM de 64 bits e internet para imágenes y voces.

> Desinstalar la app borra la partida del teléfono. Las versiones nuevas se instalan encima y la conservan.

### Actualizaciones

- **Servidor y GM Tools:** se buscan cada 15 minutos. Se instalan solos con el servidor apagado, o con el botón **Actualizar**. Antes se guarda un respaldo de la partida.
- **Juego:** se consulta la página oficial cada hora y se descargan solo los archivos que cambiaron. Se puede volver a la versión anterior.
- **Escenas:** se buscan al encender el servidor y cada 15 minutos.

---

## Estado

### Funciona
- [x] Registro, inicio de sesión y varias cuentas locales
- [x] Partida guardada en SQLite, con respaldo antes de cada actualización
- [x] Personajes: nivel, rareza, afecto, módulos, engranajes, OS y Level Link
- [x] Equipos, recuerdos, fondos, música y perfil
- [x] Historia, simulaciones, laberinto y Ejercicios
- [x] Gacha, lista de deseos y tienda con gemas y oro
- [x] Misiones, pases, bonos de inicio, voluntariado y reinicio diario
- [x] Amigos, círculos, rankings y códigos de regalo
- [x] Los episodios sin archivo aparecen bloqueados en vez de fallar
- [x] Jugar en Android sin el PC

### Pendiente
- [ ] Total War, Zartum War, MG Battle, Grand Prix y Ejercicios Conjuntos
- [ ] Batallas de círculo y minijuegos
- [ ] Cambiar aflicciones del laberinto
- [ ] Escenas que faltan, sobre todo de recuerdos
- [ ] Jugar sin internet: las imágenes y voces vienen del CDN oficial

---

## Compilar a mano

Solo hace falta si quieres desarrollar.

| Requisito | Detalle |
|---|---|
| Sistema | Windows 10/11 x64 |
| [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) | servidor y plugin |
| [Node.js](https://nodejs.org) 24 y [Rust](https://rustup.rs) | GM Tools |

```powershell
# GM Tools + servidor, en la carpeta release
powershell -ExecutionPolicy Bypass -File scripts/build-release.ps1

# Solo el servidor
dotnet run --project src/Meru
```

### Estructura

| Ruta | Contenido |
|---|---|
| `src/Meru` | Servidor ASP.NET Core y API GM (`/api/gm/*`, solo desde este PC) |
| `src/Meru.ClientRedirect` | Plugin de BepInEx que conecta el juego con Meru |
| `gm-tools` | Meru GM Tools (Tauri 2 + Astro + SolidJS) |
| `android` | Pantalla de inicio y lanzador del servidor en Android |
| `data` | Tablas del juego que usa el servidor |
| `scripts` | Compilación de la versión completa |
| `.github/workflows` | Compilación y publicación en Releases |

Los detalles técnicos están en [`docs/DESARROLLO.md`](docs/DESARROLLO.md).

---

## Créditos

- [GardenSandbox-Scenes](https://github.com/takoyune/GardenSandbox-Scenes), de takoyune: archivo de escenas.
- [BepInEx](https://github.com/BepInEx/BepInEx): carga del plugin.
- [OpenSSL](https://www.openssl.org) compilado por [KDAB](https://github.com/KDAB/android_openssl) y [SQLite](https://sqlite.org): servidor en Android.

---

## Licencia

Meru se publica bajo la **PolyForm Noncommercial License 1.0.0** (ver [`LICENSE`](LICENSE)).

Se permite el uso personal, la investigación, los proyectos de hobby y cualquier otro fin no comercial. **Cualquier uso comercial** (vender el software, incluirlo en un producto de pago o usarlo en un servicio de pago) requiere una licencia escrita del autor.

La licencia cubre el código de Meru. El juego, sus personajes, nombres, datos e imágenes pertenecen a sus dueños.
