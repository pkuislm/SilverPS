import { el, api, toast, button, table, form, field, input, select, badge, fmtTime, drawer } from './core.js';

let hotWrap, capWrap, capFilter, capRecords = [], sendResultPre;

function pretty(value) {
  if (value === undefined || value === null || value === '') return '—';
  if (typeof value === 'string') {
    try { return JSON.stringify(JSON.parse(value), null, 2); } catch { return value; }
  }
  try { return JSON.stringify(value, null, 2); } catch { return String(value); }
}

function renderHotUpdate(data) {
  const enabled = data.enabled ?? data.proxyEnabled ?? false;
  const officialUrl = data.officialUrl ?? data.officialBaseUrl ?? data.baseUrl ?? '—';
  const cacheTtl = data.cacheTtlSeconds ?? data.ttlSeconds ?? '—';
  const auth = data.auth ?? {};
  const hasHei = !!(data.hasHeiToken ?? auth.hasHeiToken ?? auth.heiToken);
  const hasChannel = !!(data.hasChannelToken ?? auth.hasChannelToken ?? auth.channelToken);
  const manifests = Array.isArray(data.manifests) ? data.manifests
    : Array.isArray(data.cachedManifests) ? data.cachedManifests
    : data.manifest ? [data.manifest] : [];

  const manifestRows = manifests.map(m => [
    el('span', { class: 'mono' }, String(m.name ?? m.key ?? m.path ?? '—')),
    m.version ?? '—',
    m.pakKeyCount ?? m.pakKeys?.length ?? '—',
    m.source ?? '—',
    fmtTime(m.updatedAt ?? m.fetchedAt ?? m.timestamp)
  ]);

  hotWrap.replaceChildren(
    el('dl', { class: 'facts' },
      el('dt', null, '代理状态'), el('dd', null, enabled ? badge('已开启', 'ok') : badge('已关闭', 'warn')),
      el('dt', null, '官服地址'), el('dd', null, el('span', { class: 'mono' }, String(officialUrl))),
      el('dt', null, '缓存 TTL'), el('dd', null, cacheTtl !== '—' ? `${cacheTtl} 秒` : '—'),
      el('dt', null, 'Token 状态'), el('dd', null,
        el('span', { class: 'row-actions wrap' },
          hasHei ? badge('heiToken 已配置', 'ok') : badge('heiToken 未配置', 'warn'),
          hasChannel ? badge('channelToken 已配置', 'ok') : badge('channelToken 未配置', 'warn'))),
      el('dt', null, '渠道 / App'), el('dd', null,
        `${data.channelName ?? auth.channelName ?? '—'} / ${data.appId ?? auth.appId ?? '—'} · Ver ${data.authVer ?? auth.authVer ?? '—'}`)),
    el('h3', null, '缓存的 Manifest'),
    table(['清单', '版本', 'PakKeys', '来源', '更新时间'], manifestRows, '暂无缓存的 Manifest'),
    el('details', { class: 'panel' },
      el('summary', null, '查看原始 /api/hotupdate 响应'),
      el('pre', { class: 'code-block' }, pretty(data))));
}

async function loadHotUpdate() {
  const data = await api('hotupdate');
  renderHotUpdate(data ?? {});
}

