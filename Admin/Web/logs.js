'use strict';
// ANSI is data, never HTML. Only supported foreground/bold styles are applied;
// terminal controls and OSC hyperlinks are discarded rather than executed.
const AdminLogs = (() => {
  const maxRows = 500, maxMessage = 4096, maxParts = 96;
  const clock = new Intl.DateTimeFormat(undefined, { hour: '2-digit', minute: '2-digit', second: '2-digit', hour12: false });
  const palette = ['#000000','#cd3131','#0dbc79','#e5e510','#2472c8','#bc3fbc','#11a8cd','#e5e5e5',
    '#666666','#f14c4c','#23d18b','#f5f543','#3b8eea','#d670d6','#29b8db','#ffffff'];
  const clean = text => text.replace(/[\x00-\x08\x0b-\x1f\x7f-\x9f]/g, '');
  const byte = value => Number.isInteger(value) && value >= 0 && value <= 255;
  function indexedColor(n) {
    if (n < 16) return palette[n];
    if (n >= 232) { const gray = 8 + (n - 232) * 10; return `rgb(${gray}, ${gray}, ${gray})`; }
    const steps = [0,95,135,175,215,255], v = n - 16;
    return `rgb(${steps[Math.floor(v / 36)]}, ${steps[Math.floor(v / 6) % 6]}, ${steps[v % 6]})`;
  }
  function appendText(parent, text) {
    let color = null, bold = false, offset = 0, parts = 0;
    text = String(text ?? '');
    const truncated = text.length > maxMessage;
    text = text.slice(0, maxMessage).replace(/\x1b(?:\[[0-?]*[ -/]*)?$/, '');
    const controls = /\x1b\[[0-?]*[ -/]*[@-~]|\x1b\][^\x07\x1b]*(?:\x07|\x1b\\|$)|\x1b[@-_]/g;
    function chunk(value) {
      value = clean(value); if (!value) return;
      parts++;
      const span = document.createElement('span'); span.textContent = value;
      if (color) span.style.color = color;
      if (bold) span.className = 'log-bold';
      parent.append(span);
    }
    for (const match of text.matchAll(controls)) {
      if (parts >= maxParts) { chunk(' … [颜色片段过多，已截断]'); return; }
      chunk(text.slice(offset, match.index)); offset = match.index + match[0].length;
      if (!/^\x1b\[[\d;]*m$/.test(match[0])) continue;
      const codes = match[0].slice(2, -1).split(';').map(Number);
      for (let i = 0; i < codes.length; i++) {
        const code = codes[i];
        if (code === 0) { color = null; bold = false; }
        else if (code === 1) bold = true;
        else if (code === 22) bold = false;
        else if (code === 39) color = null;
        else if (code >= 30 && code <= 37) color = palette[code - 30];
        else if (code >= 90 && code <= 97) color = palette[code - 90 + 8];
        else if (code === 38 || code === 48) {
          const mode = codes[++i];
          if (mode === 2) {
            const rgb = codes.slice(i + 1, i + 4); i += 3;
            if (code === 38 && rgb.length === 3 && rgb.every(byte)) color = `rgb(${rgb.join(', ')})`;
          } else if (mode === 5) {
            const n = codes[++i]; if (code === 38 && byte(n)) color = indexedColor(n);
          }
        }
      }
    }
    chunk(text.slice(offset));
    if (truncated) chunk(' … [网页长日志已截断]');
  }
  function append(container, entries) {
    if (!entries.length) return;
    const pinned = container.scrollHeight - container.scrollTop - container.clientHeight < 28;
    const fragment = document.createDocumentFragment();
    const visible = entries.slice(-maxRows);
    while (container.children.length + visible.length > maxRows) container.firstElementChild.remove();
    for (const entry of visible) {
      const rawLevel = String(entry.level ?? 'INFO').toUpperCase();
      const level = ['INFO','WARN','ERROR','DEBUG'].includes(rawLevel) ? rawLevel : 'INFO';
      const line = document.createElement('span'); line.className = 'log-line log-' + level.toLowerCase();
      const time = document.createElement('span'); time.className = 'log-time';
      const dt = entry.time ? new Date(entry.time) : null;
      time.textContent = dt && !Number.isNaN(dt.getTime()) ? '[' + clock.format(dt) + '] ' : '';
      const badge = document.createElement('span'); badge.className = 'log-level'; badge.textContent = level;
      const source = document.createElement('span'); source.className = 'log-source';
      const src = clean(String(entry.source ?? '').slice(0, 128));
      source.textContent = src ? ' / ' + src + '  ' : '  ';
      const message = document.createElement('span'); message.className = 'log-message';
      appendText(message, entry.message);
      line.append(time, badge, source, message);
      fragment.append(line);
    }
    container.append(fragment);
    if (pinned) container.scrollTop = container.scrollHeight;
  }
  function strip(text) {
    return String(text ?? '').replace(/\x1b\[[0-?]*[ -/]*[@-~]|\x1b\][^\x07\x1b]*(?:\x07|\x1b\\|$)|\x1b[@-_]/g, '');
  }
  return { append, appendText, strip };
})();
window.AdminLogs = AdminLogs;
