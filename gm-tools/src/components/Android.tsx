import { For, Show, createEffect, createSignal, on } from 'solid-js';
import { invoke } from '@tauri-apps/api/core';
import { num, run, size, tr, when, type Status } from '../lib';

type Built = { game: string; meru: string; scenes: number; created: number; size: number };
type AndroidStatus = { built?: Built; file: string; latestGame?: string; latestMeru?: string; note?: string };

/** The game for the phone: creates the patched APK and installs it by USB. */
export function AndroidPanel(props: { status?: Status; act: (command: string, args?: Record<string, unknown>) => void }) {
  const [state, setState] = createSignal<AndroidStatus>();
  const busy = () => props.status?.busy ?? true;
  // again when a task ends: it may have created another APK
  createEffect(on(() => props.status?.busy, (b) => { if (!b) void run(async () => { setState(await invoke<AndroidStatus>('android_status')); }); }));
  const built = () => state()?.built;
  const newer = () => { const b = built(), s = state(); return b && s ? [s.latestGame && s.latestGame !== b.game ? `${tr('juego', 'game')} ${s.latestGame}` : '', s.latestMeru && s.latestMeru !== b.meru ? `Meru ${s.latestMeru}` : ''].filter(Boolean).join(', ') : ''; };
  const facts = (b: Built): [string, string][] => [
    [tr('Versión del juego', 'Game version'), b.game], [tr('Servidor Meru', 'Meru server'), b.meru], [tr('Escenas incluidas', 'Scenes included'), num(b.scenes)],
    [tr('Creado', 'Created'), when(b.created)], [tr('Tamaño', 'Size'), size(b.size)], [tr('Archivo', 'File'), state()!.file],
  ];
  return (
    <div class="columns">
      <section>
        <h2>{tr('APK para el teléfono', 'APK for the phone')}</h2>
        <Show when={state()} fallback={<p class="muted">{tr('Cargando…', 'Loading…')}</p>}>
          <dl><Show when={built()} fallback={<div class="row"><dt>{tr('Estado', 'Status')}</dt><dd>{tr('Sin crear', 'Not created')}<Show when={state()!.latestGame}><small>{tr('Última versión oficial', 'Latest official version')}: {state()!.latestGame}</small></Show></dd></div>}>
            {(b) => <For each={facts(b())}>{([k, v]) => <div class="row"><dt>{k}</dt><dd>{v}</dd></div>}</For>}</Show></dl>
          <Show when={newer()}><p class="note">{tr('Hay versión nueva', 'New version available')}: {newer()}. {tr('Actualiza el APK e instálalo encima; la partida del teléfono se conserva.', 'Update the APK and install it over the old one; the save on the phone is kept.')}</p></Show>
          <Show when={state()!.note}><p class="note">{state()!.note}</p></Show>
          <span class="buttons">
            <button class={built() && !newer() ? '' : 'primary'} disabled={busy()} onClick={() => props.act('android_build', { pick: false })}>{built() ? tr('Actualizar APK', 'Update APK') : tr('Crear APK', 'Create APK')}</button>
            <button disabled={busy()} onClick={() => props.act('android_build', { pick: true })}>{tr('Usar un APK oficial de este PC', 'Use an official APK from this PC')}</button>
          </span>
          <Show when={!built()}><p class="muted">{tr('Descarga el APK oficial (unos 240 MB) y le añade el servidor y las escenas de este PC.', 'Downloads the official APK (about 240 MB) and adds the server and the scenes of this PC.')}</p></Show>
        </Show>
      </section>
      <section>
        <h2>{tr('Instalar', 'Install')}</h2>
        <dl>
          <div class="row"><dt>{tr('Por USB', 'By USB')}</dt><dd>{tr('Con la depuración USB activada en el teléfono', 'With USB debugging enabled on the phone')}</dd><div class="row-end"><button class={built() && !newer() ? 'primary' : ''} disabled={busy() || !built()} onClick={() => props.act('android_install')}>{tr('Instalar', 'Install')}</button></div></div>
          <div class="row"><dt>{tr('Sin cable', 'Without cable')}</dt><dd>{tr('Copia el archivo al teléfono y ábrelo ahí', 'Copy the file to the phone and open it there')}</dd><div class="row-end"><button disabled={!built()} onClick={() => void invoke('android_reveal')}>{tr('Ver archivo', 'Show file')}</button></div></div>
          <div class="row"><dt>{tr('Requisitos', 'Requirements')}</dt><dd>{tr('Android 8 o posterior, ARM de 64 bits, e internet para imágenes y voces', 'Android 8 or later, 64-bit ARM, and internet for images and voices')}</dd></div>
          <div class="row"><dt>{tr('Partida', 'Save')}</dt><dd>{tr('Se guarda en el teléfono, aparte de la del PC. Desinstalar la app la borra', 'Kept on the phone, apart from the PC one. Uninstalling the app deletes it')}</dd></div>
          <div class="row"><dt>{tr('Juego oficial', 'Official game')}</dt><dd>{tr('Pueden estar instalados los dos', 'Both can be installed')}</dd></div>
        </dl>
      </section>
    </div>
  );
}