function openRecordDrawer(rec, idx) {
  const title = `${rec.method || 'REQ'} ${rec.path || rec.url || ('#' + (idx + 1))}`;
  const reqHeaders = rec.requestHeaders ?? rec.reqHeaders ?? rec.request?.headers;
  const reqBody = rec.requestBody ?? rec.reqBody ?? rec.request?.body ?? rec.body;
  const resHeaders = rec.responseHeaders ?? rec.resHeaders ?? rec.response?.headers;
  const resBody = rec.responseBody ?? rec.resBody ?? rec.response?.body;
  const lys = rec.lys ?? rec.session ?? rec.decrypted;

  drawer.open(title, el('div', { class: 'stack' },
    el('dl', { class: 'facts' },
      el('dt', null, '时间'), el('dd', null, fmtTime(rec.time ?? rec.timestamp ?? rec.createdAt)),
      el('dt', null, '路由'), el('dd', null, String(rec.route ?? '—')),
      el('dt', null, '方法'), el('dd', null, badge(String(rec.method ?? '—'), 'info')),
      el('dt', null, '路径'), el('dd', null, el('span', { class: 'mono' }, String(rec.path ?? rec.url ?? '—'))),
      rec.query ? el('dt', null, 'Query') : null,
      rec.query ? el('dd', null, el('span', { class: 'mono' }, String(rec.query))) : null,
      el('dt', null, '状态码'), el('dd', null, String(rec.status ?? rec.statusCode ?? rec.response?.status ?? '—'))),
    reqHeaders ? [el('h3', null, '请求头'), el('pre', { class: 'code-block' }, pretty(reqHeaders))] : null,
    reqBody !== undefined && reqBody !== null && reqBody !== '' ? [el('h3', null, '请求体'), el('pre', { class: 'code-block' }, pretty(reqBody))] : null,
    resHeaders ? [el('h3', null, '响应头'), el('pre', { class: 'code-block' }, pretty(resHeaders))] : null,
    resBody !== undefined && resBody !== null && resBody !== '' ? [el('h3', null, '响应体'), el('pre', { class: 'code-block' }, pretty(resBody))] : null,
    lys ? [el('h3', null, 'Lys 解密 / 会话'), el('pre', { class: 'code-block' }, pretty(lys))] : null,
    el('details', { class: 'panel' },
      el('summary', null, '查看完整记录 JSON'),
      el('pre', { class: 'code-block' }, pretty(rec)))), { wide: true });
}

function renderRecords(enabled) {
  const q = capFilter.value.trim().toLowerCase();
  const shown = capRecords.filter(r => !q || JSON.stringify(r).toLowerCase().includes(q));
  const summary = el('div', { class: 'row-actions wrap' },
    enabled ? badge('抓包已开启', 'ok') : badge('抓包未开启', 'warn'),
    el('span', { class: 'muted' }, `共 ${capRecords.length} 条` + (q ? ` · 匹配 ${shown.length} 条` : '')));

  capWrap.replaceChildren(
    summary,
    table(['时间', '路由', '方法', '路径', '状态', '摘要'], shown.map((r, i) => ({
      class: 'clickable',
      onclick: () => openRecordDrawer(r, i),
      cells: [
        fmtTime(r.time ?? r.timestamp ?? r.createdAt),
        r.route ?? '—',
        badge(String(r.method ?? '—'), 'info'),
        { class: 'mono wrap', value: (r.path ?? r.url ?? '—') + (r.query ? '?' + r.query : '') },
        String(r.status ?? r.statusCode ?? r.response?.status ?? '—'),
        r.summary ?? (r.error ? badge(String(r.error), 'bad') : (r.lys ? badge('含 Lys', 'ok') : '—'))
      ]
    })), enabled ? '暂无抓包记录' : '服务端当前未开启抓包记录'));
}

let captureEnabled = false;
async function loadCapture() {
  const data = await api('capture/records');
  captureEnabled = !!data?.enabled;
  capRecords = Array.isArray(data?.records) ? data.records : [];
  renderRecords(captureEnabled);
}

