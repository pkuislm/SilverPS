import { el, api, toast, button, table, form, input, select, field, itemEditor, drawer, navigate, tabs, fmtDuration, fmtTime, badge, genderText, rarityClass, maskedText, revealedText } from './core.js';

let root, list, filter, snapshot = '', players = [], openUid = 0, charactersCache = null;

async function loadCharacters() {
  if (charactersCache) return charactersCache;
  const data = await api('characters');
  charactersCache = Array.isArray(data) ? data : (data?.items ?? []);
  return charactersCache;
}

function charIdOf(c) { return c.characterId ?? c.id ?? 0; }
function charNameOf(c) { return c.name || c.title || `角色 ${charIdOf(c)}`; }

async function openDetail(uid, liveRow = null) {
  openUid = Number(uid);
  drawer.open(`加载中 · UID ${openUid}`, el('div', { class: 'empty' }, '正在读取角色详情…'), { wide: true });

  let p;
  try {
    p = await api(`players/${encodeURIComponent(openUid)}`);
  } catch (e) {
    drawer.open(`UID ${openUid}`, el('div', { class: 'empty' }, '读取失败：' + e.message));
    toast(e.message, true);
    return;
  }

  const reload = () => openDetail(openUid, players.find(x => Number(x.uid) === openUid) ?? liveRow);
  const currentGender = Number(p.gender) || 0;
  const nextGender = currentGender === 1 ? 2 : 1;
  const teamLevelInput = input({ type: 'number', min: 1, max: 999, value: p.teamLevel ?? 1, required: true });
  const worldLevelInput = input({ type: 'number', min: 0, max: 99, value: p.worldLevel ?? 0, required: true });
  const grant = itemEditor();

  const charSelect = select([['', '正在加载角色列表…']]);
  charSelect.disabled = true;
  const charBtn = el('button', { type: 'submit', class: 'primary', disabled: true }, '解锁角色');
  const ownedIds = new Set((p.characters ?? []).map(c => Number(c.characterId)));

  loadCharacters().then(chars => {
    charSelect.replaceChildren(...(chars.length
      ? chars.map(c => {
          const cid = charIdOf(c);
          const owned = ownedIds.has(Number(cid));
          const r = c.rarity ? ` ★${c.rarity}` : '';
          const name = charNameOf(c);
          const label = name.includes('<TextMask') ? c.title || '███' : name;
          return new Option(`${cid} · ${label}${r}${owned ? '（已拥有）' : ''}`, cid);
        })
      : [new Option('无可选角色', '')]));
    charSelect.disabled = !chars.length;
    charBtn.disabled = !chars.length;
  }).catch(e => {
    charSelect.replaceChildren(new Option('加载失败：' + e.message, ''));
  });

  const conn = liveRow ?? players.find(x => Number(x.uid) === Number(p.uid));
  const fullName = p.secondName ? `${p.name || '—'} · ${p.secondName}` : (p.name || '—');

  // Tabs for currencies, inventory, owned characters, active quests
  const currencies = Array.isArray(p.currencies) ? p.currencies : [];
  const inventory = Array.isArray(p.inventory) ? p.inventory : [];
  const characters = Array.isArray(p.characters) ? p.characters : [];
  const activeQuests = Array.isArray(p.activeQuests) ? p.activeQuests : [];

  const invFilter = input({ type: 'search', placeholder: '筛选背包物品名称或 ID' });
  const invWrap = el('div');
  const renderInv = () => {
    const q = invFilter.value.trim().toLowerCase();
    const rows = inventory.filter(it => !q || String(it.itemId).includes(q) || revealedText(it.name || '').toLowerCase().includes(q));
    invWrap.replaceChildren(table(['物品 ID', '名称', '稀有度', '数量'], rows.map(it => [
      el('span', { class: 'mono' }, String(it.itemId)),
      el('span', { class: rarityClass(it.rarity) }, maskedText(it.name || '（无名称）')),
      it.rarity ? `★${it.rarity}` : '—',
      el('span', { class: 'mono' }, String(it.count ?? 0))
    ]), q ? '没有匹配的物品' : '背包为空'));
  };
  invFilter.addEventListener('input', renderInv);
  renderInv();

  const dataTabs = tabs([
    {
      id: 'currencies',
      label: `货币 (${currencies.length})`,
      render: () => table(['物品 ID', '货币类型', '名称', '数量'], currencies.map(c => [
        el('span', { class: 'mono' }, String(c.itemId ?? '—')),
        c.moneyType ?? '—',
        c.name || '（未命名）',
        el('span', { class: 'mono' }, String(c.count ?? 0))
      ]), '暂无货币数据')
    },
    {
      id: 'inventory',
      label: `背包 (${inventory.length})`,
      render: () => el('div', { class: 'stack' }, invFilter, invWrap)
    },
    {
      id: 'characters',
      label: `已拥有角色 (${characters.length})`,
      render: () => table(['实例 ID', '角色 ID', '名称', '等级', '突破', '稀有度', '标记'], characters.map(c => [
        el('span', { class: 'mono' }, String(c.instId ?? '—')),
        el('span', { class: 'mono' }, String(c.characterId ?? '—')),
        el('span', { class: rarityClass(c.rarity) }, maskedText(c.name || '（未命名）')),
        c.level ?? '—',
        c.breakLevel ?? '—',
        c.rarity ? `★${c.rarity}` : '—',
        c.isMain ? badge('主角', 'info') : ''
      ]), '暂无角色')
    },
    {
      id: 'quests',
      label: `进行中任务 (${activeQuests.length})`,
      render: () => table(['任务类型', '任务 ID', '步骤', '激活状态'], activeQuests.map(q => [
        q.taskType ?? '—',
        el('span', { class: 'mono' }, String(q.taskId ?? '—')),
        q.step ?? '—',
        q.activated ? badge('已激活', 'ok') : badge('未激活')
      ]), '当前没有进行中的任务')
    }
  ]);

  drawer.open(`${p.name || '未命名'} · UID ${p.uid}`, el('div', { class: 'stack' },
    el('dl', { class: 'facts' },
      el('dt', null, '状态'), el('dd', null, p.online ? badge('在线', 'ok') : badge('离线', 'warn')),
      el('dt', null, '角色名'), el('dd', null, fullName),
      el('dt', null, '账号'), el('dd', null, el('span', { class: 'mono' }, p.account || '—')),
      el('dt', null, '性别'), el('dd', null,
        el('span', { class: 'row-actions wrap' },
          badge(genderText(currentGender), currentGender === 1 ? 'info' : currentGender === 2 ? 'warn' : ''),
          button(`切换为${genderText(nextGender)}`, async () => {
            const r = await api(`players/${encodeURIComponent(p.uid)}/gender`, { gender: nextGender });
            toast(r?.message || `已将性别切换为${genderText(nextGender)}`);
            await reload();
          }, 'small'))),
      el('dt', null, '队伍等级'), el('dd', null, `Lv.${p.teamLevel ?? 0}（经验 ${p.teamExp ?? 0}）`),
      el('dt', null, '世界等级'), el('dd', null, `Lv.${p.worldLevel ?? 0}`),
      el('dt', null, '地图'), el('dd', null, `${p.mapId ?? '—'}（大世界 ${p.worldMapId ?? '—'}）`),
      el('dt', null, '存档版本'), el('dd', null, String(p.revision ?? '—')),
      conn ? el('dt', null, '连接信息') : null,
      conn ? el('dd', null, `${conn.address || '—'} · #${conn.connectionId ?? '—'} · ${fmtTime(conn.connectedAtMs)}（${fmtDuration((Date.now() - conn.connectedAtMs) / 1000)}）`) : null),

    el('div', { class: 'row-actions wrap' },
      p.online ? button('踢下线', async () => {
        const r = await api(`players/${encodeURIComponent(p.uid)}/kick`, {});
        toast(r?.message || '已踢下线');
        await refresh();
        await reload();
      }, 'destructive') : null,
      p.account ? button('打开账号', () => navigate('accounts', { account: p.account })) : null,
      button('刷新详情', reload)),

    el('hr', { class: 'divider' }),
    el('h3', null, '等级与世界等级'),
    form(async () => {
      const r = await api(`players/${encodeURIComponent(p.uid)}/level`, {
        teamLevel: Number(teamLevelInput.value),
        worldLevel: Number(worldLevelInput.value)
      });
      toast(r?.message || '等级已更新');
      await refresh();
      await reload();
    }, el('div', { class: 'form-grid' },
      field('队伍等级', teamLevelInput),
      field('世界等级', worldLevelInput)),
      el('button', { class: 'primary' }, '保存等级')),

    el('hr', { class: 'divider' }),
    el('h3', null, '发放物品 / 货币'),
    el('p', { class: 'muted' }, '使用中文名称或 ID 搜索物品，提交后依次调用发放接口。'),
    form(async () => {
      const items = grant.value();
      if (!items.length) { toast('请先添加至少一项物品', true); return; }
      const msgs = [];
      for (const it of items) {
        const r = await api(`players/${encodeURIComponent(p.uid)}/give`, { itemId: it.itemId, count: it.count });
        msgs.push(r?.message || `物品 #${it.itemId} ×${it.count} 已发放`);
      }
      grant.clear();
      toast(msgs.join('\n'));
      await reload();
    }, grant.root, el('button', { class: 'primary' }, '发放所选物品')),

    el('hr', { class: 'divider' }),
    el('h3', null, '解锁角色'),
    form(async () => {
      const cid = Number(charSelect.value);
      if (!cid) { toast('请选择角色', true); return; }
      const r = await api(`players/${encodeURIComponent(p.uid)}/unlock-character`, { characterId: cid });
      toast(r?.message || `角色 #${cid} 已解锁`);
      await reload();
    }, el('div', { class: 'inline' }, charSelect, charBtn)),

    el('hr', { class: 'divider' }),
    dataTabs.root), { wide: true });
}

