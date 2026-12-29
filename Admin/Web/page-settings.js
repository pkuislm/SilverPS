import { el, api, toast, table, form, field, input, checkbox } from './core.js';

const SWITCHES = [
  ['packets', '数据包日志'],
  ['packetWarnings', '数据包警告（未处理消息等）'],
  ['packetBodies', '数据包正文（可能含敏感信息）'],
  ['packetPing', '记录心跳 Ping / Pong 数据包'],
  ['httpRequests', 'HTTP Dispatch 请求日志'],
  ['autoCreateAccount', '登录时自动创建不存在的账号'],
  ['hotUpdateProxyEnabled', '启用官服热更新代理']
];

export default {
  id: 'settings', title: '设置', icon: '⚙',
  async mount(root) {
    let data;
    try {
      data = await api('settings');
    } catch (e) {
      root.append(el('section', null, el('div', { class: 'empty' }, '加载设置失败：' + e.message)));
      toast(e.message, true);
      return;
    }

    const r = data?.runtime ?? {};
    const entries = Array.isArray(data?.entries) ? data.entries : [];
    const boxes = Object.fromEntries(SWITCHES.map(([k, label]) => [k, checkbox(label, r[k])]));
    const ttlInput = input({
      type: 'number', min: 0, max: 86400, required: true,
      value: r.hotUpdateCacheTtlSeconds ?? 300
    });
    const groups = [...new Set(entries.map(c => c.group || '默认'))];

    root.append(el('div', { class: 'grid-2' },
      el('section', null,
        el('h2', null, '运行设置'),
        el('p', null, `保存到 ${data?.configPath || '服务端配置文件'}，修改后立即生效。`),
        form(async () => {
          const body = Object.fromEntries(Object.entries(boxes).map(([k, c]) => [k, c.box.checked]));
          body.hotUpdateCacheTtlSeconds = Number(ttlInput.value);
          const res = await api('settings', body);
          toast(res?.message || '设置已保存');
        },
          el('h3', null, '日志与数据包'),
          el('div', { class: 'check-list' },
            boxes.packets.label,
            boxes.packetWarnings.label,
            boxes.packetBodies.label,
            boxes.packetPing.label,
            boxes.httpRequests.label),
          el('h3', null, '账号'),
          el('div', { class: 'check-list' }, boxes.autoCreateAccount.label),
          el('h3', null, '官服热更新代理'),
          el('div', { class: 'check-list' }, boxes.hotUpdateProxyEnabled.label),
          field('热更新缓存 TTL（秒）', ttlInput, '设为 0 可禁用缓存或每次重新校验'),
          el('div', { class: 'row-actions' }, el('button', { class: 'primary' }, '保存设置')))),

      el('section', null,
        el('h2', null, '启动配置（只读）'),
        el('p', null, '以下配置需修改配置文件并重启服务后生效，敏感凭据已脱敏。'),
        groups.length
          ? groups.map(g => [
              el('h3', null, g),
              table(['键', '值'], entries.filter(c => (c.group || '默认') === g).map(c => [
                el('span', { class: 'mono' }, String(c.key)),
                { class: 'mono wrap', value: c.value === undefined || c.value === null ? '—' : String(c.value) }
              ]))
            ])
          : el('div', { class: 'empty' }, '暂无配置项'))));
  }
};
