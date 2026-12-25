import { For, Show, createEffect, createSignal, on, onMount } from 'solid-js';
import { Gift, Plus, Trash2, X } from 'lucide-solid';
import { gm, notify, num, run, tr, when, type Account, type AccountRow, type Catalog, type Code, type Entry, type Kind } from '../lib';
import Picker from './Picker';

const kinds = (): [Kind, string][] => [['item', tr('Objeto', 'Item')], ['character', tr('Personaje', 'Character')], ['memory', tr('Recuerdo', 'Memory')], ['gems', tr('Gemas', 'Gems')], ['money', tr('Dinero', 'Money')]];
const listOf = (c: Catalog, k: Kind): Entry[] => (k === 'item' ? c.items : k === 'character' ? c.characters : k === 'memory' ? c.memories : []);
type Thing = { kind: Kind; id: number; quantity: number };

/** Kind + name + quantity, shared by deliveries and codes. */
function ThingForm(props: { catalog: Catalog; button: string; icon: 'gift' | 'plus'; submit: (t: Thing) => Promise<unknown> | void; owned?: (k: Kind, id: number) => string | undefined }) {
  const [kind, setKind] = createSignal<Kind>('item');
  const [entry, setEntry] = createSignal<Entry>();
  const [quantity, setQuantity] = createSignal('1');
  const [working, setWorking] = createSignal(false);
  createEffect(on(kind, () => { setEntry(undefined); setQuantity(kind() === 'gems' || kind() === 'money' ? '1000' : '1'); }, { defer: true }));
  const needs = () => listOf(props.catalog, kind()).length > 0;
  async function send(e: Event) {
    e.preventDefault();
    if (needs() && !entry()) return notify(tr('Elige qué entregar.', 'Choose what to give.'), true);
    setWorking(true);
    await props.submit({ kind: kind(), id: entry()?.id ?? 0, quantity: kind() === 'character' ? 1 : Number(quantity()) });
    setWorking(false);
  }
  return (
    <form onSubmit={(e) => void send(e)}>
      <div class="seg"><For each={kinds()}>{([k, text]) => <button type="button" aria-pressed={kind() === k} onClick={() => setKind(k)}>{text}</button>}</For></div>
      <div class="fields">
        <Show when={needs()}><div class="grow"><Picker entries={listOf(props.catalog, kind())} value={entry()} onPick={setEntry} placeholder={tr('Busca por nombre o ID', 'Search by name or ID')}/></div></Show>
        <Show when={kind() !== 'character'}><label class="field">{tr('Cantidad', 'Quantity')}<input type="number" min="1" max={kind() === 'memory' ? 50 : 99999999} required value={quantity()} onInput={(e) => setQuantity(e.currentTarget.value)}/></label></Show>
        <button class={props.icon === 'gift' ? 'primary' : ''} disabled={working()}>{props.icon === 'gift' ? <Gift size={14}/> : <Plus size={14}/>} {props.button}</button>
      </div>
      <Show when={props.owned?.(kind(), entry()?.id ?? 0)}>{(o) => <p>{o()}</p>}</Show>
    </form>
  );
}

export function GivePanel(props: { catalog: Catalog; accounts: AccountRow[]; selected?: number; select: (id?: number) => void }) {
  const account = () => props.accounts.find((a) => a.id === props.selected);
  const [done, setDone] = createSignal<string[][]>([]);
  const [detail, setDetail] = createSignal<Account>();
  const load = async () => { const id = props.selected; try { const d = id ? await gm<Account>('GET', `accounts/${id}`) : undefined; if (props.selected === id) setDetail(d); } catch { setDetail(undefined); } };
  createEffect(on(() => props.selected, () => { setDetail(undefined); void load(); }));
  function owned(k: Kind, id: number) {
    const d = detail();
    if (!d?.started) return undefined;
    if (k === 'money') return `${tr('Tiene', 'Has')} ${num(d.money)}`;
    if (k === 'gems') return `${tr('Tiene', 'Has')} ${num(d.gems)}`;
    if (!id) return undefined;
    if (k === 'item') return `${tr('Tiene', 'Has')} ${num(d.items.find((i) => i.id === id)?.stock ?? 0)}`;
    if (k === 'character') return d.characters.some((c) => c.masterId === id) ? tr('Ya tiene este personaje', 'Already has this character') : tr('No tiene este personaje', 'Does not have this character');
    return undefined;
  }
  async function give(t: Thing) {
    const a = account();
    if (!a) return notify(tr('Elige una cuenta.', 'Choose an account.'), true);
    if (await run(() => gm('POST', `accounts/${a.id}/give`, t))) {
      const name = listOf(props.catalog, t.kind).find((e) => e.id === t.id)?.name ?? kinds().find((k) => k[0] === t.kind)![1];
      setDone([[new Date().toLocaleTimeString(), a.username, name, num(t.quantity)], ...done()].slice(0, 30));
      await load();
    }
  }
  return (
    <>
      <h2>{tr('Entregar a una cuenta', 'Give to an account')}</h2>
      <label class="field wide">{tr('Cuenta', 'Account')}<select value={props.selected ?? ''} onChange={(e) => props.select(Number(e.currentTarget.value) || undefined)}><option value="">{tr('Elige una cuenta', 'Choose an account')}</option><For each={props.accounts}>{(a) => <option value={a.id} selected={a.id === props.selected}>{a.username}{a.online ? ` (${tr('jugando', 'playing')})` : ''}</option>}</For></select></label>
      <ThingForm catalog={props.catalog} button={tr('Entregar', 'Give')} icon="gift" submit={give} owned={owned}/>
      <Show when={account()?.online}><p class="note">{tr('La cuenta está jugando. Lo entregado aparece al abrir otro menú del juego.', 'The account is playing. What you give appears when you open another menu of the game.')}</p></Show>
      <Show when={done().length}><table><thead><tr><th>{tr('Hora', 'Time')}</th><th>{tr('Cuenta', 'Account')}</th><th>{tr('Entregado', 'Given')}</th><th>{tr('Cantidad', 'Quantity')}</th></tr></thead><tbody><For each={done()}>{(r) => <tr><For each={r}>{(x) => <td>{x}</td>}</For></tr>}</For></tbody></table></Show>
    </>
  );
}

