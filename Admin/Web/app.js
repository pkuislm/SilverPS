import { $, el, api, drawer } from './core.js';
import overview from './page-overview.js';
import players from './page-players.js';
import accounts from './page-accounts.js';
import activities from './page-activities.js';
import gacha from './page-gacha.js';
import network from './page-network.js';
import consolePage from './page-console.js';
import tools from './page-tools.js';
import settings from './page-settings.js';
import audit from './page-audit.js';

const pages = [overview, players, accounts, activities, gacha, network, consolePage, tools, settings, audit];
let current = null, timer = 0, statusTimer = 0;

for (const p of pages) {
  const b = el('button', { type: 'button', 'data-page': p.id, onclick: () => go(p.id) },
    el('i', null, p.icon), el('span', null, p.title));
  $('nav').append(b);
}

function go(id, params) {
  const page = pages.find(p => p.id === id) ?? pages[0];
  if (current?.canLeave && !current.canLeave()) {
    history.replaceState(null, '', '#' + current.id);
    return;
  }
  if (location.hash.slice(1) !== page.id) history.replaceState(null, '', '#' + page.id);
  if (current?.unmount) current.unmount();
  current = page;
  drawer.close();
  document.querySelectorAll('#nav button').forEach(b => b.classList.toggle('selected', b.dataset.page === page.id));
  $('page-title').textContent = page.title;
  const root = el('div', { class: 'page page-' + page.id });
  $('page').replaceChildren(root);
  page.mount(root, params ?? {});
  schedule();
}

// Each page can expose refresh() plus an interval; polling stops while the tab is hidden.
function schedule() {
  clearTimeout(timer);
  if (!current?.refresh || !current.interval || document.hidden) return;
  timer = setTimeout(async () => {
    try { await current.refresh(); } catch { }
    schedule();
  }, current.interval);
}

async function status() {
  clearTimeout(statusTimer);
  if (document.hidden) return;
  try {
    const s = await api('overview');
    const mongoOk = !!s.mongo?.ok;
    $('connection').textContent = mongoOk ? '● 已连接' : '● 数据库异常';
    $('connection').className = 'pill ' + (mongoOk ? 'ok' : 'bad');
    $('online-badge').textContent = `在线 ${s.online ?? 0} / 连接 ${s.connections ?? 0}`;
    $('version').textContent = 'VERSION ' + (s.version || '—');
    window.dispatchEvent(new CustomEvent('admin:status', { detail: s }));
  } catch {
    $('connection').textContent = '● 管理服务不可达';
    $('connection').className = 'pill bad';
  }
  statusTimer = setTimeout(status, 5000);
}

for (const [mode, label] of window.AdminTheme.modes) $('theme').add(new Option(label, mode));
$('theme').value = window.AdminTheme.mode;
$('theme').onchange = () => window.AdminTheme.set($('theme').value);

$('drawer-close').onclick = $('drawer-backdrop').onclick = () => drawer.close();
document.addEventListener('keydown', e => { if (e.key === 'Escape' && drawer.isOpen) drawer.close(); });
document.addEventListener('visibilitychange', () => { if (!document.hidden) { status(); schedule(); } });
window.addEventListener('admin:navigate', e => go(e.detail.page, e.detail.params));
window.addEventListener('hashchange', () => { if (location.hash.slice(1) !== current?.id) go(location.hash.slice(1)); });

go(location.hash.slice(1));
status();
