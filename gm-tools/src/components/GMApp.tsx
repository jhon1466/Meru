import { For, Match, Show, Switch, createEffect, createMemo, createSignal, on, onCleanup, onMount } from 'solid-js';
import { invoke } from '@tauri-apps/api/core';
import { listen } from '@tauri-apps/api/event';
import { Check, Clapperboard, Download, Gamepad2, Gift, LoaderCircle, Play, ScrollText, Server, Smartphone, Square, Ticket, Users, X } from 'lucide-solid';
import { duration, gm, language, run, said, setLanguage, toast, tr, type AccountRow, type Catalog, type ServerStatus, type Status } from '../lib';
import ServerPanel from './ServerPanel';
import Accounts from './Accounts';
import { CodesPanel, GivePanel } from './Give';
import { LogPanel, ScenesPanel } from './Scenes';
import { AndroidPanel } from './Android';

export type Progress = { stage: string; pct: number; message: string };
export type Tab = 'server' | 'accounts' | 'give' | 'codes' | 'scenes' | 'android' | 'log';

export default function GMApp() {
  const [tab, setTab] = createSignal<Tab>('server');
  const [status, setStatus] = createSignal<Status>();
  const [progress, setProgress] = createSignal<Progress>();
  const [catalog, setCatalog] = createSignal<Catalog>();
  const [accounts, setAccounts] = createSignal<AccountRow[]>([]);
  const [selected, setSelected] = createSignal<number>();
  const [server, setServer] = createSignal<ServerStatus>();
  const tabs = (): [Tab, string, typeof Server][] => [
    ['server', tr('Servidor', 'Server'), Server], ['accounts', tr('Cuentas', 'Accounts'), Users], ['give', tr('Entregar', 'Give'), Gift],
    ['codes', tr('Códigos', 'Codes'), Ticket], ['scenes', tr('Escenas', 'Scenes'), Clapperboard], ['android', 'Android', Smartphone], ['log', tr('Registro', 'Log'), ScrollText],
  ];
  // memos: status is replaced on every poll, the effects below must only run when these values change
  const ready = createMemo(() => Boolean(status()?.running && !status()?.capture && !status()?.busy));
  const version = createMemo(() => status()?.serverVersion);
  const busy = () => status()?.busy ?? true;
  const working = () => { const p = progress(); return p && p.stage !== 'done' && p.stage !== 'error' ? p : undefined; };
  const failed = () => (progress()?.stage === 'error' ? progress() : undefined);

  const refresh = async () => { try { setStatus(await invoke<Status>('manager_status')); } catch { /* next time */ } };
  const act = (command: string, args?: Record<string, unknown>) => { const p = run(() => invoke(command, args)); window.setTimeout(() => void refresh(), 150); void p.then(() => poll()); };
  const loadAccounts = async () => { const list = await gm<AccountRow[]>('GET', 'accounts'); setAccounts(list); if (!list.some((a) => a.id === selected())) setSelected(list.length === 1 ? list[0].id : undefined); };
  async function poll() {
    await refresh();
    if (!ready()) { setServer(undefined); return; }
    try {
      setServer(await gm<ServerStatus>('GET', 'status'));
      if (!catalog()) setCatalog(await gm<Catalog>('GET', 'catalog'));
      if (tab() === 'accounts' || tab() === 'give' || tab() === 'scenes') await loadAccounts();
    } catch { /* the server is starting or closing */ }
  }
  createEffect(on(version, () => setCatalog(undefined), { defer: true }));
  createEffect(on([tab, ready], () => void poll(), { defer: true }));
  onMount(() => {
    void poll();
    const t = window.setInterval(() => void poll(), 3000);
    let stop: (() => void) | undefined;
    void listen<Progress>('manager-progress', (e) => { setProgress(e.payload); if (e.payload.stage === 'done' || e.payload.stage === 'error') void refresh(); }).then((u) => (stop = u));
    onCleanup(() => { window.clearInterval(t); stop?.(); });
  });
  const state = () => { const s = status(); return !s ? '…' : s.capture ? tr('Capturando del oficial', 'Capturing from official') : s.running ? tr('Encendido', 'Running') : s.installed ? tr('Apagado', 'Stopped') : tr('Sin instalar', 'Not installed'); };

  return (
    <div class="shell">
      <aside class="side">
        <div class="brand"><img src="/logo.png" alt=""/><b>Meru GM Tools</b></div>
        <nav><For each={tabs()}>{([id, text, Icon]) => <button class="nav" aria-current={tab() === id ? 'page' : undefined} onClick={() => setTab(id)}><Icon size={18}/> {text}</button>}</For></nav>
        <img class="art" src="/meru.png" alt=""/>
      </aside>
      <div class="ribbon"/>
      <div class="body">
        <header class="bar">
          <div class="state"><i class={`dot ${status()?.capture ? 'warn' : status()?.running ? 'on' : ''}`}/><b>{state()}</b></div>
          <Show when={status()?.running}><span>{status()!.address}</span></Show>
          <Show when={server()}>{(s) => <><span>{duration(s().uptimeSeconds)}</span><span>{s().playing.length ? `${tr('Jugando', 'Playing')}: ${s().playing.join(', ')}` : tr('Nadie conectado', 'Nobody connected')}</span></>}</Show>
          <div class="bar-end">
            <Show when={status()?.gamePending}><button class="danger" disabled={busy()} onClick={() => act('manager_game_update')}><Download size={16}/> {tr('Actualizar el juego', 'Update the game')}</button></Show>
            <Show when={status()?.updateAvailable}><button class="danger" disabled={busy()} title={status()?.running ? tr('Reinicia el servidor', 'Restarts the server') : undefined} onClick={() => act('manager_update')}><Download size={16}/> {tr('Actualizar a', 'Update to')} {status()!.latestVersion}</button></Show>
            <Show when={status()?.running} fallback={<button class="primary" disabled={busy()} onClick={() => act('manager_start', { capture: false })}><Play size={16}/> {status()?.installed === false ? tr('Instalar e iniciar', 'Install and start') : tr('Iniciar servidor', 'Start server')}</button>}>
              <button class="primary" disabled={busy()} onClick={() => act('manager_play')}><Gamepad2 size={17}/> {tr('Abrir el juego', 'Open the game')}</button>
              <button disabled={busy()} onClick={() => act('manager_stop')}><Square size={14}/> {tr('Detener', 'Stop')}</button>
            </Show>
            <select class="lang" aria-label={tr('Idioma', 'Language')} value={language()} onChange={(e) => setLanguage(e.currentTarget.value as 'es' | 'en')}><option value="es">ES</option><option value="en">EN</option></select>
          </div>
        </header>
        <Show when={working()}>{(p) => <div class="task" role="status"><LoaderCircle size={16} class="spin"/> {said(p().message)}<i style={{ width: `${Math.min(100, p().pct)}%` }}/></div>}</Show>
        <Show when={failed()}>{(p) => <div class="task bad" role="alert">{said(p().message)}<button class="plain" aria-label={tr('Cerrar', 'Close')} onClick={() => setProgress(undefined)}><X size={16}/></button></div>}</Show>
        <main>
          <Switch>
            <Match when={tab() === 'server'}><ServerPanel status={status()} server={server()} act={act} go={setTab}/></Match>
            <Match when={tab() === 'android'}><AndroidPanel status={status()} act={act}/></Match>
            <Match when={tab() === 'log'}><LogPanel status={status()} server={server()} last={progress()?.message}/></Match>
            <Match when={!ready() || !catalog()}><p class="empty">{status()?.capture ? tr('En modo captura el juego usa el servidor oficial y esta sección no tiene datos. Detén la captura e inicia el servidor.', 'In capture mode the game uses the official server and this section has no data. Stop the capture and start the server.') : tr('Los datos están en el servidor, que está apagado.', 'The data is in the server, which is stopped.')}</p></Match>
            <Match when={tab() === 'accounts'}><Accounts accounts={accounts()} catalog={catalog()!} selected={selected()} select={setSelected} reload={async () => { await run(loadAccounts); }}/></Match>
            <Match when={tab() === 'give'}><GivePanel catalog={catalog()!} accounts={accounts()} selected={selected()} select={setSelected}/></Match>
            <Match when={tab() === 'codes'}><CodesPanel catalog={catalog()!}/></Match>
            <Match when={tab() === 'scenes'}><ScenesPanel server={server()} act={act} accounts={accounts()} selected={selected()} select={setSelected}/></Match>
          </Switch>
        </main>
      </div>
      <Show when={toast()}>{(m) => <div class={`toast ${m().error ? 'bad' : ''}`} role={m().error ? 'alert' : 'status'}>{m().error ? <X size={17}/> : <Check size={17}/>}{m().text}</div>}</Show>
    </div>
  );
}
