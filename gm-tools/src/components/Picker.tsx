import { For, Show, createMemo, createSignal } from 'solid-js';
import { Search } from 'lucide-solid';
import { tr, type Entry } from '../lib';

const plain = (s: string) => s.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();

/** Searchable list of the game's own names. */
export default function Picker(props: { entries: Entry[]; value?: Entry; onPick: (e: Entry) => void; placeholder: string }) {
  const [query, setQuery] = createSignal('');
  const [open, setOpen] = createSignal(false);
  const found = createMemo(() => {
    const words = plain(query()).split(/\s+/).filter(Boolean);
    return props.entries.filter((e) => { const text = plain(`${e.id} ${e.name} ${e.group}`); return words.every((w) => text.includes(w)); });
  });
  const pick = (e: Entry) => { props.onPick(e); setQuery(''); setOpen(false); };
  return (
    <div class={"picker"} onFocusOut={(e) => { if (!e.currentTarget.contains(e.relatedTarget as Node)) setOpen(false); }}>
      <div class="search">
        <Search size={15}/>
        <input value={open() ? query() : props.value ? props.value.name : ''} placeholder={props.value?.name ?? props.placeholder} aria-label={props.placeholder}
          onFocus={() => setOpen(true)} onInput={(e) => { setQuery(e.currentTarget.value); setOpen(true); }}
          onKeyDown={(e) => { if (e.key === 'Enter' && found()[0]) { e.preventDefault(); pick(found()[0]); e.currentTarget.blur(); } if (e.key === 'Escape') setOpen(false); }}/>
      </div>
      <Show when={open()}>
        <div class="options" tabIndex={-1}>
          <small>{found().length} {tr('resultados', 'results')}{found().length > 80 ? tr(', se muestran 80', ', showing 80') : ''}</small>
          <For each={found().slice(0, 80)} fallback={<div class="empty">{tr('Nada con ese nombre.', 'Nothing with that name.')}</div>}>{(e) =>
            <button type="button" aria-pressed={props.value?.id === e.id} onClick={() => pick(e)}>
              <span><b>{e.name}</b><small>{e.group}</small></span><i>{e.id}</i>
            </button>}</For>
        </div>
      </Show>
    </div>
  );
}
