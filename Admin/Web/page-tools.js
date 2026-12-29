import { el, api, toast, button, table, form, input, select, fmtTime, fmtBytes, copyText, tabs, rarityClass, itemDescription, maskedText, revealedText } from './core.js';

function itemsTab() {
  const q = input({ type: 'search', placeholder: '搜索物品名称或 ID，例如 钻石、金币、1001' });
  const out = el('div');

  const run = async () => {
    const rows = await api('items?q=' + encodeURIComponent(q.value.trim()) + '&limit=100');
    const items = Array.isArray(rows) ? rows : [];
    out.replaceChildren(table(['ID', '名称', '稀有度', '类型', '用途', '堆叠上限', '描述', ''], items.map(r => [
      el('span', { class: 'mono' }, String(r.id)),
      el('span', { class: rarityClass(r.rarity) }, maskedText(r.name || '（无名称）')),
      r.rarity ? `★${r.rarity}` : '—',
      r.itemType ?? '—',
      r.useType ?? '—',
      r.holdLimit ?? '—',
      { class: 'wrap muted', value: r.desc ? itemDescription(r.desc) : '—' },
      button('复制 ID', () => copyText(r.id, '已复制物品 ID'), 'small')
    ]), '无匹配物品'));
  };

  return el('section', null,
    el('h2', null, '物品查询'),
    el('p', null, '检索游戏中文物品表，支持按名称或 ID 模糊查询（最多显示 100 条）。'),
    form(run, el('div', { class: 'inline' }, q, el('button', { class: 'primary' }, '查询'))),
    out);
}

function charactersTab() {
  const q = input({ type: 'search', placeholder: '筛选角色 ID 或名称' });
  const out = el('div', null, el('div', { class: 'empty' }, '正在加载角色列表…'));
  let all = [];

  const render = () => {
    const kw = q.value.trim().toLowerCase();
    const rows = all.filter(c => !kw || Object.values(c).some(v => revealedText(String(v)).toLowerCase().includes(kw)));
    if (!rows.length) { out.replaceChildren(el('div', { class: 'empty' }, '无匹配角色')); return; }

    out.replaceChildren(table(['角色 ID', '名称', '稀有度', '其他信息', ''], rows.map(c => {
      const id = c.characterId ?? c.id ?? '—';
      const extra = Object.entries(c)
        .filter(([k]) => !['characterId', 'id', 'name', 'rarity'].includes(k))
        .map(([k, v]) => `${k}: ${typeof v === 'object' ? JSON.stringify(v) : v}`)
        .join(' · ');
      return [
        el('span', { class: 'mono' }, String(id)),
        el('span', { class: rarityClass(c.rarity) }, maskedText(c.name || '（未命名）')),
        c.rarity ? `★${c.rarity}` : '—',
        { class: 'wrap muted', value: maskedText(extra || '—') },
        button('复制 ID', () => copyText(id, '已复制角色 ID'), 'small')
      ];
    })));
  };

  q.addEventListener('input', render);
  api('characters').then(data => {
    all = Array.isArray(data) ? data : (data?.items ?? []);
    render();
  }).catch(e => {
    out.replaceChildren(el('div', { class: 'empty' }, '加载失败：' + e.message));
    toast(e.message, true);
  });

  return el('section', null,
    el('h2', null, '角色查询'),
    el('p', null, '列出服务端可解锁与配置的角色目录。'),
    el('div', { class: 'inline' }, q),
    out);
}

function protocolsTab() {
  const q = input({ type: 'search', placeholder: '搜索协议名或消息 ID' });
  const out = el('div');

  const run = async () => {
    const data = await api('protocols?q=' + encodeURIComponent(q.value.trim()) + '&limit=100');
    const rows = Array.isArray(data) ? data : (data?.items ?? []);
    if (!rows.length) { out.replaceChildren(el('div', { class: 'empty' }, '无匹配协议')); return; }

    const cols = [...new Set(rows.flatMap(r => Object.keys(r)))].slice(0, 8);
    const fmt = v => v === null || v === undefined ? '—' : typeof v === 'object' ? JSON.stringify(v) : String(v);
    out.replaceChildren(table([...cols, ''], rows.map(r => [
      ...cols.map(c => ({ class: c.toLowerCase().includes('id') ? 'mono' : 'wrap', value: fmt(r[c]) })),
      button('复制', () => copyText(JSON.stringify(r), '已复制协议'), 'small')
    ])));
  };

  run().catch(e => toast(e.message, true));

  return el('section', null,
    el('h2', null, '协议查询'),
    el('p', null, '搜索 SilverNet 协议定义与消息 ID。'),
    form(run, el('div', { class: 'inline' }, q, el('button', { class: 'primary' }, '查询'))),
    out);
}

