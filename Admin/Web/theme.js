'use strict';
// Loaded synchronously in <head> so the saved theme applies before first paint.
// Modes: "light" (default), "dark", "system" (follows prefers-color-scheme).
(() => {
  const KEY = 'sp-admin-theme';
  const media = window.matchMedia('(prefers-color-scheme: dark)');
  const read = () => { try { return localStorage.getItem(KEY) || 'light'; } catch { return 'light'; } };
  const apply = mode => {
    const dark = mode === 'dark' || (mode === 'system' && media.matches);
    document.documentElement.dataset.theme = dark ? 'dark' : 'light';
    document.documentElement.dataset.themeMode = mode;
  };
  apply(read());
  media.addEventListener('change', () => { if (read() === 'system') apply('system'); });
  window.AdminTheme = {
    modes: [['light', '☀ 亮色'], ['dark', '☾ 暗色'], ['system', '◐ 跟随系统']],
    get mode() { return read(); },
    set(mode) {
      try { localStorage.setItem(KEY, mode); } catch { }
      apply(mode);
    }
  };
})();
