import { el, api, toast, table, input, badge, fmtTime } from './core.js';

const LABELS = {
  'kick': '踢下线',
  'kick-all': '全部踢下线',
  'give': '发放物品',
  'level': '修改等级',
  'gender': '切换性别',
  'unlock-character': '解锁角色',
  'account-create': '创建账号',
  'account-delete': '删除账号',
  'account-reset': '重置账号进度',
  'ban': '封禁账号',
  'unban': '解除封禁',
  'backup': '创建备份',
  'backup-restore': '恢复备份',
  'backup-delete': '删除备份',
  'hotupdate-refresh': '刷新热更新清单',
  'hotupdate-auth': '更新官服凭据',
  'capture-send': '发送抓包测试',
  'capture-clear': '清空抓包记录',
  'command': '执行命令',
  'settings': '修改设置'
};

let entries = [], list, filter;

function render() {
  const q = filter.value.trim().toLowerCase();
  const rows = entries.filter(e => !q || [e.action, LABELS[e.action], e.target, e.detail]
    .some(v => String(v ?? '').toLowerCase().includes(q)));
  list.replaceChildren(table(['时间', '操作', '对象', '详情', '结果'], rows.map(e => [
    fmtTime(e.time),
    LABELS[e.action] ?? e.action,
    el('span', { class: 'mono' }, e.target || '—'),
    { class: 'wrap', value: e.detail || '—' },
    e.ok === false ? badge('失败', 'bad') : badge('成功', 'ok')
  ]), '暂无操作记录'));
}

async function refresh() {
  const data = await api('audit');
  entries = Array.isArray(data) ? data : [];
  render();
}

export default {
  id: 'audit', title: '操作记录', icon: '☰', interval: 10000, refresh,
  mount(root) {
    filter = input({ type: 'search', placeholder: '筛选操作 / 对象 / 详情', oninput: render });
    list = el('div');
    root.append(el('section', null,
      el('div', { class: 'section-head' },
        el('div', null,
          el('h2', null, '管理操作记录'),
          el('p', null, '记录通过管理后台执行的各项关键操作与结果。')),
        filter),
      list));
    refresh().catch(e => toast(e.message, true));
  }
};