function lookupTab() {
  const tableSelect = select([['', '加载表列表中…']]);
  const q = input({ type: 'search', placeholder: '关键字或 ID（最多返回 100 行）' });
  const out = el('div');

  api('lookup/tables').then(ts => {
    const list = Array.isArray(ts) ? ts : [];
    tableSelect.replaceChildren(...(list.length ? list.map(t => new Option(t, t)) : [new Option('无可用表', '')]));
  }).catch(e => {
    tableSelect.replaceChildren(new Option('加载失败', ''));
    toast(e.message, true);
  });

  const run = async () => {
    if (!tableSelect.value) { toast('请先选择数据表', true); return; }
    const res = await api(`lookup/${encodeURIComponent(tableSelect.value)}?q=${encodeURIComponent(q.value.trim())}&limit=100`);
    const cols = Array.isArray(res?.columns) ? res.columns.slice(0, 20) : [];
    const rows = Array.isArray(res?.rows) ? res.rows : [];
    if (!rows.length) { out.replaceChildren(el('div', { class: 'empty' }, '无匹配行')); return; }

    const fmt = v => v === null || v === undefined ? '' : typeof v === 'object' ? JSON.stringify(v) : String(v);
    const wrap = table(cols.map(c => c.name), rows.map(r => cols.map(c => ({ class: 'wrap', value: maskedText(fmt(r[c.name])) }))));
    wrap.querySelectorAll('th').forEach((th, i) => {
      th.title = `${cols[i].name}${cols[i].type ? ' (' + cols[i].type + ')' : ''}`;
    });
    out.replaceChildren(wrap);
  };

  return el('section', null,
    el('h2', null, '数据表浏览'),
    el('p', null, '直接查询服务端已加载的配置表，悬停表头可查看字段类型。'),
    form(run, el('div', { class: 'inline' }, tableSelect, q, el('button', { class: 'primary' }, '查询'))),
    out);
}

function backupsTab() {
  const accountId = input({ placeholder: '账号 SDK UID（留空则备份全局）' });
  const out = el('div');

  const load = async () => {
    const data = await api('backups');
    const rows = Array.isArray(data) ? data : [];
    out.replaceChildren(table(['备份 ID', '创建时间', '大小', '范围', '账号', '操作'], rows.map(b => [
      el('span', { class: 'mono' }, String(b.id)),
      fmtTime(b.createdAt),
      fmtBytes(b.sizeBytes),
      b.scope || '—',
      el('span', { class: 'mono' }, b.accountId || '全局'),
      el('span', { class: 'row-actions' },
        button('恢复', async () => {
          if (!confirm(`确认恢复备份 ${b.id}？`)) return;
          const r = await api('backups/restore', { id: b.id });
          toast(r?.message || '备份已恢复');
          await load();
        }, 'small destructive'),
        button('删除', async () => {
          if (!confirm(`确认删除备份 ${b.id}？`)) return;
          const r = await api('backups/delete', { id: b.id });
          toast(r?.message || '备份已删除');
          await load();
        }, 'small'))
    ]), '暂无备份记录'));
  };

  load().catch(e => {
    out.replaceChildren(el('div', { class: 'empty' }, '加载失败：' + e.message));
    toast(e.message, true);
  });

  return el('section', null,
    el('h2', null, '全局备份管理'),
    el('p', null, '创建全局或指定账号的 MongoDB 存档备份，支持一键恢复与清理。'),
    form(async () => {
      const r = await api('backups', { accountId: accountId.value.trim() });
      toast(r?.message || '备份创建完成');
      accountId.value = '';
      await load();
    }, el('div', { class: 'inline' }, accountId, el('button', { class: 'primary' }, '创建备份'), button('刷新列表', load))),
    out);
}

