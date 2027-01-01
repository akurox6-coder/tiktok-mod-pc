'use strict';
(() => {
  const $ = (id) => document.getElementById(id);
  const wv = window.chrome && window.chrome.webview;
  let seq = 1;
  const pending = new Map();
  let installed = false;
  let appDisplayName = 'приложение';

  const FEAT_SVGS = [
    '<svg viewBox="0 0 24 24" width="14" height="14" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"/><line x1="9" y1="9" x2="15" y2="15"/><line x1="15" y1="9" x2="9" y2="15"/></svg>',
    '<svg viewBox="0 0 24 24" width="14" height="14" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><polyline points="23 4 23 10 17 10"/><path d="M20.49 15a9 9 0 1 1-2.12-9.36L23 10"/></svg>',
    '<svg viewBox="0 0 24 24" width="14" height="14" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="10"/><line x1="2" y1="12" x2="22" y2="12"/><path d="M12 2a15.3 15.3 0 0 1 4 10 15.3 15.3 0 0 1-4 10 15.3 15.3 0 0 1-4-10 15.3 15.3 0 0 1 4-10z"/></svg>',
    '<svg viewBox="0 0 24 24" width="14" height="14" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><polyline points="7 10 12 15 17 10"/><line x1="12" y1="15" x2="12" y2="3"/></svg>'
  ];

  const PAUSE_SVG = '<svg viewBox="0 0 24 24" width="13" height="13" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect x="6" y="4" width="4" height="16" rx="1"/><rect x="14" y="4" width="4" height="16" rx="1"/></svg>';
  const PLAY_SVG = '<svg viewBox="0 0 24 24" width="13" height="13" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><polygon points="6 4 20 12 6 20 6 4"/></svg>';

  function invoke(ch, payload) {
    return new Promise((resolve, reject) => {
      const id = seq++;
      pending.set(id, { resolve, reject });
      wv.postMessage({ type: 'invoke', id, channel: ch, payload });
    });
  }

  function setProgress(step, pct, msg) {
    const v = Math.max(0, Math.min(100, Math.round(pct)));
    const ring = $('ring');
    ring.setAttribute('value', String(v));
    ring.setAttribute('aria-valuetext', v + '%');
    ring.style.setProperty('--value', String(v));
    $('ring-pct').textContent = v + '%';
    $('status-pct').textContent = v + '%';
    const bp = $('bar-prog');
    bp.setAttribute('value', String(v));
    bp.value = v;
    const sm = $('status-msg');
    sm.textContent = msg || '';
    sm.className = 'status-msg' + (v >= 100 ? ' ok' : '');
    document.querySelectorAll('.step').forEach((el) => {
      const n = Number(el.dataset.s);
      el.classList.toggle('done', n < step || v >= 100);
      el.classList.toggle('active', n === step && v < 100);
    });
  }

  function renderFeatures(list) {
    const grid = $('features-grid');
    if (!grid) return;
    if (!Array.isArray(list) || list.length === 0) {
      grid.classList.add('hidden');
      return;
    }
    grid.innerHTML = '';
    list.slice(0, 4).forEach((text, i) => {
      const card = document.createElement('div');
      card.className = 'feat-card';
      const ico = document.createElement('span');
      ico.className = 'feat-ico';
      ico.setAttribute('aria-hidden', 'true');
      ico.innerHTML = FEAT_SVGS[i % FEAT_SVGS.length];
      const lbl = document.createElement('span');
      lbl.textContent = String(text || '');
      card.appendChild(ico);
      card.appendChild(lbl);
      grid.appendChild(card);
    });
    grid.classList.remove('hidden');
  }

  wv.addEventListener('message', (ev) => {
    const m = ev.data;
    if (!m) return;
    if (m.type === 'reply' && pending.has(m.id)) {
      const p = pending.get(m.id);
      pending.delete(m.id);
      if (m.ok) p.resolve(m.result);
      else p.reject(new Error(m.error || 'Ошибка'));
    } else if (m.type === 'progress') {
      setProgress(m.step, m.pct, m.text);
    }
  });

  $('drag-bar').addEventListener('mousedown', (e) => {
    if (e.button !== 0 || e.target.closest('button')) return;
    wv.postMessage({ type: 'drag' });
  });
  $('btn-min').addEventListener('click', () => invoke('min'));
  $('btn-close').addEventListener('click', () => invoke('close'));
  $('btn-cancel').addEventListener('click', () => invoke('close'));
  $('btn-pause').addEventListener('click', () => {
    const paused = document.body.classList.toggle('paused');
    $('btn-pause').innerHTML = paused ? PLAY_SVG : PAUSE_SVG;
    $('btn-pause').setAttribute('aria-label', paused ? 'Запустить анимацию' : 'Пауза анимации');
  });
  $('btn-browse').addEventListener('click', () => invoke('browse').then((d) => { if (d) $('inp-dir').value = d; }));

  $('btn-go').addEventListener('click', () => {
    if (installed) {
      if ($('cb-launch').checked) invoke('launch');
      else invoke('close');
      return;
    }
    const targetDir = $('inp-dir').value.trim();
    $('btn-go').disabled = true;
    $('btn-browse').disabled = true;
    $('inp-dir').disabled = true;
    $('go-txt').textContent = 'Установка...';
    $('bar-prog').removeAttribute('value');
    invoke('install', {
      dir: targetDir,
      desktop: $('cb-desk').checked,
      startMenu: $('cb-sm').checked
    }).then(() => {
      installed = true;
      setProgress(4, 100, 'Готово! Всё успешно установлено.');
      $('opts-box').classList.add('hidden');
      $('done-path').textContent = targetDir;
      $('done-card').classList.remove('hidden');
      $('go-txt').textContent = $('cb-launch').checked ? ('Запустить ' + appDisplayName) : 'Готово';
      $('btn-go').classList.add('done');
      $('btn-go').disabled = false;
      $('btn-cancel').textContent = 'Закрыть';
    }).catch((err) => {
      $('bar-prog').setAttribute('value', '0');
      $('bar-prog').value = 0;
      $('status-msg').className = 'status-msg err';
      $('status-msg').textContent = 'Ошибка: ' + (err.message || err);
      $('btn-go').disabled = false;
      $('btn-browse').disabled = false;
      $('inp-dir').disabled = false;
      $('go-txt').textContent = 'Повторить';
    });
  });

  invoke('init').then((info) => {
    if (!info) return;
    appDisplayName = info.appName || 'приложение';
    document.documentElement.style.setProperty('--accent-a', info.accentA || '#25f4ee');
    document.documentElement.style.setProperty('--accent-b', info.accentB || '#fe2c55');
    $('top-title').textContent = 'Установка ' + appDisplayName;
    $('app-title').textContent = appDisplayName;
    $('app-sub').textContent = info.tagline || '';
    $('ver-chip').textContent = info.badge || ('v' + info.appVersion);
    $('inp-dir').value = info.targetDir || '';
    renderFeatures(info.features);
  }).catch(() => {});
})();
