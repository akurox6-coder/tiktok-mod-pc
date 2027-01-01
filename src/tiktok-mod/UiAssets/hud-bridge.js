'use strict';

(() => {
  const wv = window.chrome && window.chrome.webview;
  if (!wv) return;

  let seq = 1;
  const pending = new Map();
  const listeners = { state: new Set(), toast: new Set(), log: new Set() };

  function invoke(channel, payload) {
    return new Promise((resolve, reject) => {
      const id = seq++;
      pending.set(id, { resolve, reject });
      wv.postMessage({ type: 'invoke', id, channel, payload });
      setTimeout(() => {
        if (pending.has(id)) { pending.delete(id); reject(new Error('IPC timeout')); }
      }, 60000);
    });
  }

  wv.addEventListener('message', (ev) => {
    const m = ev.data;
    if (!m || typeof m !== 'object') return;
    if (m.type === 'reply' && pending.has(m.id)) {
      const p = pending.get(m.id);
      pending.delete(m.id);
      if (m.ok) p.resolve(m.result); else p.reject(new Error(m.error || 'Error'));
      return;
    }
    if (m.type === 'event') {
      if (m.channel === 'state:update') listeners.state.forEach((f) => { try { f(m.payload); } catch {} });
      if (m.channel === 'ui:toast') listeners.toast.forEach((f) => { try { f(m.payload); } catch {} });
      if (m.channel === 'log:entry') listeners.log.forEach((f) => { try { f(m.payload); } catch {} });
    }
  });

  document.addEventListener('mousedown', (ev) => {
    if (ev.button !== 0) return;
    const bar = ev.target.closest('#topbar');
    if (!bar || ev.target.closest('button, input, select, .no-drag')) return;
    wv.postMessage({ type: 'window-drag' });
  });
  document.addEventListener('dblclick', (ev) => {
    const bar = ev.target.closest('#topbar');
    if (!bar || ev.target.closest('button, input, select, .no-drag')) return;
    invoke('window:action', 'maximize').catch(() => {});
  });

  window.ttV3 = {
    invoke,
    onState: (f) => listeners.state.add(f),
    onToast: (f) => listeners.toast.add(f),
    onLog: (f) => listeners.log.add(f),
  };
})();
