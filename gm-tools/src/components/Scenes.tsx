import { For, Show, createEffect, createSignal, on, onCleanup, onMount } from 'solid-js';
import { invoke } from '@tauri-apps/api/core';
import { Copy, LockOpen, Search } from 'lucide-solid';
import { gm, notify, num, run, tr, when, type AccountRow, type Episode, type OwnEpisode, type ServerStatus, type Status, type StoryRoute } from '../lib';

/** Episodes an account can open or unlock, and the ones nobody can open yet because their files are missing. */
export function ScenesPanel(props: { server?: ServerStatus; act: (command: string, args?: Record<string, unknown>) => void; accounts: AccountRow[]; selected?: number; select: (id: number) => void }) {
  const [missing, setMissing] = createSignal<Episode[]>([]);
  const [own, setOwn] = createSignal<OwnEpisode[]>([]);
  const [routes, setRoutes] = createSignal<StoryRoute[]>([]);
  const [view, setView] = createSignal<'ready' | 'missing' | 'routes'>('ready');
  const [kind, setKind] = createSignal<'all' | 'character' | 'memory'>('all');
  const [query, setQuery] = createSignal('');
  const [confirming, setConfirming] = createSignal(false);
  const [working, setWorking] = createSignal(false);
  const load = () => run(async () => {
    setMissing(await gm<Episode[]>('GET', 'episodes'));
    setOwn(props.selected ? await gm<OwnEpisode[]>('GET', `accounts/${props.selected}/episodes`) : []);
    setRoutes(props.selected ? await gm<StoryRoute[]>('GET', `accounts/${props.selected}/routes`) : []);
  });
  const work = async (action: () => Promise<unknown>) => { setWorking(true); await run(action); await load(); setWorking(false); };
  const unlock = (episode?: number) => work(() => gm('POST', `accounts/${props.selected}/episodes/unlock`, { episode: episode ?? null }));
  createEffect(on([() => props.server?.lockedEpisodes, () => props.selected], () => void load()));
  const list = (): (Episode | OwnEpisode)[] => (view() === 'ready' ? own() : missing());
  const count = (k: string) => list().filter((e) => k === 'all' || e.memory === (k === 'memory')).length;
  const match = (e: Episode | OwnEpisode) => (kind() === 'all' || e.memory === (kind() === 'memory')) && `${e.title} ${e.subtitle} ${e.id} ${'scenes' in e ? e.scenes.join(' ') : ''}`.toLowerCase().includes(query().toLowerCase());
  const ready = () => own().filter(match).sort((a, b) => Number(a.open) - Number(b.open));
  const closed = () => own().filter((e) => !e.open).length;
  const playing = () => props.accounts.find((a) => a.id === props.selected)?.online;
  return (
    <>
      <div class="head"><h2>{props.server ? `${num(props.server?.scenesReady ?? 0)} ${tr('de', 'of')} ${num(props.server?.scenes ?? 0)} ${tr('escenas disponibles', 'scenes available')}` : tr('Escenas', 'Scenes')}</h2>
        <Show when={props.accounts.length > 1}><select aria-label={tr('Cuenta', 'Account')} value={props.selected ?? ''} onChange={(e) => props.select(Number(e.currentTarget.value))}><option value="" disabled>{tr('Elige una cuenta', 'Choose an account')}</option><For each={props.accounts}>{(a) => <option value={a.id}>{a.username}</option>}</For></select></Show></div>
      <div class="tools">
        <div class="seg"><button aria-pressed={view() === 'ready'} onClick={() => setView('ready')}>{tr('Con archivo', 'With file')} {own().length}</button><button aria-pressed={view() === 'missing'} onClick={() => setView('missing')}>{tr('Falta el archivo', 'File missing')} {missing().length}</button><button aria-pressed={view() === 'routes'} onClick={() => setView('routes')}>{tr('Rutas de la historia', 'Story routes')}</button></div>
        <Show when={view() !== 'routes'}>
        <div class="seg"><For each={[['all', tr('Todos', 'All')], ['character', tr('De personaje', 'Character')], ['memory', tr('De recuerdo', 'Memory')]] as const}>{([k, text]) => <button aria-pressed={kind() === k} onClick={() => setKind(k)}>{text} {count(k)}</button>}</For></div>
        <label class="search"><Search size={16}/><input value={query()} placeholder={tr('Título o número', 'Title or number')} onInput={(e) => setQuery(e.currentTarget.value)}/></label></Show>
      </div>
      <Show when={view() !== 'routes' && props.server?.sceneLatest}>{(l) => <p class="note"><b>{tr('Últimos episodios añadidos', 'Latest episodes added')}</b> ({when(l().at)}): {l().episodes.join(', ')}. {tr('Se ven al volver a entrar al juego; los de personaje además piden afecto.', 'They show after entering the game again; character ones also need affection.')}</p>}</Show>
      <Show when={view() === 'routes'}>
        <Show when={props.selected} fallback={<p class="empty">{tr('Elige una cuenta para ver sus rutas.', 'Choose an account to see its routes.')}</p>}>
          <div class="head"><p>{tr('En la historia, dos de tres respuestas deciden la ruta del capítulo. Elegir una ruta aquí cambia esas respuestas; el avance se conserva.', 'In the story, two of three answers decide the route of the chapter. Choosing a route here changes those answers; progress is kept.')}</p></div>
          <Show when={playing()}><p class="note">{tr('La cuenta está jugando. Los cambios aparecen al abrir otro menú del juego.', 'The account is playing. Changes appear when you open another menu of the game.')}</p></Show>
          <table><thead><tr><th>{tr('Capítulo', 'Chapter')}</th><th>{tr('Ruta A', 'Route A')}</th><th>{tr('Ruta B', 'Route B')}</th></tr></thead>
            <tbody><For each={routes()}>{(r) => <tr><td>{r.chapter}</td><For each={['A', 'B'] as const}>{(k) => { const side = k === 'A' ? r.a : r.b; return <td><b>{side.student}</b><small>{side.title}</small>
              {r.route === k ? tr('Elegida', 'Chosen') : <button disabled={working()} onClick={() => void work(() => gm('POST', `accounts/${props.selected}/routes`, { factor: r.factor, route: k }))}>{tr('Elegir', 'Choose')}</button>}</td>; }}</For></tr>}</For></tbody></table>
          <Show when={!routes().length}><p class="empty">{tr('La cuenta todavía no ha entrado al juego.', 'The account has not entered the game yet.')}</p></Show></Show></Show>
      <Show when={view() !== 'routes'}><Show when={view() === 'ready'} fallback={<>
        <div class="head"><p>{tr('Bloqueados en el juego porque falta su archivo en', 'Locked in the game because their file is missing in')} <code>userdata\data\scenes</code>. <Show when={props.server?.sceneRepo}>{tr('Se buscan cada 15 minutos y al encender en', 'Looked for every 15 minutes and on start in')} github.com/{props.server?.sceneRepo}. {props.server?.sceneError ? `${tr('Último intento fallido', 'Last attempt failed')}: ${props.server.sceneError}` : props.server?.sceneChecked ? `${tr('Última revisión', 'Last check')}: ${when(props.server.sceneChecked)}` : ''}</Show></p>
          <Show when={confirming()} fallback={<span class="buttons"><button class="primary" disabled={working()} onClick={() => void work(() => gm('POST', 'scenes/update'))}>{working() ? tr('Buscando…', 'Searching…') : tr('Buscar escenas nuevas', 'Find new scenes')}</button><button onClick={() => setConfirming(true)}>{tr('Capturar del oficial', 'Capture from official')}</button></span>}>
            <span class="buttons"><button class="danger" onClick={() => { setConfirming(false); props.act('manager_start', { capture: true }); }}>{tr('Usar mi cuenta oficial', 'Use my official account')}</button><button onClick={() => setConfirming(false)}>{tr('Cancelar', 'Cancel')}</button></span></Show></div>
        <Show when={confirming()}><p class="note">{tr('El servidor se reinicia en modo captura y el juego entra a tu cuenta oficial: las gemas y objetos que gastes ahí son reales. Solo se obtienen las escenas que esa cuenta tenga desbloqueadas.', 'The server restarts in capture mode and the game enters your official account: gems and items spent there are real. Only scenes unlocked in that account are obtained.')}</p></Show>
        <table><thead><tr><th>{tr('Episodio', 'Episode')}</th><th>{tr('Título', 'Title')}</th><th>{tr('Archivos que faltan', 'Missing files')}</th></tr></thead>
          <tbody><For each={missing().filter(match)}>{(e) => <tr><td>{e.id}</td><td><b>{e.subtitle || e.title}</b><small>{e.title}</small></td><td>{e.scenes.map((x) => `${x}.bin`).join(', ')}</td></tr>}</For></tbody></table>
        <Show when={!missing().some(match)}><p class="empty">{tr('Ningún episodio.', 'No episodes.')}</p></Show></>}>
        <Show when={props.selected} fallback={<p class="empty">{tr('Elige una cuenta para ver sus episodios.', 'Choose an account to see its episodes.')}</p>}>
          <div class="head"><p>{own().length - closed()} {tr('desbloqueados', 'unlocked')}, {closed()} {tr('por desbloquear. Desbloquear da el personaje o recuerdo si falta y sube el afecto a lo que pide el episodio; nivel y rareza no cambian.', 'to unlock. Unlocking gives the character or memory if missing and raises affection to what the episode asks; level and rarity stay the same.')}</p>
            <button class="primary" disabled={working() || !closed()} onClick={() => void unlock()}><LockOpen size={15}/> {tr('Desbloquear todos', 'Unlock all')}</button></div>
          <Show when={playing()}><p class="note">{tr('La cuenta está jugando. Los cambios aparecen al abrir otro menú del juego.', 'The account is playing. Changes appear when you open another menu of the game.')}</p></Show>
          <table><thead><tr><th>{tr('Episodio', 'Episode')}</th><th>{tr('Título', 'Title')}</th><th>{tr('Requisito', 'Requirement')}</th><th/></tr></thead>
            <tbody><For each={ready()}>{(e) => <tr><td>{e.id}</td><td><b>{e.subtitle || e.title}</b><small>{e.title}</small></td>
              <td>{e.memory ? tr('Tener el recuerdo', 'Own the memory') : `${tr('Afecto', 'Affection')} ${e.needs}`}<Show when={!e.memory}><small>{e.affection == null ? tr('No tiene el personaje', 'Character not owned') : `${tr('Tiene', 'Has')} ${e.affection}`}</small></Show></td>
              <td>{e.open ? tr('Desbloqueado', 'Unlocked') : <button disabled={working()} onClick={() => void unlock(e.id)}>{tr('Desbloquear', 'Unlock')}</button>}</td></tr>}</For></tbody></table>
          <Show when={!ready().length}><p class="empty">{tr('Ningún episodio.', 'No episodes.')}</p></Show></Show></Show></Show>
    </>
  );
}

