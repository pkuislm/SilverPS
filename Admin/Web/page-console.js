import { el, api, toast, form, input, select, checkbox, stripAnsi } from './core.js';

const MAX_ROWS = 1000;
let entries = [], after = 0, view, level, source, search, paused, sources, commands = [];

function matches(e) {
  if (level.value && String(e.level ?? '').toUpperCase() !== level.value) return false;
  if (source.value && e.source !== source.value) return false;
  const q = search.value.trim().toLowerCase();
  if (!q) return true;
  return stripAnsi(e.message).toLowerCase().includes(q) || String(e.source ?? '').toLowerCase().includes(q);
}

function rebuild() {
  view.replaceChildren();
  AdminLogs.append(view, entries.filter(matches));
  view.scrollTop = view.scrollHeight;
}

function syncSources(fresh) {
  let changed = false;
  for (const e of fresh) {
    const s = String(e.source ?? '');
    if (s && !sources.has(s)) { sources.add(s); changed = true; }
  }
  if (!changed) return;
  const value = source.value;
  source.replaceChildren(new Option('全部来源', ''), ...[...sources].sort().map(s => new Option(s, s)));
  source.value = value;
}

async function refresh() {
  if (paused.box.checked) return;
  const fresh = await api(`logs?after=${after}&limit=${MAX_ROWS}`);
  if (!Array.isArray(fresh) || !fresh.length) return;
  const lastId = fresh.at(-1)?.id;
  if (typeof lastId === 'number' && lastId > after) after = lastId;
  entries = entries.concat(fresh).slice(-MAX_ROWS);
  syncSources(fresh);
  AdminLogs.append(view, fresh.filter(matches));
}

function download() {
  const text = entries.filter(matches)
    .map(e => `[${new Date(e.time).toISOString()}] ${e.level} ${e.source}: ${stripAnsi(e.message)}`)
    .join('\n');
  const url = URL.createObjectURL(new Blob([text], { type: 'text/plain;charset=utf-8' }));
  const a = el('a', { href: url, download: `sp-server-${Date.now()}.log` });
  a.click();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}

export default {
  id: 'console', title: '日志与命令', icon: '›_', interval: 2000, refresh,
  mount(root) {
    entries = []; after = 0; sources = new Set(); commands = [];
    view = el('pre', { id: 'logs', 'aria-label': '服务器日志' });
    level = select([['', '全部级别'], ['INFO', 'INFO'], ['WARN', 'WARN'], ['ERROR', 'ERROR'], ['DEBUG', 'DEBUG']]);
    source = select([['', '全部来源']]);
    search = input({ type: 'search', placeholder: '筛选来源或关键字' });
    paused = checkbox('暂停滚动');

    for (const c of [level, source]) c.addEventListener('change', rebuild);
    let debounce = 0;
    search.addEventListener('input', () => { clearTimeout(debounce); debounce = setTimeout(rebuild, 180); });

    const line = input({ placeholder: '输入 GM 命令，例如 help、status、give ...', required: true, list: 'command-list' });
    const hint = el('small', { class: 'muted' });
    const datalist = el('datalist', { id: 'command-list' });
    const outputPre = el('pre', { class: 'command-output code-block', hidden: true });

    line.addEventListener('input', () => {
      const cmdName = line.value.trim().split(/\s+/)[0]?.toLowerCase();
      const c = commands.find(x => String(x.name ?? '').toLowerCase() === cmdName);
      hint.textContent = c ? `${c.usage || c.name} — ${c.description || ''}` : '';
    });

    root.append(el('section', null,
      el('div', { class: 'toolbar' },
        level, source, search, paused.label,
        el('button', { type: 'button', onclick: download }, '下载 .log'),
        el('button', { type: 'button', onclick: () => { entries = []; view.replaceChildren(); } }, '清空视图')),
      view,
      el('hr', { class: 'divider' }),
      form(async () => {
        const cmd = line.value.trim();
        if (!cmd) return;
        const r = await api('command', { command: cmd });
        toast(r?.message || '命令已执行');
        if (r?.output) {
          outputPre.textContent = stripAnsi(r.output);
          outputPre.hidden = false;
        } else {
          outputPre.hidden = true;
        }
        line.value = '';
        hint.textContent = '';
        await refresh();
      },
        el('div', { class: 'inline' }, line, el('button', { class: 'primary' }, '执行命令')),
        hint, datalist, outputPre)));

    api('commands').then(list => {
      commands = Array.isArray(list) ? list : [];
      datalist.replaceChildren(...commands.map(c => el('option', { value: (c.name || '') + ' ' }, `${c.usage || c.name} — ${c.description || ''}`)));
    }).catch(() => { });

    refresh().catch(e => toast(e.message, true));
  }
};
