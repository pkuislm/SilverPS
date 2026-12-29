// Shared helpers for every admin page. Everything that reaches the DOM goes through
// textContent; no page ever builds HTML from server data.
export const $ = id => document.getElementById(id);

export function el(tag, props, ...children) {
  const e = document.createElement(tag);
  if (typeof props === 'string') e.textContent = props;
  else if (props) for (const [k, v] of Object.entries(props)) {
    if (v === undefined || v === null) continue;
    if (k === 'class') e.className = v;
    else if (k === 'text') e.textContent = v;
    else if (k.startsWith('on')) e.addEventListener(k.slice(2), v);
    else if (k in e && typeof v !== 'string') e[k] = v;
    else e.setAttribute(k, v);
  }
  for (const c of children.flat(Infinity)) {
    if (c !== undefined && c !== null && c !== false) e.append(c instanceof Node ? c : String(c));
  }
  return e;
}

let toastTimer = 0;
export function toast(text, error = false) {
  const t = $('toast');
  t.textContent = String(text ?? '');
  t.classList.toggle('error', error);
  t.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => t.hidden = true, error ? 9000 : 5000);
}

export async function api(path, body, method) {
  const httpMethod = method ?? (body === undefined ? 'GET' : 'POST');
  const hasBody = body !== undefined && httpMethod !== 'GET';
  const r = await fetch('/api/' + path, {
    method: httpMethod,
    headers: {
      'X-Admin-Request': '1',
      ...(hasBody ? { 'Content-Type': 'application/json' } : {})
    },
    body: hasBody ? JSON.stringify(body) : undefined
  });
  const text = await r.text();
  if (!text.trim()) {
    if (r.ok) return null;
    throw Error('服务器返回空响应 (' + r.status + ')，请确认服务端已启动');
  }
  let data;
  try { data = JSON.parse(text); } catch { throw Error('服务器响应不是 JSON (' + r.status + ')'); }
  if (!r.ok) throw Error(data?.error || data?.message || '请求失败 (' + r.status + ')');
  return data;
}

// Runs a user action: disables the triggering button for its duration and reports errors.
export async function action(fn, source) {
  const btn = source instanceof HTMLElement ? source : null;
  if (btn?.disabled) return;
  if (btn) btn.disabled = true;
  try { return await fn(); }
  catch (e) { toast(e.message, true); }
  finally { if (btn) btn.disabled = false; }
}

export function button(text, fn, cls) {
  const b = el('button', { type: 'button', class: cls }, text);
  b.addEventListener('click', () => action(fn, b));
  return b;
}

export function table(heads, rows, empty = '暂无数据') {
  if (!rows.length) return el('div', { class: 'empty' }, empty);
  const wrap = el('div', { class: 'table-wrap' });
  const t = el('table');
  t.append(el('thead', null, el('tr', null, heads.map(h => el('th', null, h)))));
  const body = el('tbody');
  for (const row of rows) {
    const cells = Array.isArray(row) ? row : row.cells;
    const tr = el('tr', Array.isArray(row) ? null : { class: row.class, onclick: row.onclick });
    for (const cell of cells) {
      if (cell && typeof cell === 'object' && !(cell instanceof Node) && 'value' in cell) {
        tr.append(el('td', { class: cell.class, title: cell.title }, cell.value instanceof Node ? cell.value : (cell.value ?? '—')));
      } else {
        tr.append(el('td', null, cell instanceof Node ? cell : (cell ?? '—')));
      }
    }
    body.append(tr);
  }
  t.append(body);
  wrap.append(t);
  return wrap;
}

export function form(onsubmit, ...children) {
  const f = el('form', null, ...children);
  f.addEventListener('submit', e => {
    e.preventDefault();
    action(() => onsubmit(f), f.querySelector('button:not([type=button])'));
  });
  return f;
}

export const field = (label, ctrl, hint) => el('label', { class: 'field' }, el('span', null, label), ctrl, hint ? el('small', null, hint) : null);
export const input = props => el('input', { autocomplete: 'off', ...props });

export function select(options, value) {
  const s = el('select');
  for (const [v, label] of options) s.add(new Option(label, v));
  if (value !== undefined) s.value = String(value);
  return s;
}

export const checkbox = (label, checked) => {
  const box = el('input', { type: 'checkbox' });
  box.checked = !!checked;
  return { box, label: el('label', { class: 'check' }, box, el('span', null, label)) };
};

export const badge = (text, kind = '') => el('span', { class: 'pill ' + kind }, text);

export const fmtTime = t => {
  if (!t) return '—';
  const d = new Date(t);
  return Number.isNaN(d.getTime()) ? String(t) : d.toLocaleString();
};

export function fmtDuration(seconds) {
  seconds = Math.max(0, Math.floor(Number(seconds) || 0));
  const d = Math.floor(seconds / 86400), h = Math.floor(seconds % 86400 / 3600), m = Math.floor(seconds % 3600 / 60);
  return d ? `${d} 天 ${h} 小时` : h ? `${h} 小时 ${m} 分` : m ? `${m} 分 ${seconds % 60} 秒` : `${seconds} 秒`;
}