export function CodesPanel(props: { catalog: Catalog }) {
  const [codes, setCodes] = createSignal<Code[]>([]);
  const [code, setCode] = createSignal('');
  const [endDate, setEndDate] = createSignal('');
  const [things, setThings] = createSignal<Thing[]>([]);
  const load = () => run(async () => { setCodes(await gm<Code[]>('GET', 'codes')); });
  onMount(() => void load());
  const text = (t: Thing) => `${listOf(props.catalog, t.kind).find((e) => e.id === t.id)?.name ?? kinds().find((k) => k[0] === t.kind)?.[1] ?? t.kind} × ${num(t.quantity)}`;
  async function save() {
    if (await run(() => gm('POST', 'codes', { code: code(), things: things(), endDate: endDate() ? `${endDate()}T23:59:59` : null }))) { setCode(''); setEndDate(''); setThings([]); await load(); }
  }
  return (
    <>
      <h2>{tr('Crear código', 'Create code')}</h2>
      <div class="fields">
        <label class="field">{tr('Código (4 a 24 letras o números)', 'Code (4 to 24 letters or numbers)')}<input class="uppercase" value={code()} maxlength="24" onInput={(e) => setCode(e.currentTarget.value)}/></label>
        <label class="field">{tr('Vence (vacío: no vence)', 'Expires (empty: never)')}<input type="date" value={endDate()} onInput={(e) => setEndDate(e.currentTarget.value)}/></label>
      </div>
      <ThingForm catalog={props.catalog} button={tr('Añadir premio', 'Add reward')} icon="plus" submit={(t) => { setThings([...things(), t]); }}/>
      <Show when={things().length}><div class="chips"><For each={things()}>{(t, i) => <span>{text(t)}<button type="button" class="plain" aria-label={`${tr('Quitar', 'Remove')} ${text(t)}`} onClick={() => setThings(things().filter((_, n) => n !== i()))}><X size={15}/></button></span>}</For></div></Show>
      <button class="primary" disabled={code().trim().length < 4 || !things().length} onClick={() => void save()}>{tr('Guardar código', 'Save code')}</button>
      <h2 class="next">{tr('Códigos del servidor', 'Server codes')}</h2>
      <p>{tr('Un uso por cuenta.', 'One use per account.')}</p>
      <table><thead><tr><th>{tr('Código', 'Code')}</th><th>{tr('Premios', 'Rewards')}</th><th>{tr('Vence', 'Expires')}</th><th/></tr></thead>
        <tbody><For each={codes()}>{(c) => <tr><td><b>{c.code}</b></td><td>{c.things.map(text).join(', ')}</td><td>{c.endDate ? when(c.endDate, false) : tr('No vence', 'Never')}</td>
          <td><button aria-label={`${tr('Borrar', 'Delete')} ${c.code}`} onClick={() => void run(() => gm('POST', `codes/${c.code}/delete`)).then(load)}><Trash2 size={15}/> {tr('Borrar', 'Delete')}</button></td></tr>}</For></tbody></table>
      <Show when={!codes().length}><p class="empty">{tr('No hay códigos.', 'No codes.')}</p></Show>
    </>
  );
}
