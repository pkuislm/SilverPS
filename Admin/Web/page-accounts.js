import { el, api, toast, button, table, form, field, input, select, badge, banText, fmtTime, fmtBytes, drawer, navigate, genderText, PERMANENT_BAN } from './core.js';

const PAGE_SIZE = 50;
const BAN_OPTIONS = [['3600', '1 小时'], ['86400', '1 天'], ['604800', '7 天'], ['2592000', '30 天'], ['permanent', '永久']];
const FILTER_OPTIONS = [['all', '全部账号'], ['online', '在线'], ['banned', '已封禁'], ['guest', '游客']];

let root, query, filterSel, list, pager, offset = 0, total = 0;

function contactOf(a) {
  return a.phone || a.email || a.udid || '—';
}

async function search() {
  const params = new URLSearchParams({
    q: query.value.trim(),
    filter: filterSel.value,
    offset: String(offset),
    limit: String(PAGE_SIZE)
  });
  const data = await api('accounts?' + params.toString());
  total = Number(data?.total ?? 0);
  const items = Array.isArray(data?.items) ? data.items : [];
  list.replaceChildren(table(['SDK UID', '角色 / 等级', '联系方式 / UDID', '渠道', '更新时间', '状态'], items.map(a => {
    const banned = banText(a.banEndTime);
    const role = a.role;
    return {
      class: 'clickable',
      onclick: () => openAccount(a.sdkUid),
      cells: [
        el('span', { class: 'mono' }, String(a.sdkUid)),
        role ? `${role.name || '未命名'} · Lv.${role.level ?? 0}` : el('span', { class: 'muted' }, '未创建角色'),
        el('span', { class: 'mono' }, contactOf(a)),
        a.channelName || '—',
        fmtTime(a.updatedAtMs),
        el('span', null,
          role?.online ? badge('在线', 'ok') : null,
          a.isGuest ? badge('游客') : null,
          banned ? badge('封禁', 'bad') : null)
      ]
    };
  }), '没有匹配的账号'));

  const pageNum = Math.floor(offset / PAGE_SIZE) + 1;
  const maxPages = Math.max(1, Math.ceil(total / PAGE_SIZE));
  pager.textContent = `第 ${pageNum} / ${maxPages} 页 · 共 ${total} 个账号`;
}

function openCreateDrawer() {
  const phone = input({ placeholder: '手机号（可选）', maxlength: 32 });
  const email = input({ type: 'email', placeholder: '邮箱（可选）', maxlength: 128 });
  const password = input({ type: 'password', placeholder: '密码（可选）', maxlength: 128 });
  const udid = input({ placeholder: '设备 UDID（可选）', maxlength: 128 });
  const channelName = input({ placeholder: '渠道名称，默认留空', maxlength: 64 });

  drawer.open('创建账号', form(async f => {
    const r = await api('accounts', {
      phone: phone.value.trim(),
      email: email.value.trim(),
      password: password.value,
      udid: udid.value.trim(),
      channelName: channelName.value.trim()
    });
    toast(r?.message || `账号创建成功：${r?.sdkUid ?? ''}`);
    const createdId = r?.sdkUid || phone.value.trim() || email.value.trim() || udid.value.trim();
    if (createdId) query.value = String(createdId);
    offset = 0;
    f.reset();
    drawer.close();
    await search();
  },
    el('p', null, '至少填写手机号、邮箱或 UDID 中的一项。'),
    field('手机号', phone),
    field('邮箱', email),
    field('密码', password),
    field('设备 UDID', udid),
    field('渠道名', channelName),
    el('div', { class: 'row-actions' }, el('button', { class: 'primary' }, '创建账号'))));
}