export const fmtBytes = b => {
  b = Number(b) || 0;
  if (b >= 1 << 30) return (b / (1 << 30)).toFixed(2) + ' GiB';
  if (b >= 1 << 20) return (b / (1 << 20)).toFixed(1) + ' MiB';
  if (b >= 1 << 10) return (b / (1 << 10)).toFixed(1) + ' KiB';
  return b + ' B';
};

export const PERMANENT_BAN = 253402300800;
export function banText(end) {
  if (!end) return null;
  const num = Number(end);
  if (!num || Number.isNaN(num)) return null;
  const ms = num > 1e12 ? num : num * 1000;
  const sec = num > 1e12 ? num / 1000 : num;
  if (ms <= Date.now()) return null;
  return sec >= PERMANENT_BAN ? '永久' : new Date(ms).toLocaleString();
}

export const genderText = g => g === 1 ? '男' : g === 2 ? '女' : '未设置';
export const rarityClass = r => {
  const n = Number(r);
  return Number.isInteger(n) && n >= 0 && n <= 6 ? 'r' + n : '';
};

export const stripAnsi = text => window.AdminLogs
  ? window.AdminLogs.strip(text)
  : String(text ?? '').replace(/\x1b\[[0-?]*[ -/]*[@-~]/g, '');

export async function copyText(text, label = '已复制到剪贴板') {
  const value = String(text ?? '');
  try {
    await navigator.clipboard.writeText(value);
    toast(label + '：' + (value.length > 60 ? value.slice(0, 60) + '…' : value));
  } catch {
    toast('复制失败，请手动选中复制', true);
  }
}

export function tabs(items, initialId) {
  const bar = el('div', { class: 'tab-bar', role: 'tablist' });
  const body = el('div', { class: 'tab-body' });
  let currentId = initialId ?? items[0]?.id;

  const buttons = new Map();
  function activate(id) {
    const item = items.find(x => x.id === id) ?? items[0];
    if (!item) return;
    currentId = item.id;
    for (const [k, btn] of buttons) {
      const active = k === item.id;
      btn.classList.toggle('active', active);
      btn.setAttribute('aria-selected', String(active));
    }
    const content = typeof item.render === 'function' ? item.render() : item.content;
    body.replaceChildren(content);
  }

  for (const item of items) {
    const b = el('button', {
      type: 'button',
      role: 'tab',
      onclick: () => activate(item.id)
    }, item.label);
    buttons.set(item.id, b);
    bar.append(b);
  }

  activate(currentId);
  return { root: el('div', { class: 'tabs' }, bar, body), activate, get active() { return currentId; } };
}

// Side drawer shared across pages.
export const drawer = {
  open(title, content, opts = {}) {
    $('drawer-title').textContent = title;
    $('drawer-panel').classList.toggle('wide', !!opts.wide);
    $('drawer-body').replaceChildren(content);
    $('drawer').hidden = false;
  },
  close() {
    $('drawer').hidden = true;
    $('drawer-panel').classList.remove('wide');
    $('drawer-body').replaceChildren();
  },
  get isOpen() { return !$('drawer').hidden; }
};

const maskNames = await api('text-masks').catch(() => ({}));
const maskToken = /<TextMask MaskID="(\d+)">/g;
const maskName = id => maskNames[id] || '？？？';

export function revealedText(text) {
  return text.replace(maskToken, (_, id) => maskName(id));
}

// Only mask the tagged part, keeping surrounding text and its original styling.
export function maskedText(text) {
  if (!text.includes('<TextMask')) return text;
  const result = document.createDocumentFragment();
  let offset = 0;
  for (const match of text.matchAll(maskToken)) {
    result.append(text.slice(offset, match.index),
      el('span', { class: 'text-mask', tabIndex: 0 }, maskName(match[1])));
    offset = match.index + match[0].length;
  }
  result.append(text.slice(offset));
  return result;
}

// Only interpret game style markers. The enclosed text stays a text node.
export function itemDescription(text) {
  const desc = el('span', { class: 'item-desc' });
  let offset = 0;
  for (const match of text.matchAll(/<(S_\w+|Highlight)>(.*?)<\/>/gs)) {
    const [token, style, value] = match;
    desc.append(maskedText(text.slice(offset, match.index)), el('span', { 'data-style': style }, maskedText(value)));
    offset = match.index + token.length;
  }
  desc.append(maskedText(text.slice(offset)));
  return desc;
}

// Silver Palace Chinese item & currency catalog picker backed by GET /api/items?q=...
// Returns [{ id, name, desc, rarity, holdLimit, itemType, useType }]
export function itemEditor() {
  const list = el('div', { class: 'item-rows' });
  const search = input({ type: 'search', placeholder: '搜索物品名称或 ID，例如 钻石、金币、1001' });
  const results = el('div', { class: 'item-results', role: 'listbox', hidden: true });
  let active = -1, seq = 0, timer = 0;

  const highlight = i => {
    const items = [...results.children];
    active = Math.max(-1, Math.min(i, items.length - 1));
    items.forEach((b, n) => b.classList.toggle('active', n === active));
    items[active]?.scrollIntoView({ block: 'nearest' });
  };

  async function runSearch() {
    const mine = ++seq;
    const q = search.value.trim();
    if (!q) { results.hidden = true; return; }
    const found = await api('items?q=' + encodeURIComponent(q) + '&limit=30');
    if (mine !== seq) return;
    const rows = Array.isArray(found) ? found : [];
    results.replaceChildren(...(rows.length ? rows.map(item => el('button', {
      type: 'button', class: 'item-result', role: 'option',
      onmousedown: e => e.preventDefault(),
      onclick: () => { addRow(item); search.value = ''; results.hidden = true; search.focus(); }
    },
      el('div', { class: 'item-result-main' },
        el('span', { class: 'item-name ' + rarityClass(item.rarity) }, maskedText(item.name || '（无名称）')),
        item.desc ? itemDescription(item.desc) : null),
      el('span', { class: 'item-meta' },
        `#${item.id}` + (item.itemType !== undefined ? ` · T${item.itemType}` : '') + (item.holdLimit ? ` · 上限${item.holdLimit}` : ''))))
      : [el('div', { class: 'empty' }, '没有匹配的物品')]));
    results.hidden = false;
    highlight(rows.length ? 0 : -1);
  }

  const schedule = () => {
    clearTimeout(timer);
    timer = setTimeout(() => runSearch().catch(e => toast(e.message, true)), 180);
  };
  search.addEventListener('input', schedule);
  search.addEventListener('focus', () => { if (search.value.trim()) schedule(); });
  search.addEventListener('blur', () => setTimeout(() => results.hidden = true, 150));
  search.addEventListener('keydown', e => {
    if (results.hidden) return;
    if (e.key === 'ArrowDown') { e.preventDefault(); highlight(active + 1); }
    else if (e.key === 'ArrowUp') { e.preventDefault(); highlight(active - 1); }
    else if (e.key === 'Enter') { e.preventDefault(); results.children[active]?.click(); }
    else if (e.key === 'Escape') results.hidden = true;
  });

  function addRow(item) {
    const idInput = input({ type: 'number', min: 1, placeholder: '物品 ID', value: item?.id ?? '', required: true });
    const countInput = input({ type: 'number', min: 1, value: 1, required: true, title: '数量' });
    const name = el('span', { class: 'item-label' });
    const row = el('div', { class: 'item-row' }, idInput, name, countInput, button('×', () => row.remove(), 'quiet'));
    let resolveSeq = 0, resolveTimer = 0;

    const show = (text, cls, title = '') => {
      name.replaceChildren(maskedText(text));
      name.className = 'item-label ' + (cls ?? '');
      name.title = title ? itemDescription(title).textContent : '';
    };

    const resolve = async () => {
      const mine = ++resolveSeq;
      const raw = idInput.value.trim();
      if (!raw) { show('输入 ID 后显示名称', 'hint'); return; }
      try {
        const found = await api('items?q=' + encodeURIComponent(raw) + '&limit=20');
        if (mine !== resolveSeq) return;
        const hit = (Array.isArray(found) ? found : []).find(x => String(x.id) === raw);
        if (hit) show(hit.name || '（无名称）', rarityClass(hit.rarity), hit.desc || '');
        else show('未在物品表中找到（仍可尝试发放）', 'hint');
      } catch (e) {
        if (mine === resolveSeq) show('✕ ' + e.message, 'bad');
      }
    };

    idInput.addEventListener('input', () => {
      clearTimeout(resolveTimer);
      resolveTimer = setTimeout(resolve, 220);
    });

    if (item) show(item.name || '（无名称）', rarityClass(item.rarity), item.desc || '');
    else show('输入 ID 后显示名称', 'hint');

    list.append(row);
    if (!item) idInput.focus();
    else countInput.select();
  }

  const root = el('div', { class: 'items' },
    el('div', { class: 'item-picker' }, el('div', { class: 'item-search' }, search, results)),
    list,
    button('+ 按 ID 添加', () => addRow(), 'small'));

  return {
    root,
    addRow,
    clear() { list.replaceChildren(); },
    value() {
      return [...list.children].map(r => {
        const [idInput, countInput] = r.querySelectorAll('input');
        return { itemId: Number(idInput.value), count: Number(countInput.value) };
      }).filter(x => x.itemId > 0 && x.count > 0);
    }
  };
}

export function navigate(page, params) {
  window.dispatchEvent(new CustomEvent('admin:navigate', { detail: { page, params } }));
}