export default {
  id: 'network', title: '热更新与抓包', icon: '⇅',
  mount(root) {
    hotWrap = el('div', { class: 'stack' }, el('div', { class: 'empty' }, '正在加载热更新状态…'));
    capWrap = el('div', { class: 'stack' }, el('div', { class: 'empty' }, '正在加载抓包记录…'));
    capFilter = input({ type: 'search', placeholder: '筛选路由 / 路径 / 状态 / 关键字', oninput: () => renderRecords(captureEnabled) });
    sendResultPre = el('pre', { class: 'code-block', hidden: true });

    const heiToken = input({ placeholder: 'heiToken' });
    const channelToken = input({ placeholder: 'channelToken' });
    const channelName = input({ placeholder: 'channelName（可选）' });
    const appId = input({ placeholder: 'appId（可选）' });
    const authVer = input({ placeholder: 'authVer（可选）' });

    const routeInput = input({ placeholder: '例如 official / dispatch / sdk', value: 'official' });
    const methodSel = select([['GET', 'GET'], ['POST', 'POST'], ['PUT', 'PUT'], ['DELETE', 'DELETE']], 'GET');
    const pathInput = input({ placeholder: '/api/...', required: true });
    const queryInput = input({ placeholder: 'foo=bar&baz=1（可选）' });
    const bodyInput = el('textarea', { rows: 4, placeholder: '请求体 JSON 或文本（可选）' });

    root.append(
      el('section', null,
        el('div', { class: 'section-head' },
          el('div', null,
            el('h2', null, '官服热更新代理'),
            el('p', null, '查看缓存的热更新清单与 Token 状态，可强制刷新或更新官服鉴权凭据。')),
          el('div', { class: 'row-actions wrap' },
            button('刷新状态', loadHotUpdate),
            button('强制刷新 Manifest', async () => {
              const r = await api('hotupdate/refresh', {});
              toast(r?.message || '已触发强制刷新');
              await loadHotUpdate();
            }, 'primary'))),
        hotWrap,
        el('hr', { class: 'divider' }),
        el('h3', null, '更新官服鉴权凭据'),
        form(async f => {
          const payload = {
            heiToken: heiToken.value.trim(),
            channelToken: channelToken.value.trim(),
            channelName: channelName.value.trim(),
            appId: appId.value.trim(),
            authVer: authVer.value.trim()
          };
          const r = await api('hotupdate/auth', payload);
          toast(r?.message || '鉴权凭据已更新');
          f.reset();
          await loadHotUpdate();
        },
          el('div', { class: 'form-grid' },
            field('heiToken', heiToken),
            field('channelToken', channelToken),
            field('channelName', channelName),
            field('appId', appId),
            field('authVer', authVer)),
          el('button', { class: 'primary' }, '更新凭据'))),

      el('section', null,
        el('div', { class: 'section-head' },
          el('div', null,
            el('h2', null, 'Lys 抓包与重放'),
            el('p', null, '查看捕获的 HTTP/Lys 请求与解密会话，点击行查看完整报文。')),
          el('div', { class: 'row-actions wrap' },
            button('刷新记录', loadCapture),
            button('清空记录', async () => {
              if (!confirm('确认清空全部抓包记录？')) return;
              const r = await api('capture/records', undefined, 'DELETE');
              toast(r?.message || '抓包记录已清空');
              await loadCapture();
            }, 'destructive'))),
        el('div', { class: 'inline' }, capFilter),
        capWrap,
        el('hr', { class: 'divider' }),
        el('h3', null, '测试请求发送 / 重放'),
        form(async () => {
          const r = await api('capture/send', {
            route: routeInput.value.trim(),
            method: methodSel.value,
            path: pathInput.value.trim(),
            query: queryInput.value.trim(),
            body: bodyInput.value
          });
          sendResultPre.textContent = pretty(r);
          sendResultPre.hidden = false;
          toast(r?.message || '请求已发送');
          await loadCapture();
        },
          el('div', { class: 'form-grid' },
            field('路由', routeInput),
            field('方法', methodSel),
            field('路径', pathInput),
            field('Query 参数', queryInput)),
          field('请求体', bodyInput),
          el('div', { class: 'row-actions' }, el('button', { class: 'primary' }, '发送请求')),
          sendResultPre)));

    loadHotUpdate().catch(e => {
      hotWrap.replaceChildren(el('div', { class: 'empty' }, '加载失败：' + e.message));
      toast(e.message, true);
    });
    loadCapture().catch(e => {
      capWrap.replaceChildren(el('div', { class: 'empty' }, '加载失败：' + e.message));
    });
  }
};
