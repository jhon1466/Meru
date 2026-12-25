import { For, Show, createEffect, createMemo, createSignal, on, type JSX } from 'solid-js';
import { Gift, RotateCcw, Search, Sparkles } from 'lucide-solid';
import { gm, num, run, tr, when, type Account, type AccountRow, type Catalog, type Character } from '../lib';

const Field = (p: { label: string; children: JSX.Element }) => <label class="field">{p.label}{p.children}</label>;

export default function Accounts(props: { accounts: AccountRow[]; catalog: Catalog; selected?: number; select: (id?: number) => void; reload: () => Promise<void> }) {
  const [detail, setDetail] = createSignal<Account>();
  const [working, setWorking] = createSignal(false);
  const [view, setView] = createSignal<'profile' | 'characters' | 'items' | 'access'>('profile');
  const [query, setQuery] = createSignal('');
  const [editing, setEditing] = createSignal<Character>();
  const [form, setForm] = createSignal({ name: '', rank: '', vip: '', money: '', gems: '' });
  const [edit, setEdit] = createSignal({ level: '', rarity: '', affection: '' });
  const [password, setPassword] = createSignal('');
  const [deleteName, setDeleteName] = createSignal('');
  const names = createMemo(() => new Map(props.catalog.characters.map((c) => [c.id, c])));
  const itemNames = createMemo(() => new Map(props.catalog.items.map((c) => [c.id, c])));

  async function load(id: number) {
    const d = await gm<Account>('GET', `accounts/${id}`);
    if (props.selected !== id) return;
    setDetail(d);
    if (d.started) setForm({ name: d.name, rank: String(d.rank), vip: String(d.vip), money: String(d.money), gems: String(d.gems) });
  }
  createEffect(on(() => props.selected, (id) => { setDetail(undefined); setEditing(undefined); setDeleteName(''); setPassword(''); if (id) void run(() => load(id)); }));

  async function change(path: string, body?: unknown) {
    const id = props.selected!;
    setWorking(true);
    const ok = await run(() => gm('POST', `accounts/${id}/${path}`, body));
    if (ok) { try { await load(id); } catch { /* deleted */ } }
    setWorking(false);
    return ok;
  }
  const saveProfile = () => { const f = form(); void change('profile', { name: f.name, rank: Number(f.rank), vip: Number(f.vip), money: Number(f.money), gems: Number(f.gems) }); };
  const open = (c: Character) => { setEditing(c); setEdit({ level: String(c.level), rarity: String(c.rarity), affection: String(c.affection) }); };
  const saveCharacter = async () => { const c = editing()!; const e = edit(); if (await change(`characters/${c.id}`, { level: c.linked ? null : Number(e.level), rarity: Number(e.rarity), affection: Number(e.affection) })) setEditing(undefined); };
  const maxLevel = () => props.catalog.limits.find((l) => l.rarity === Number(edit().rarity))?.maxLevel ?? 200;
  const match = (text: string) => text.toLowerCase().includes(query().toLowerCase());
  const label = (c: Character) => { const e = names().get(c.masterId); return { name: e?.name ?? `#${c.masterId}`, group: e?.group ?? '' }; };
  const characters = () => (detail()?.characters ?? []).filter((c) => match(`${label(c).name} ${label(c).group} ${c.masterId}`)).sort((a, b) => b.power - a.power);
  const items = () => (detail()?.items ?? []).filter((i) => match(`${itemNames().get(i.id)?.name ?? ''} ${i.id}`));

  const tabs = () => [['profile', tr('Perfil', 'Profile'), 0], ['characters', tr('Personajes', 'Characters'), detail()?.characters.length], ['items', tr('Objetos', 'Items'), detail()?.items.length], ['access', tr('Acceso', 'Access'), 0]] as const;
  const row = () => props.accounts.find((a) => a.id === props.selected);

  return (
    <div class="split">
      <div class="list">
        <For each={props.accounts} fallback={<p class="empty">{tr('No hay cuentas. Se crean en la pantalla de inicio de sesión del juego.', 'No accounts. They are created on the login screen of the game.')}</p>}>{(a) =>
          <button aria-pressed={props.selected === a.id} onClick={() => props.select(a.id)}><b>{a.username}</b><small>{a.online ? tr('Jugando', 'Playing') : `${tr('Última entrada', 'Last login')}: ${when(a.lastLoginAt)}`}</small></button>}</For>
      </div>
      <Show when={detail()} fallback={<p class="empty">{props.selected ? '…' : tr('Elige una cuenta de la lista.', 'Choose an account from the list.')}</p>}>{(d) =>
        <div>
          <div class="head"><h2>{d().username}</h2>
            <span class="buttons">
              <button disabled={working()} title={tr('Todos los personajes, objetos, recuerdos, fondos, música, gemas y dinero', 'Every character, item, memory, background, song, gems and money')} onClick={() => void change('give-all')}><Gift size={15}/> {tr('Dar todo', 'Give everything')}</button>
              <button disabled={working() || !d().started} title={tr('Rareza, nivel y afecto máximos en todos sus personajes', 'Highest rarity, level and affection for every character')} onClick={() => void change('characters/max')}><Sparkles size={15}/> {tr('Subir personajes al máximo', 'Max all characters')}</button>
              <button disabled={working() || !d().started} title={tr('Misiones diarias, compras e intentos del día', 'Daily missions, purchases and tries')} onClick={() => void change('reset-day')}><RotateCcw size={15}/> {tr('Reiniciar límites del día', 'Reset daily limits')}</button></span></div>
          <Show when={d().online}><p class="note">{tr('La cuenta está jugando. Los cambios aparecen al abrir otro menú del juego.', 'The account is playing. Changes appear when you open another menu of the game.')}</p></Show>
          <Show when={!d().started}><p class="note">{tr('La cuenta existe, pero no ha entrado al juego y no tiene partida.', 'The account exists but has never entered the game and has no save.')}</p></Show>
          <div class="tools"><div class="seg"><For each={tabs()}>{([k, text, n]) => <button aria-pressed={view() === k} disabled={!d().started && k !== 'access'} onClick={() => setView(k)}>{text} {n ? num(n) : ''}</button>}</For></div>
            <Show when={view() === 'characters' || view() === 'items'}><label class="search"><Search size={16}/><input value={query()} placeholder={tr('Nombre o ID', 'Name or ID')} onInput={(e) => setQuery(e.currentTarget.value)}/></label></Show></div>

          <Show when={view() === 'profile' && d().started}>
            <dl class="figures">
              <For each={[[tr('Código de jugador', 'Player code'), d().code], [tr('Poder total', 'Total power'), num(d().power)], [tr('Recuerdos', 'Memories'), num(d().memories)], [tr('Episodios leídos', 'Episodes read'), num(d().episodesRead)], [tr('Cuenta creada', 'Account created'), row() ? when(row()!.createdAt, false) : ''], [tr('Última entrada', 'Last login'), row() ? when(row()!.lastLoginAt) : '']]}>{([a, b]) => <div><dt>{a}</dt><dd>{b}</dd></div>}</For></dl>
            <form class="fields" onSubmit={(e) => { e.preventDefault(); saveProfile(); }}>
              <For each={[['name', tr('Nombre en el juego', 'In-game name')], ['rank', `${tr('Rango', 'Rank')} (1–${props.catalog.maxRank})`], ['vip', `VIP (0–${props.catalog.maxVip})`], ['money', tr('Dinero', 'Money')], ['gems', tr('Gemas', 'Gems')]] as const}>{([key, text]) =>
                <Field label={text}><input type={key === 'name' ? 'text' : 'number'} min="0" required value={form()[key]} onInput={(e) => setForm({ ...form(), [key]: e.currentTarget.value })}/></Field>}</For>
              <button class="primary" disabled={working()}>{tr('Guardar perfil', 'Save profile')}</button>
            </form>
          </Show>

          <Show when={view() === 'characters' && d().started}>
            <table class="pick"><thead><tr><th>{tr('Personaje', 'Character')}</th><th>ID</th><th>{tr('Nivel', 'Level')}</th><th>{tr('Rareza', 'Rarity')}</th><th>{tr('Afecto', 'Affection')}</th><th>{tr('Poder', 'Power')}</th><th/></tr></thead>
              <tbody><For each={characters()}>{(c) => <>
                <tr class={editing()?.id === c.id ? 'open' : ''}><td><b>{label(c).name}</b><small>{label(c).group}</small></td><td>{c.masterId}</td><td>{c.level}</td><td>{c.rarity}</td><td>{c.affection}</td><td>{num(c.power)}</td>
                  <td><button onClick={() => (editing()?.id === c.id ? setEditing(undefined) : open(c))}>{editing()?.id === c.id ? tr('Cerrar', 'Close') : tr('Editar', 'Edit')}</button></td></tr>
                <Show when={editing()?.id === c.id}><tr class="open"><td colspan="7"><form class="fields" onSubmit={(e) => { e.preventDefault(); void saveCharacter(); }}>
                  <Field label={`${tr('Nivel', 'Level')} (1–${maxLevel()})`}><input type="number" min="1" disabled={c.linked} value={edit().level} onInput={(e) => setEdit({ ...edit(), level: e.currentTarget.value })}/></Field>
                  <Field label={`${tr('Rareza', 'Rarity')} (1–${c.maxRarity})`}><input type="number" min="1" value={edit().rarity} onInput={(e) => setEdit({ ...edit(), rarity: e.currentTarget.value })}/></Field>
                  <Field label={`${tr('Afecto', 'Affection')} (1–${props.catalog.maxAffection})`}><input type="number" min="1" value={edit().affection} onInput={(e) => setEdit({ ...edit(), affection: e.currentTarget.value })}/></Field>
                  <button class="primary" disabled={working()}>{tr('Guardar personaje', 'Save character')}</button>
                  <Show when={c.linked}><small>{tr('Está en Level Link: su nivel lo fija el enlace.', 'In Level Link: the link sets its level.')}</small></Show>
                </form></td></tr></Show></>}</For></tbody></table>
            <Show when={!characters().length}><p class="empty">{tr('Sin resultados.', 'No results.')}</p></Show>
          </Show>

          <Show when={view() === 'items' && d().started}>
            <table><thead><tr><th>{tr('Objeto', 'Item')}</th><th>ID</th><th>{tr('Cantidad', 'Quantity')}</th></tr></thead>
              <tbody><For each={items()}>{(i) => <tr><td><b>{itemNames().get(i.id)?.name ?? `#${i.id}`}</b><small>{itemNames().get(i.id)?.group}</small></td><td>{i.id}</td><td>{num(i.stock)}</td></tr>}</For></tbody></table>
            <Show when={!items().length}><p class="empty">{tr('Sin resultados.', 'No results.')}</p></Show>
          </Show>

          <Show when={view() === 'access'}>
            <form class="fields" onSubmit={async (e) => { e.preventDefault(); if (await change('password', { password: password() })) setPassword(''); }}>
              <Field label={tr('Contraseña nueva (mínimo 6 caracteres)', 'New password (at least 6 characters)')}><input type="password" autocomplete="new-password" minlength="6" required value={password()} onInput={(e) => setPassword(e.currentTarget.value)}/></Field>
              <button disabled={working()}>{tr('Cambiar contraseña', 'Change password')}</button>
            </form>
            <form class="fields" onSubmit={async (e) => { e.preventDefault(); const id = d().id; if (await run(() => gm('POST', `accounts/${id}/delete`, { username: deleteName() }))) { props.select(undefined); await props.reload(); } }}>
              <Field label={`${tr('Borrar la cuenta y su partida: escribe', 'Delete the account and its save: type')} ${d().username}`}><input value={deleteName()} onInput={(e) => setDeleteName(e.currentTarget.value)}/></Field>
              <button class="danger" disabled={working() || deleteName() !== d().username}>{tr('Borrar cuenta', 'Delete account')}</button>
            </form>
          </Show>
        </div>}</Show>
    </div>
  );
}