export function LogPanel(props: { status?: Status; server?: ServerStatus; last?: string }) {
  const [log, setLog] = createSignal('');
  const [view, setView] = createSignal<'log' | 'errors' | 'missing'>('log');
  const [follow, setFollow] = createSignal(true);
  let box: HTMLPreElement | undefined;
  const read = async () => { try { setLog(await invoke<string>('manager_log_tail', { lines: 400 })); if (follow() && box) box.scrollTop = box.scrollHeight; } catch { /* next time */ } };
  onMount(() => { void read(); const t = window.setInterval(() => void read(), 3000); onCleanup(() => window.clearInterval(t)); });
  const text = () => (view() === 'log' ? log().replace(/^(\d\d:\d\d:\d\d) (\w+): [\w.]+\[\d+\] (?:\[Meru Bootstrap\] )?/gm, (_, t, level) => `${t} ${level === 'info' ? '' : `[${level}] `}`) : (view() === 'errors' ? props.server?.errors : props.server?.missingRoutes)?.join('\n')) || '';
  const none = () => (view() !== 'log' && !props.server ? tr('Inicia el servidor para leerlo.', 'Start the server to read it.') : view() === 'errors' ? tr('Sin errores.', 'No errors.') : view() === 'missing' ? tr('El juego no pidió nada que el servidor no tenga.', 'The game asked for nothing the server lacks.') : tr('Sin actividad.', 'No activity.'));
  const copy = () => {
    const x = props.status;
    void navigator.clipboard.writeText([`GM Tools ${x?.appVersion}, server ${x?.serverVersion ?? '-'}`, `running=${x?.running} capture=${x?.capture} bepinex=${x?.bepinex} plugin=${x?.pluginReady}/${x?.pluginCurrent} game=${x?.gameDir ?? '-'}`,
      `last=${props.last ?? '-'}`, '', ...(props.server?.errors ?? []), '', log().split('\n').slice(-80).join('\n')].join('\n')).then(() => notify(tr('Diagnóstico copiado.', 'Diagnostics copied.')));
  };
  return (
    <div class="fill">
      <div class="tools">
        <div class="seg"><For each={[['log', tr('Actividad', 'Activity')], ['errors', tr('Errores', 'Errors')], ['missing', tr('Rutas que faltan', 'Missing routes')]] as const}>{([k, t]) => <button aria-pressed={view() === k} onClick={() => setView(k)}>{t}</button>}</For></div>
        <label class="check"><input type="checkbox" checked={follow()} onChange={(e) => setFollow(e.currentTarget.checked)}/>{tr('Seguir lo último', 'Follow latest')}</label>
        <button class="push" onClick={copy}><Copy size={15}/> {tr('Copiar diagnóstico', 'Copy diagnostics')}</button>
      </div>
      <pre ref={box}>{text() || none()}</pre>
    </div>
  );
}
