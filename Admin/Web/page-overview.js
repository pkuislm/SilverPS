import { el, api, toast, button, table, badge, fmtDuration, fmtBytes, fmtTime, stripAnsi } from './core.js';

let root, onStatus;

function stat(label, value, hint, kind = '') {
  return el('article', { class: 'stat ' + kind },
    el('span', null, label),
    el('strong', null, value),
    hint ? el('small', null, hint) : null);
}

function render(s) {
  const mongo = s.mongo ?? {};
  const snap = s.snapshot ?? {};
  const hot = s.hotUpdate ?? {};
  const endpoints = s.endpoints ?? {};
  const recentErrors = Array.isArray(s.recentErrors) ? s.recentErrors : [];
  const health = !!mongo.ok && recentErrors.length === 0;

  root.replaceChildren(
    el('div', { class: 'stats' },
      stat('在线角色', String(s.online ?? 0), `TCP 连接 ${s.connections ?? 0} 个`, 'ok'),
      stat('账号 / 角色', `${s.accountCount ?? 0} / ${s.roleCount ?? 0}`, '数据库总数'),
      stat('MongoDB', mongo.ok ? `${mongo.latencyMs ?? 0} ms` : '不可用', mongo.message || (mongo.ok ? 'ping 延迟' : '连接异常'), mongo.ok ? 'ok' : 'bad'),
      stat('运行时间', fmtDuration(s.uptimeSeconds), '启动于 ' + fmtTime(s.startedAt)),
      stat('内存 / 线程', fmtBytes(s.workingSetBytes), `GC 堆 ${fmtBytes(s.gcHeapBytes)} · 线程 ${s.threads ?? 0}`),
      stat('资源快照', snap.version || (snap.loadedTables ? '已加载' : '—'),
        `数据表 ${snap.loadedTables ?? 0}/${snap.tableCount ?? 0} · 协议 ${snap.messageCount ?? 0} · 命令 ${snap.commandCount ?? 0}`,
        snap.loadedTables > 0 ? 'ok' : 'warn'),
      stat('热更新 PakKeys', hot.hasManifest ? String(hot.pakKeyCount ?? 0) : '未缓存',
        `版本 ${hot.version || '—'} · 代理${hot.proxyEnabled ? '已开启' : '已关闭'}`,
        hot.hasManifest ? 'ok' : (hot.proxyEnabled ? 'warn' : ''))),
    el('div', { class: 'grid-2' },
      el('section', null,
        el('h2', null, '服务器控制'),
        el('p', null, '查看当前服务监听地址，或将所有在线 TCP 连接踢下线并等待保存。'),
        el('div', { class: 'row-actions wrap' },
          button('刷新概览', async () => { await refresh(); toast('概览已刷新'); }),
          button('全部踢下线', async () => {
            if (!confirm('确认踢出所有在线玩家？')) return;
            const r = await api('players/kick-all', {});
            toast(r?.message || '已发送全部踢下线指令');
            await refresh();
          }, 'destructive')),
        el('h3', null, '监听端点'),
        table(['服务', '地址'], [
          ['SilverNet TCP', el('span', { class: 'mono' }, endpoints.tcp || '—')],
          ['HTTP Dispatch', el('span', { class: 'mono' }, endpoints.dispatch || '—')],
          ['管理后台', el('span', { class: 'mono' }, endpoints.admin || '—')]
        ])),
      el('section', null,
        el('h2', null, '最近错误日志 ', health ? badge('健康', 'ok') : badge(mongo.ok ? '有错误记录' : '数据库异常', mongo.ok ? 'warn' : 'bad')),
        recentErrors.length
          ? el('div', { class: 'error-list' }, recentErrors.map(e => el('div', { class: 'error-item' },
              el('small', null, `${fmtTime(e.time)} · ${e.level || 'ERROR'} · ${e.source || '—'}`),
              el('div', null, stripAnsi(e.message)))))
          : el('div', { class: 'empty' }, '日志缓冲区里没有 ERROR'))));
}

async function refresh() { render(await api('overview')); }

export default {
  id: 'overview', title: '概览', icon: '◫',
  mount(r) {
    root = r;
    root.append(el('div', { class: 'empty' }, '加载中…'));
    onStatus = e => render(e.detail);
    window.addEventListener('admin:status', onStatus);
    refresh().catch(e => toast(e.message, true));
  },
  unmount() { window.removeEventListener('admin:status', onStatus); }
};