async function openAccount(id) {
  drawer.open(`账号 ${id}`, el('div', { class: 'empty' }, '正在加载账号详情…'));
  let a;
  try {
    a = await api('accounts/' + encodeURIComponent(id));
  } catch (e) {
    drawer.open(`账号 ${id}`, el('div', { class: 'empty' }, '读取失败：' + e.message));
    toast(e.message, true);
    return;
  }

  const reload = async () => { await openAccount(id); await search(); };
  const banned = banText(a.banEndTime);
  const banFor = select(BAN_OPTIONS, '86400');
  const reason = input({ placeholder: '封禁原因（可选）' });
  const role = a.role;
  const backups = Array.isArray(a.backups) ? a.backups : [];

  drawer.open(`账号 ${a.sdkUid}`, el('div', { class: 'stack' },
    el('dl', { class: 'facts' },
      el('dt', null, 'SDK UID'), el('dd', null, el('span', { class: 'mono' }, String(a.sdkUid))),
      el('dt', null, 'Passport ID'), el('dd', null, el('span', { class: 'mono' }, String(a.passportId || '—'))),
      el('dt', null, 'Channel UID'), el('dd', null, el('span', { class: 'mono' }, String(a.channelUid || '—'))),
      el('dt', null, '昵称'), el('dd', null, a.nickname || '—'),
      el('dt', null, '手机'), el('dd', null, a.phone || '—'),
      el('dt', null, '邮箱'), el('dd', null, a.email || '—'),
      el('dt', null, 'UDID'), el('dd', null, el('span', { class: 'mono' }, a.udid || '—')),
      el('dt', null, '渠道'), el('dd', null, a.channelName || '—'),
      el('dt', null, '类型'), el('dd', null, a.isGuest ? badge('游客') : badge('正式账号', 'info')),
      el('dt', null, '封禁状态'), el('dd', null, banned
        ? badge(`封禁至 ${banned}${a.banReason ? ' · ' + a.banReason : ''}`, 'bad')
        : badge('正常', 'ok')),
      el('dt', null, '更新时间'), el('dd', null, fmtTime(a.updatedAtMs))),

    el('hr', { class: 'divider' }),
    el('h3', null, '关联角色'),
    role ? table(['角色 ID', '角色名', '性别', '等级', '状态', '操作'], [[
      el('span', { class: 'mono' }, String(role.roleId)),
      role.name || '—',
      genderText(role.gender),
      `Lv.${role.level ?? 0}`,
      role.online ? badge('在线', 'ok') : badge('离线'),
      el('span', { class: 'row-actions wrap' },
        button('查看角色详情', () => navigate('players', { uid: role.roleId }), 'small primary'),
        role.online ? button('踢下线', async () => {
          const r = await api(`players/${encodeURIComponent(role.roleId)}/kick`, {});
          toast(r?.message || '已踢下线');
          setTimeout(() => reload().catch(() => {}), 600);
        }, 'small destructive') : null)
    ]]) : el('div', { class: 'empty' }, '尚未创建角色'),

    el('hr', { class: 'divider' }),
    el('h3', null, '封禁管理'),
    banned
      ? button('解除封禁', async () => {
          const r = await api(`accounts/${encodeURIComponent(a.sdkUid)}/unban`, {});
          toast(r?.message || '已解除封禁');
          await reload();
        }, 'primary')
      : form(async () => {
          const end = banFor.value === 'permanent'
            ? PERMANENT_BAN
            : Math.floor(Date.now() / 1000) + Number(banFor.value);
          const r = await api(`accounts/${encodeURIComponent(a.sdkUid)}/ban`, {
            banEndTime: end,
            reason: reason.value.trim()
          });
          toast(r?.message || '账号已封禁');
          await reload();
        }, el('div', { class: 'inline' }, banFor, reason, el('button', { class: 'destructive' }, '封禁并踢下线'))),

    el('hr', { class: 'divider' }),
    el('h3', null, '备份与危险操作'),
    el('div', { class: 'row-actions wrap' },
      button('备份此账号', async () => {
        const r = await api(`accounts/${encodeURIComponent(a.sdkUid)}/backup`, {});
        toast(r?.message || '备份完成');
        await reload();
      }, 'primary'),
      button('重置角色进度', async () => {
        if (!confirm(`确认重置账号 ${a.sdkUid} 的角色进度？账号本身将保留。`)) return;
        const r = await api(`accounts/${encodeURIComponent(a.sdkUid)}/reset`, {});
        toast(r?.message || '已重置角色进度');
        await reload();
      }, 'destructive'),
      button('删除账号', async () => {
        if (!confirm(`确认彻底删除账号 ${a.sdkUid} 及其角色数据？此操作不可撤销。`)) return;
        const r = await api(`accounts/${encodeURIComponent(a.sdkUid)}`, undefined, 'DELETE');
        toast(r?.message || '账号已删除');
        drawer.close();
        await search();
      }, 'destructive')),

    el('h3', null, '账号备份列表'),
    table(['备份 ID', '创建时间', '大小', '范围', '操作'], backups.map(b => [
      el('span', { class: 'mono' }, String(b.id)),
      fmtTime(b.createdAt),
      fmtBytes(b.sizeBytes),
      b.scope || '—',
      el('span', { class: 'row-actions' },
        button('恢复', async () => {
          if (!confirm(`确认恢复备份 ${b.id}？`)) return;
          const r = await api(`accounts/${encodeURIComponent(a.sdkUid)}/restore`, { backupId: b.id });
          toast(r?.message || '备份已恢复');
          await reload();
        }, 'small destructive'),
        button('删除', async () => {
          const r = await api('backups/delete', { id: b.id });
          toast(r?.message || '备份已删除');
          await reload();
        }, 'small'))
    ]), '暂无备份')), { wide: true });
}

export default {
  id: 'accounts', title: '账号管理', icon: '◎',
  mount(r, params) {
    root = r; offset = 0;
    query = input({ placeholder: '搜索 SDK UID / 手机 / 邮箱 / UDID / 角色名', value: params?.account ?? '' });
    filterSel = select(FILTER_OPTIONS, 'all');
    filterSel.addEventListener('change', () => { offset = 0; search().catch(e => toast(e.message, true)); });
    list = el('div');
    pager = el('span', { class: 'muted' });

    root.append(el('section', null,
      el('div', { class: 'section-head' },
        el('div', null,
          el('h2', null, '账号列表'),
          el('p', null, '点击一行查看账号详情、跳转离线/在线角色管理、封禁解封与备份恢复。')),
        button('+ 创建账号', openCreateDrawer, 'primary')),
      form(async () => { offset = 0; await search(); },
        el('div', { class: 'inline' }, query, filterSel, el('button', null, '查询'))),
      list,
      el('div', { class: 'pager' },
        button('上一页', async () => { if (offset > 0) { offset = Math.max(0, offset - PAGE_SIZE); await search(); } }),
        pager,
        button('下一页', async () => { if (offset + PAGE_SIZE < total) { offset += PAGE_SIZE; await search(); } }))));

    search().then(() => {
      if (params?.account) return openAccount(params.account);
    }).catch(e => toast(e.message, true));
  }
};