function render() {
  const q = filter.value.trim().toLowerCase();
  const rows = players.filter(p => !q || [p.uid, p.name, p.account, p.address, p.connectionId]
    .some(v => String(v ?? '').toLowerCase().includes(q)));
  list.replaceChildren(table(['UID', '角色', '性别', '队伍等级', '世界等级', '地图', '账号', '地址', '在线时长', '状态'], rows.map(p => ({
    class: 'clickable',
    onclick: () => openDetail(p.uid, p),
    cells: [
      el('span', { class: 'mono' }, String(p.uid)),
      p.name || '—',
      genderText(p.gender),
      p.loggedIn ? `Lv.${p.teamLevel ?? 0}` : '—',
      p.loggedIn ? `Lv.${p.worldLevel ?? 0}` : '—',
      p.loggedIn ? String(p.mapId ?? '—') : '—',
      el('span', { class: 'mono' }, p.account || '—'),
      el('span', { class: 'mono' }, p.address || '—'),
      p.connectedAtMs ? fmtDuration((Date.now() - p.connectedAtMs) / 1000) : '—',
      p.loggedIn ? badge('在线', 'ok') : badge('登录中')
    ]
  })), '暂无在线连接'));
}

async function refresh() {
  const data = await api('players');
  players = Array.isArray(data) ? data : [];
  const s = JSON.stringify(players);
  if (s === snapshot) return;
  snapshot = s;
  render();
}

export default {
  id: 'players', title: '在线玩家', icon: '◉', interval: 3000, refresh,
  mount(r, params) {
    root = r; snapshot = ''; openUid = 0;
    filter = input({ placeholder: '筛选 UID / 角色名 / 账号 / IP', oninput: render });
    list = el('div');
    root.append(el('section', null,
      el('div', { class: 'section-head' },
        el('div', null,
          el('h2', null, '在线连接'),
          el('p', null, '点击任意行打开角色详情抽屉，可执行性别切换、等级调整、发放物品、解锁角色与踢下线。')),
        filter),
      list));
    refresh().then(() => {
      if (params?.uid) return openDetail(params.uid);
    }).catch(e => toast(e.message, true));
  }
};
