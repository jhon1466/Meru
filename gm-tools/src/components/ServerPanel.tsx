import { Show, createSignal, type JSX } from 'solid-js';
import { invoke } from '@tauri-apps/api/core';
import { num, said, size, tr, when, type ServerStatus, type Status } from '../lib';
import type { Tab } from './GMApp';

const Row = (p: { label: string; children: JSX.Element; action?: JSX.Element }) => <div class="row"><dt>{p.label}</dt><dd>{p.children}</dd><Show when={p.action}><div class="row-end">{p.action}</div></Show></div>;

export default function ServerPanel(props: { status?: Status; server?: ServerStatus; act: (command: string, args?: Record<string, unknown>) => void; go: (t: Tab) => void }) {
  const [importing, setImporting] = createSignal(false);
  const busy = () => props.status?.busy ?? true;
  const off = () => <span class="muted">{props.status?.capture ? tr('No disponible en modo captura', 'Not available in capture mode') : props.status?.running ? tr('Cargando…', 'Loading…') : tr('Servidor apagado', 'Server stopped')}</span>;
  return (
    <Show when={props.status}>{(s) => {
      const update = () => (s().updateAvailable ? s().latestVersion : undefined);
      return <div class="columns">
        <section>
          <h2>{tr('Servidor', 'Server')}</h2>
          <dl>
            <Row label={tr('Versión', 'Version')} action={<button disabled={busy()} onClick={() => props.act('manager_update')}>{update() ? tr('Actualizar', 'Update') : tr('Buscar actualización', 'Check for update')}</button>}>
              {s().serverVersion ?? tr('Sin instalar', 'Not installed')}
              <small>{update() ? `${tr('Disponible', 'Available')}: ${update()}` : s().checkedAt ? `${tr('Sin actualizaciones. Comprobado', 'No updates. Checked')} ${when(s().checkedAt)}` : tr('Comprobando…', 'Checking…')}</small><Show when={s().webNote}><small>{said(s().webNote!)}</small></Show></Row>
            <Row label="GM Tools">{s().appVersion}</Row>
            <Row label={tr('Actualización automática', 'Automatic update')} action={<input type="checkbox" class="switch" aria-label={tr('Actualización automática', 'Automatic update')} checked={s().autoUpdate} onChange={(e) => props.act('manager_set_auto_update', { autoUpdate: e.currentTarget.checked })}/>}>
              {s().autoUpdate ? tr('Activada', 'On') : tr('Desactivada', 'Off')}<small>github.com/{s().repo}, {tr('se busca cada 15 min y se instala con el servidor apagado', 'checked every 15 min, installed while the server is stopped')}</small></Row>
            <Row label={tr('Cuentas', 'Accounts')} action={<button onClick={() => props.go('accounts')}>{tr('Administrar', 'Manage')}</button>}>{props.server ? num(props.server?.accounts ?? 0) : off()}</Row>
            <Row label={tr('Errores', 'Errors')} action={<button onClick={() => props.go('log')}>{tr('Ver registro', 'View log')}</button>}>{props.server ? (props.server?.errors.length ? <span class="alert">{tr('Hay errores anotados', 'Errors were logged')}</span> : tr('Ninguno', 'None')) : off()}</Row>
          </dl>
        </section>
        <section>
          <h2>{tr('Juego', 'Game')}</h2>
          <dl>
            <Row label={tr('Carpeta', 'Folder')} action={<button disabled={busy()} onClick={() => props.act('manager_pick_game_dir')}>{tr('Cambiar', 'Change')}</button>}>{s().gameDir ?? <span class="alert">{tr('No encontrada', 'Not found')}</span>}</Row>
            <Row label={tr('Versión', 'Version')} action={<span class="buttons"><Show when={s().gamePrevious}><button disabled={busy()} onClick={() => props.act('manager_game_restore')}>{tr('Volver a la', 'Go back to')} {s().gamePrevious}</button></Show><button disabled={busy() || !s().gameDir} onClick={() => props.act(s().gamePending ? 'manager_game_update' : 'manager_game_check')}>{s().gamePending ? tr('Actualizar', 'Update') : tr('Buscar actualización', 'Check for update')}</button></span>}>
              {s().gameVersion ?? (s().gamePending ? tr('Anterior a la oficial', 'Older than the official one') : tr('Sin comprobar', 'Not checked'))}
              <small>{s().gamePending ? `${tr('Disponible', 'Available')}: ${s().gameLatest}, ${size(s().gamePending!)}` : s().gameCheckedAt ? `${tr('Última oficial', 'Latest official')}: ${s().gameLatest}. ${tr('Comprobado', 'Checked')} ${when(s().gameCheckedAt)}` : s().gameDir ? tr('Comprobando…', 'Checking…') : ''}</small><Show when={s().gameNote}><small class="alert">{said(s().gameNote!)}</small></Show></Row>
            <Row label="BepInEx" action={<Show when={s().gameDir && s().installed && !(s().bepinex && s().pluginCurrent)}><button disabled={busy()} onClick={() => props.act('manager_prepare_game')}>{tr('Instalar', 'Install')}</button></Show>}>{s().bepinex ? tr('Instalado', 'Installed') : tr('No instalado. Se instala al elegir la carpeta o iniciar el servidor', 'Not installed. Installed when you choose the folder or start the server')}</Row>
            <Row label={tr('Plugin de Meru', 'Meru plugin')}>{s().pluginCurrent ? tr('Instalado, igual al del servidor', 'Installed, same as the server') : s().pluginReady ? tr('Versión distinta a la del servidor. Se reemplaza al iniciarlo', 'Different from the server version. Replaced on start') : tr('No instalado. Se instala al iniciar el servidor', 'Not installed. Installed when the server starts')}</Row>
            <Row label={tr('Datos del juego', 'Game data')}>{props.server ? when(props.server?.gameData ?? 0, false) : off()}</Row>
          </dl>
        </section>
        <section>
          <h2>{tr('Partida', 'Save')}</h2>
          <dl>
            <Row label={tr('Archivo', 'File')} action={<button onClick={() => void invoke('manager_open_folder')}>{tr('Abrir carpeta', 'Open folder')}</button>}>{s().dataDir}\userdata\meru.db</Row>
            <Row label={tr('Último guardado', 'Last saved')}>{s().hasSave ? `${when(s().saveModified)}, ${size(s().saveBytes)}` : tr('Todavía no hay partida', 'No save yet')}</Row>
            <Row label={tr('Respaldos', 'Backups')}>{s().backups ? `${s().backups}. ${tr('El último es del', 'Last one from')} ${when(s().lastBackup)}` : tr('Ninguno', 'None')}<small>{tr('Se crea uno antes de actualizar o importar. Se guardan 10', 'One is made before updating or importing. 10 are kept')}</small></Row>
            <Show when={s().importFrom}>
              <Row label={tr('Importar', 'Import')} action={<Show when={!importing()}><button disabled={busy() || s().running} onClick={() => (s().hasSave ? setImporting(true) : props.act('manager_import'))}>{tr('Importar', 'Import')}</button></Show>}>{s().importFrom}\src\Meru\meru.db
                <Show when={importing()} fallback={<small>{s().running ? tr('Requiere detener el servidor', 'The server must be stopped') : ''}</small>}><small class="alert">{tr('Reemplaza la partida actual. Antes se respalda.', 'Replaces the current save. It is backed up first.')}</small>
                  <span class="buttons"><button class="danger" onClick={() => { setImporting(false); props.act('manager_import'); }}>{tr('Reemplazar', 'Replace')}</button><button onClick={() => setImporting(false)}>{tr('Cancelar', 'Cancel')}</button></span></Show></Row></Show>
          </dl>
        </section>
        <section>
          <h2>{tr('Escenas', 'Scenes')}</h2>
          <dl>
            <Row label={tr('Disponibles', 'Available')}>{props.server ? `${num(props.server?.scenesReady ?? 0)} ${tr('de', 'of')} ${num(props.server?.scenes ?? 0)}` : off()}</Row>
            <Row label={tr('Episodios bloqueados', 'Locked episodes')} action={<button onClick={() => props.go('scenes')}>{tr('Ver lista', 'View list')}</button>}>{props.server ? num(props.server?.lockedEpisodes ?? 0) : off()}</Row>
          </dl>
        </section>
      </div>;
    }}</Show>
  );
}
