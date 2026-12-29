import { el, api, toast, table, input, badge, maskedText, revealedText } from './core.js';

const beijing = seconds => seconds ? new Date((seconds + 28800) * 1000).toISOString().slice(0, 19) : '';
const unix = value => value ? Math.floor(Date.parse(value + '+08:00') / 1000) : 0;
const permanentEnd = unix('2099-12-31T23:59:59');

function state({ enabled, startTime, endTime }, now) {
  if (!enabled) return ['已关闭'];
  if (!startTime || endTime <= startTime) return ['排期无效', 'bad'];
  if (now < startTime) return ['未开始', 'warn'];
  if (now >= endTime) return ['已结束'];
  return ['开放中', 'ok'];
}

export default {
  id: 'gacha', title: '卡池管理', icon: '✦',
  mount(root) {
    let revision, clockOffset = 0, pending = false, active = true;
    const now = () => Math.floor((Date.now() + clockOffset) / 1000);
    const changes = new Map();
    const rows = [];
    const search = input({ type: 'search', placeholder: '搜索卡池名称、UP 角色/动机或 ID', 'aria-label': '搜索卡池', oninput: filter });
    const count = el('span', { class: 'muted' });
    const summary = el('span', { role: 'status' });
    const reload = el('button', { type: 'button', onclick: () => {
      if (!changes.size || confirm('重新读取将放弃所有未保存的卡池修改，是否继续？')) request();
    } }, '重新读取');
    const save = el('button', { type: 'button', class: 'primary', onclick: saveChanges }, '保存修改');
    const list = el('div', { class: 'empty' }, '正在读取卡池…');
    const empty = el('div', { class: 'empty', hidden: true }, '没有匹配的卡池');
    const controls = el('fieldset', { class: 'activity-editor' },
      el('div', { class: 'section-head' },
        el('div', null, el('h2', null, '抽卡卡池排期'),
          el('p', null, '北京时间（UTC+8）。控制所有常驻、新手与限时卡池的开关及开放时间，保存后实时推送给在线玩家。')),
        el('div', { class: 'row-actions wrap' }, summary, reload, save)),
      el('div', { class: 'toolbar' }, search, count), list, empty);
    root.append(el('section', null, controls));

    function filter() {
      const q = search.value.trim().toLowerCase();
      let visible = 0, hiddenChanges = 0;
      for (const row of rows) {
        row.tr.hidden = !row.key.includes(q);
        if (!row.tr.hidden) visible++;
        else if (changes.has(row.id)) hiddenChanges++;
      }
      count.textContent = `显示 ${visible} / ${rows.length} 个卡池`;
      empty.hidden = visible > 0 || !rows.length;
      summary.textContent = changes.size ? `${changes.size} 项未保存` + (hiddenChanges ? `（含筛选外 ${hiddenChanges} 项）` : '') : '';
      save.disabled = !changes.size;
      save.textContent = changes.size ? `保存全部修改 (${changes.size})` : '保存修改';
    }

    function editor(item) {
      const {
        id, name, typeName, currencyName, singleCost, multCost,
        maxDrawCount, ssrHardPity, ssrUpHardPity, takeSelfSelectDraws,
        upFiveStarNames = [], upFourStarNames = [], permanentByDefault
      } = item;
      const status = el('span');
      const source = el('small');
      const enabled = input({ type: 'checkbox', 'aria-label': `启用 ${name} ${id}`, checked: item.enabled, onchange: edit });
      const date = (title, value) => input({ type: 'datetime-local', step: 1, value: beijing(value),
        'aria-label': `${name} ${id} ${title}（北京时间）`, oninput: edit });
      const start = date('开始时间', item.startTime), end = date('结束时间', item.endTime);
      const action = (label, fn) => el('button', { type: 'button', class: 'small', onclick: fn }, label);
      const always = action('立即常驻', () => apply({ enabled: true, startTime: now(), endTime: permanentEnd }));
      always.title = '从现在开放至 2099 年底';
      const reset = action('恢复默认', () => apply(item, item.custom));
      const undo = action('撤销', () => apply(item));

      const metaParts = [
        `ID ${id}`,
        typeName,
        `${currencyName} ${singleCost}/${multCost}抽`,
        `保底 ${ssrHardPity}` + (ssrUpHardPity ? `/UP ${ssrUpHardPity}` : ''),
        maxDrawCount ? `限 ${maxDrawCount} 抽` : null,
        takeSelfSelectDraws ? `${takeSelfSelectDraws} 抽自选` : null,
        permanentByDefault ? '默认常驻' : null
      ].filter(Boolean);

      const upNodes = [];
      for (const n of upFiveStarNames) upNodes.push(badge(maskedText('5★ ' + n), 'warn'));
      for (const n of upFourStarNames) upNodes.push(badge(maskedText('4★ ' + n), 'info'));

      const entry = {
        id,
        key: revealedText(`${id} ${name} ${typeName} ${currencyName} ${upFiveStarNames.join(' ')} ${upFourStarNames.join(' ')}`).toLowerCase(),
        start, end, refresh,
        cells: [
          el('div', { class: 'stack' },
            el('strong', null, maskedText(name)),
            el('small', null, maskedText(metaParts.join(' · '))),
            upNodes.length ? el('div', { class: 'up-list' }, ...upNodes) : null),
          el('div', { class: 'stack' }, status, source),
          el('label', { class: 'check' }, enabled, ' 启用'),
          el('div', { class: 'activity-times' }, el('label', null, '开始 ', start), el('label', null, '结束 ', end)),
          el('div', { class: 'row-actions wrap' }, always, reset, undo)
        ]
      };

      function apply(value, restore = false) {
        enabled.checked = value.enabled;
        start.value = beijing(value.startTime);
        end.value = beijing(value.endTime);
        if (restore) {
          changes.set(id, { id, enabled: false, startTime: 0, endTime: 0, reset: true });
          refresh();
          filter();
        } else edit();
      }
      function edit() {
        const draft = { id, enabled: enabled.checked, startTime: unix(start.value), endTime: unix(end.value), reset: false };
        if (draft.enabled === item.enabled && draft.startTime === item.startTime && draft.endTime === item.endTime &&
            start.validity.valid && end.validity.valid) changes.delete(id);
        else changes.set(id, draft);
        refresh();
        filter();
      }
      function refresh() {
        const draft = changes.get(id);
        const restoring = !!draft?.reset;
        entry.tr.classList.toggle('activity-dirty', !!draft);
        start.disabled = end.disabled = enabled.disabled = restoring;
        undo.disabled = !draft;
        reset.disabled = restoring || (!item.custom && !draft);
        status.replaceChildren(restoring ? badge('待恢复', 'warn') : badge(...state(draft || item, now())));
        source.textContent = draft ? (restoring ? '保存后按默认排期' : '未保存') : (item.custom ? '自定义' : '默认排期');
      }
      return entry;
    }

    function saveChanges() {
      for (const { id, start, end } of rows) {
        const change = changes.get(id);
        if (!change || change.reset) continue;
        const { enabled, startTime, endTime } = change;
        const needsDates = enabled || start.value || end.value;
        if (!start.validity.valid || !end.validity.valid ||
            (needsDates && !(startTime > 0 && endTime > startTime && endTime <= 4294967295))) {
          search.value = '';
          filter();
          (!start.validity.valid || !startTime ? start : end).focus();
          toast(`卡池 ${id} 的排期无效，请填写完整时间，结束时间须晚于开始时间且不晚于 2106-02-07 14:28:15。`, true);
          return;
        }
      }
      if (changes.size) request({ revision, changes: [...changes.values()] });
    }

    async function request(body) {
      if (pending) return;
      controls.disabled = pending = true;
      try {
        const result = await api('gacha', body);
        if (!active) return;
        const entries = result.pools.map(editor);
        const view = table(['卡池', '状态', '开关', '自定义排期（北京时间）', '快捷操作'], entries.map(e => e.cells), '暂无卡池');
        revision = result.revision;
        clockOffset = result.now * 1000 - Date.now();
        changes.clear();
        rows.length = 0;
        view.querySelectorAll('tbody tr').forEach((tr, i) => {
          const row = entries[i];
          row.tr = tr;
          rows.push(row);
          row.refresh();
        });
        list.className = '';
        list.replaceChildren(view);
        filter();
        if (body) toast(`已保存 ${body.changes.length} 项卡池修改` + (result.pushed ? `（已推送 ${result.pushed} 名在线玩家）` : ''));
      } catch (e) {
        if (!active) return;
        if (!rows.length) list.textContent = '读取卡池失败，请重新读取。';
        toast((body ? '卡池保存失败，修改已保留。' : '卡池读取失败。') + e.message, true);
      } finally {
        controls.disabled = pending = false;
      }
    }

    const leaveGuard = e => {
      if (changes.size) { e.preventDefault(); e.returnValue = ''; }
    };
    this.canLeave = () => !changes.size || (!pending && confirm('卡池排期有未保存的修改，确定放弃并离开？'));
    window.addEventListener('beforeunload', leaveGuard);
    const timer = setInterval(() => { if (!document.hidden) rows.forEach(r => r.refresh()); }, 10000);
    this.unmount = () => {
      active = false;
      clearInterval(timer);
      window.removeEventListener('beforeunload', leaveGuard);
    };
    request();
  }
};