function replayTab() {
  const pathInput = input({ placeholder: '输入 .jsonl 抓包绝对路径，或从下方列表选择' });
  const fileSelect = select([['', '加载可用抓包列表中…']]);
  const seedChk = el('input', { type: 'checkbox', checked: true });
  const strictChk = el('input', { type: 'checkbox' });
  const summaryBox = el('div');
  const out = el('div');
  const reportBtn = button('下载 HTML 报告', () => { window.open('/api/replay/report', '_blank'); }, 'small');
  reportBtn.disabled = true;

  api('replay/files').then(res => {
    const files = Array.isArray(res?.files) ? res.files : [];
    fileSelect.replaceChildren(
      new Option(files.length ? '选择本地抓包文件…' : '未发现默认抓包文件', ''),
      ...files.map(f => new Option(`${f.name} (${fmtBytes(f.sizeBytes)})`, f.path))
    );
    if (res?.hasReport) reportBtn.disabled = false;
  }).catch(e => {
    fileSelect.replaceChildren(new Option('加载失败', ''));
    toast(e.message, true);
  });

  fileSelect.addEventListener('change', () => {
    if (fileSelect.value) pathInput.value = fileSelect.value;
  });

  const run = async () => {
    const target = pathInput.value.trim();
    if (!target) { toast('请先选择或输入 .jsonl 抓包路径', true); return; }
    summaryBox.replaceChildren(el('div', { class: 'empty' }, '正在隔离临时数据库中回放抓包…'));
    out.replaceChildren();
    try {
      const r = await api('replay/run', {
        path: target,
        seed: seedChk.checked,
        strictMissing: strictChk.checked
      });
      reportBtn.disabled = !r.hasReport;
      summaryBox.replaceChildren(
        el('div', { class: 'inline', style: 'gap:12px;flex-wrap:wrap;margin:10px 0;' },
          el('span', { class: 'mono' }, `总计: ${r.totalTransactions}`),
          el('span', { class: 'mono', style: 'color:#35c47f' }, `PASS: ${r.passCount}`),
          el('span', { class: 'mono', style: 'color:#e8b34b' }, `WARN: ${r.warnCount}`),
          el('span', { class: 'mono', style: 'color:#a78bfa' }, `MISSING: ${r.missingCount}`),
          el('span', { class: 'mono', style: 'color:#f06565' }, `FAIL: ${r.failCount}`),
          el('span', { class: 'muted' }, `${Math.round(r.elapsedMs)} ms`)
        )
      );
      const diffs = Array.isArray(r.diffs) ? r.diffs : [];
      out.replaceChildren(table(['#', '命令', '判定', '摘要', '详情'], diffs.map(d => {
        const det = el('details', null,
          el('summary', null, '查看 JSON 对比'),
          el('div', { class: 'mono', style: 'white-space:pre-wrap;max-height:220px;overflow:auto;margin-top:6px;' },
            `--- 官服 (${d.expectedReplyCmdId ?? '无'}) ---\n${d.expectedJson}\n\n--- 本地 (${d.actualReplyCmdId ?? '无'}) ---\n${d.actualJson}`)
        );
        return [
          el('span', { class: 'mono' }, String(d.txIndex)),
          el('span', { class: 'mono' }, `${d.requestCmdId} ${d.requestCmdName}`),
          d.verdict,
          { class: 'wrap', value: d.summary },
          det
        ];
      }), '所有事务完全一致 (0 差异)'));
      toast(`回放完成：FAIL=${r.failCount} MISSING=${r.missingCount} WARN=${r.warnCount}`);
    } catch (e) {
      summaryBox.replaceChildren(el('div', { class: 'empty' }, '回放失败：' + e.message));
      toast(e.message, true);
    }
  };

  return el('section', null,
    el('h2', null, '抓包回放对比'),
    el('p', null, '在独立临时 MongoDB 数据库中回放官服 .jsonl 抓包并逐条对比主应答、错误码及字段差异（不影响正式存档）。'),
    form(run,
      el('div', { class: 'inline' }, fileSelect),
      el('div', { class: 'inline' }, pathInput, el('button', { class: 'primary' }, '开始回放对比'), reportBtn),
      el('div', { class: 'inline muted', style: 'gap:16px;' },
        el('label', null, seedChk, ' 自动注入初始快照 (Seed)'),
        el('label', null, strictChk, ' 严格将未实现协议记为 FAIL')
      )
    ),
    summaryBox,
    out);
}

export default {
  id: 'tools', title: '开发工具', icon: '⚒',
  mount(root) {
    const view = tabs([
      { id: 'items', label: '物品查询', render: itemsTab },
      { id: 'characters', label: '角色查询', render: charactersTab },
      { id: 'protocols', label: '协议查询', render: protocolsTab },
      { id: 'lookup', label: '数据表浏览', render: lookupTab },
      { id: 'replay', label: '抓包回放对比', render: replayTab },
      { id: 'backups', label: '全局备份管理', render: backupsTab }
    ]);
    root.append(view.root);
  }
};
