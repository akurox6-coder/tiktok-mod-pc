'use strict';

(() => {
  const icons = window.TT_ICONS || {};
  const api = window.ttV3;
  const $ = (id) => document.getElementById(id);

  function hydrate(root = document) {
    root.querySelectorAll('[data-icon]').forEach((el) => {
      const k = el.getAttribute('data-icon');
      if (icons[k] && !el.firstElementChild) el.innerHTML = icons[k];
    });
  }
  hydrate();

  const params = new URLSearchParams(location.search);
  const rawMode = params.get('mode');
  const mode = rawMode === 'drawer' ? 'drawer' : (rawMode === 'wait' ? 'wait' : 'bar');
  document.body.className = 'mode-' + mode;

  let logFilter = 'all';
  const allLogs = [];

  let toastTimer = null;
  function showToast(text, kind = 'info') {
    const el = $('topbar-toast');
    if (!el) return;
    el.textContent = text;
    el.className = 'toast ' + kind;
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => el.classList.add('hidden'), 3600);
  }

  function appendLogDom(entry) {
    const box = $('logs-box');
    if (!box) return;
    const lvl = (entry.level || 'info').toLowerCase();
    if (logFilter !== 'all' && lvl !== logFilter) return;
    const div = document.createElement('div');
    div.className = 'log-line ' + lvl;
    const ts = new Date().toTimeString().slice(0, 8);
    div.textContent = `[${ts}] [${entry.scope || 'app'}] ${entry.message || ''}`;
    box.appendChild(div);
    while (box.childElementCount > 280) box.firstChild.remove();
    box.scrollTop = box.scrollHeight;
  }

  function addLog(entry) {
    if (!entry) return;
    allLogs.push(entry);
    if (allLogs.length > 350) allLogs.shift();
    appendLogDom(entry);
  }

  function rerenderLogs() {
    const box = $('logs-box');
    if (!box) return;
    box.innerHTML = '';
    allLogs.forEach(appendLogDom);
  }

  function pluralNodes(n) {
    const a = Math.abs(n || 0) % 100, b = a % 10;
    if (a > 10 && a < 20) return `${n} узлов`;
    if (b > 1 && b < 5) return `${n} узла`;
    if (b === 1) return `${n} узел`;
    return `${n} узлов`;
  }

  function latClass(ms) {
    if (!ms || ms <= 0) return '';
    if (ms < 1800) return '';
    if (ms < 3800) return 'mid';
    return 'slow';
  }

  function tierClass(cc) {
    const u = String(cc || '').toUpperCase();
    if (['KZ', 'BY', 'MD', 'LV', 'LT', 'EE', 'AM', 'GE', 'AZ', 'UA'].includes(u)) return 't1';
    if (['DE', 'NL', 'PL', 'FI', 'SE', 'NO', 'CZ', 'AT', 'CH', 'FR', 'GB', 'IT', 'ES', 'TR', 'BG', 'RO'].includes(u)) return 't2';
    return '';
  }

  function setWaitRing(val) {
    const r = $('wait-ring');
    if (!r) return;
    const v = Math.max(8, Math.min(100, Math.round(val)));
    r.setAttribute('value', String(v));
    r.style.setProperty('--value', String(v));
  }

  function render(s) {
    if (!s) return;
    const p = s.proxy || {};
    const v = s.vpn || {};
    const c = s.config || {};
    const app = s.app || {};
    const nav = s.nav || {};
    const isVpn = p.mode === 'vpn';

    document.body.dataset.theme = c.theme || 'aurora';

    if (mode === 'wait') {
      $('wait-mode-pill').textContent = isVpn ? 'VPN · Xray-core' : (p.mode === 'proxy' ? 'Top-5 прокси' : 'Умный режим');
      if (isVpn) {
        if (v.connected && v.activeNode) {
          $('wait-title').textContent = `Подключено (${v.activeNode.country || 'VPN'})`;
          $('wait-sub').textContent = 'Открываю свежую ленту TikTok...';
          $('wait-step-pill').textContent = `${v.activeNode.latencyMs || 0} мс`;
          setWaitRing(100);
        } else {
          const pct = v.scanTotal > 0 ? 15 + (v.scanChecked / v.scanTotal) * 75 : 30;
          setWaitRing(pct);
          $('wait-title').textContent = v.lastError ? 'Повторный поиск VPN...' : 'Подключаю VPN (Фарватер)...';
          $('wait-sub').textContent = v.lastError || 'Проверяем VLESS / VMess / Trojan / SS узлы с GitHub (без RU и US).';
          $('wait-step-pill').textContent = v.phase === 'subscriptions' ? 'Подписки...' : (v.phase === 'tcp-probe' ? `TCP ${v.scanChecked}/${v.scanTotal}` : (v.phase === 'xray-probe' ? `Xray ${v.scanChecked}/${v.scanTotal}` : 'Запуск...'));
        }
        $('btn-wait-vpn').classList.add('hidden');
      } else {
        setWaitRing(p.activeProxy ? 100 : (p.scanning ? 58 : 28));
        $('wait-title').textContent = p.activeProxy ? `Готово (${p.activeProxy.country})` : 'Подключаю Top-5 прокси...';
        $('wait-sub').textContent = 'Защищаем первый запрос TikTok, чтобы лента была свежей и без старого RU IP.';
        $('wait-step-pill').textContent = p.scanning ? 'Поиск Top-5...' : (p.activeProxy ? `${p.activeProxy.latencyMs || 0} мс` : 'Проверка кэша...');
        $('btn-wait-vpn').classList.remove('hidden');
      }
      return;
    }

    if (mode === 'bar') {
      $('btn-back').disabled = !nav.canGoBack;
      $('btn-forward').disabled = !nav.canGoForward;
      $('btn-pin').classList.toggle('active', Boolean(c.alwaysOnTop));
      $('btn-drawer').classList.toggle('active', Boolean(app.drawerOpen));
      $('mute-ico').innerHTML = icons[app.muted ? 'volume-x' : 'volume-2'] || '';
      const svBtn = $('btn-save-video');
      const svTxt = $('save-video-txt');
      if (svBtn && svTxt) {
        svBtn.disabled = Boolean(app.savingVideo);
        svTxt.textContent = app.savingVideo ? 'HD...' : 'MP4 HD';
      }

      const pill = $('proxy-pill');
      pill.classList.remove('status-ok', 'status-direct', 'status-warn', 'status-vpn');
      if (isVpn) {
        if (v.connected && v.activeNode) {
          pill.classList.add('status-vpn');
          $('pill-text').textContent = `VPN · ${v.activeNode.country || 'OK'} · ${v.activeNode.latencyMs || 0} мс`;
        } else {
          pill.classList.add('status-warn');
          $('pill-text').textContent = v.scanning || v.connecting ? 'VPN поиск...' : 'VPN ожидание';
        }
      } else if (p.mode === 'direct' || (p.mode === 'auto' && p.usingDirectFastPath)) {
        pill.classList.add('status-direct');
        $('pill-text').textContent = p.directTikTokRegion ? `${p.directTikTokRegion} · Прямо` : 'Прямо';
      } else if (p.activeProxy) {
        pill.classList.add(p.scanning ? 'status-warn' : 'status-ok');
        $('pill-text').textContent = `${p.activeProxy.country} · ${p.activeProxy.latencyMs != null ? p.activeProxy.latencyMs + ' мс' : '...'}`;
      } else {
        pill.classList.add('status-warn');
        $('pill-text').textContent = 'Поиск...';
      }
      return;
    }

    // DRAWER
    document.querySelectorAll('.swatch').forEach((sw) => sw.classList.toggle('active', sw.dataset.theme === (c.theme || 'aurora')));
    document.querySelectorAll('.seg-btn').forEach((b) => b.classList.toggle('active', b.dataset.mode === p.mode));
    $('vpn-box').classList.toggle('hidden', !isVpn);
    $('custom-box').classList.toggle('hidden', p.mode !== 'custom');
    $('top5-box').classList.toggle('hidden', isVpn || p.mode === 'custom' || p.mode === 'direct');
    $('active-kicker').textContent = isVpn ? 'Активный VPN' : 'Активный прокси';

    const av = $('active-avatar');
    const lb = $('active-lat');
    lb.className = 'lat-badge';
    if (isVpn) {
      if (v.connected && v.activeNode) {
        const cc = String(v.activeNode.country || 'VPN').toUpperCase();
        av.textContent = cc;
        av.className = 'iso-avatar vpn';
        $('active-title').textContent = `${cc} · ${String(v.activeNode.protocol || '').toUpperCase()}`;
        $('active-sub').textContent = v.activeNode.name || `${v.activeNode.address}:${v.activeNode.port}`;
        lb.textContent = v.activeNode.latencyMs ? `${v.activeNode.latencyMs} мс` : 'VPN';
        if (v.activeNode.latencyMs) lb.classList.add(latClass(v.activeNode.latencyMs));
      } else {
        av.textContent = 'VPN';
        av.className = 'iso-avatar vpn';
        $('active-title').textContent = v.scanning || v.connecting ? 'Поиск VPN-узлов...' : 'VPN не подключён';
        $('active-sub').textContent = v.lastError || (v.phase === 'xray-probe' ? `Xray ${v.scanChecked}/${v.scanTotal}` : '7 подписок farvater-app/farvater');
        lb.textContent = '…';
      }
      $('vpn-meta').textContent = pluralNodes(v.verifiedCount || 0);
      const vl = $('vpn-list');
      vl.innerHTML = '';
      if (!(v.nodes || []).length) {
        const em = document.createElement('div'); em.className = 'empty-note'; em.textContent = 'Нажмите «Обновить» для поиска узлов.'; vl.appendChild(em);
      }
      (v.nodes || []).forEach((item) => {
        const cc = String(item.country || '??').toUpperCase();
        const row = document.createElement('div');
        row.className = 'proxy-item' + (item.isActive ? ' active' : '');
        row.innerHTML = `<span class="mini-iso ${tierClass(cc)}"></span><div class="proxy-info"><strong></strong><span></span></div><span class="proxy-ms ${latClass(item.latencyMs)}"></span>`;
        row.querySelector('.mini-iso').textContent = cc;
        row.querySelector('strong').textContent = `${String(item.protocol || '').toUpperCase()} / ${item.security || 'none'}`;
        row.querySelector('span.proxy-info > span, .proxy-info span').textContent = item.name || `${item.address}:${item.port}`;
        row.querySelector('.proxy-ms').textContent = item.latencyMs ? `${item.latencyMs} мс` : '—';
        row.addEventListener('click', () => api.invoke('vpn:select', item.id).catch(() => {}));
        vl.appendChild(row);
      });
      $('btn-open-farvater').classList.toggle('hidden', !app.farvaterInstalled);
    } else if (p.mode === 'direct' || (p.mode === 'auto' && p.usingDirectFastPath)) {
      av.textContent = p.directTikTokRegion || 'OK';
      av.className = 'iso-avatar t2';
      $('active-title').textContent = p.directTikTokRegion ? `Прямо (${p.directTikTokRegion})` : 'Прямое подключение';
      $('active-sub').textContent = 'Без прокси (или твой личный VPN)';
      lb.textContent = 'FAST';
    } else if (p.activeProxy) {
      const cc = String(p.activeProxy.country || '??').toUpperCase();
      av.textContent = cc;
      av.className = 'iso-avatar ' + tierClass(cc);
      $('active-title').textContent = `${cc} · ${String(p.activeProxy.protocol || '').toUpperCase()}`;
      $('active-sub').textContent = p.activeProxy.host ? `${p.activeProxy.host}:${p.activeProxy.port}` : 'Активно';
      lb.textContent = p.activeProxy.latencyMs != null ? `${p.activeProxy.latencyMs} мс` : '—';
      if (p.activeProxy.latencyMs != null) lb.classList.add(latClass(p.activeProxy.latencyMs));
    } else {
      av.textContent = '…';
      av.className = 'iso-avatar';
      $('active-title').textContent = 'Поиск прокси...';
      $('active-sub').textContent = '18 источников GitHub/jsDelivr';
      lb.textContent = '…';
    }

    $('pool-meta').textContent = `${p.reserveCount || 0} резерв`;
    const list = $('top5-list');
    list.innerHTML = '';
    if (!(p.top || []).length) {
      const em = document.createElement('div'); em.className = 'empty-note'; em.textContent = 'Идёт поиск быстрых non-RU/US прокси...'; list.appendChild(em);
    }
    (p.top || []).forEach((item) => {
      const cc = String(item.country || '??').toUpperCase();
      const row = document.createElement('div');
      row.className = 'proxy-item' + (item.isActive ? ' active' : '');
      row.innerHTML = `<span class="mini-iso ${tierClass(cc)}"></span><div class="proxy-info"><strong></strong><span></span></div><span class="proxy-ms ${latClass(item.latencyMs)}"></span><button type="button" class="ban-btn" title="Исключить">✕</button>`;
      row.querySelector('.mini-iso').textContent = cc;
      row.querySelector('strong').textContent = `${cc} · ${String(item.protocol || '').toUpperCase()}`;
      row.querySelector('.proxy-info span').textContent = `${item.host}:${item.port}`;
      row.querySelector('.proxy-ms').textContent = item.latencyMs != null ? `${item.latencyMs} мс` : '—';
      row.addEventListener('click', (ev) => {
        if (ev.target.classList.contains('ban-btn')) return;
        api.invoke('proxy:select', item.id).catch(() => {});
      });
      row.querySelector('.ban-btn').addEventListener('click', () => api.invoke('proxy:ban', item.id).catch(() => {}));
      list.appendChild(row);
    });

    $('sel-preset').value = c.feedPreset || 'ru-global';
    $('tg-nous').checked = c.excludeUS !== false;
    $('tg-ru').checked = Boolean(c.preferRussianLanguage);
    $('tg-failover').checked = Boolean(c.autoFailover);
    $('tg-sticky').checked = Boolean(c.stickyCountry);
    if (document.activeElement !== $('inp-excluded')) $('inp-excluded').value = (c.excludedCountries || []).join(', ');
    $('tg-autoscroll').checked = Boolean(c.autoScroll);
    const ab = s.adblock || {};
    const abOn = c.adBlockEnabled !== false;
    $('tg-adblock').checked = abOn;
    const ubolPill = $('ubol-pill');
    if (ubolPill) {
      ubolPill.textContent = !ab.available ? 'Фолбэк' : (ab.enabled ? 'Вкл' : 'Выкл');
    }
    const ubolNote = $('ubol-note');
    if (ubolNote) {
      if (ab.available && ab.enabled) {
        ubolNote.textContent = `Активно · ${ab.name || 'uBlock Origin Lite'} (пропущено рекламы: ${app.skippedAdsCount || 0})`;
      } else if (ab.available && !ab.enabled) {
        ubolNote.textContent = 'Расширение выключено — реклама показана';
      } else if (ab.error) {
        ubolNote.textContent = `Сетевой фильтр · ${ab.error}`;
      } else {
        ubolNote.textContent = 'Блокировка рекламы в WebView2 (MV3)';
      }
    }
    $('btn-ubol-settings').disabled = !ab.available;

    const liveMode = c.liveSkipMode || 'skip';
    document.querySelectorAll('.live-seg-btn').forEach((b) => b.classList.toggle('active', b.dataset.live === liveMode));
    const lsp = $('live-skip-pill');
    if (lsp) lsp.textContent = `${app.skippedLiveCount || 0} пропущено`;
    const lmn = $('live-mode-note');
    if (lmn) {
      lmn.textContent = liveMode === 'skip'
        ? 'Стримы скрываются и автоматически пропускаются с выключенным звуком.'
        : (liveMode === 'hide' ? 'Кнопки и карточки LIVE скрыты без автопрокрутки.' : 'LIVE-стримы отображаются как в обычном TikTok.');
    }
    $('tg-clean').checked = Boolean(c.cleanLayout);
    $('tg-pausemin').checked = Boolean(c.pauseOnMinimize);
    $('tg-pin').checked = Boolean(c.alwaysOnTop);
    $('tg-tray').checked = Boolean(c.minimizeToTray);
    $('tg-mute').checked = Boolean(c.startMuted);
  }

  // Bindings
  if (mode === 'wait') {
    $('btn-wait-drawer').addEventListener('click', () => api.invoke('drawer:toggle', true));
    $('btn-wait-vpn').addEventListener('click', () => api.invoke('proxy:set-mode', 'vpn'));
  } else if (mode === 'bar') {
    $('btn-back').addEventListener('click', () => api.invoke('nav:action', 'back'));
    $('btn-forward').addEventListener('click', () => api.invoke('nav:action', 'forward'));
    $('btn-reload').addEventListener('click', () => api.invoke('nav:action', 'reload'));
    $('btn-home').addEventListener('click', () => api.invoke('nav:action', 'home'));
    $('btn-save-video').addEventListener('click', () => api.invoke('video:save'));
    $('proxy-pill').addEventListener('click', () => api.invoke('drawer:toggle'));
    $('btn-next-proxy').addEventListener('click', () => api.invoke('proxy:next'));
    $('btn-mute').addEventListener('click', () => api.invoke('window:action', 'toggle-mute'));
    $('btn-pin').addEventListener('click', () => api.invoke('window:action', 'toggle-pin'));
    $('btn-drawer').addEventListener('click', () => api.invoke('drawer:toggle'));
    $('btn-win-min').addEventListener('click', () => api.invoke('window:action', 'minimize'));
    $('btn-win-max').addEventListener('click', () => api.invoke('window:action', 'maximize'));
    $('btn-win-close').addEventListener('click', () => api.invoke('window:action', 'close'));
  } else {
    document.querySelectorAll('.tab-btn').forEach((b) => b.addEventListener('click', () => {
      document.querySelectorAll('.tab-btn').forEach((x) => {
        const on = x === b;
        x.classList.toggle('active', on);
        x.setAttribute('aria-selected', on ? 'true' : 'false');
      });
      document.querySelectorAll('.tab-panel').forEach((p) => {
        const on = p.id === 'tab-' + b.dataset.tab;
        p.classList.toggle('active', on);
        p.hidden = !on;
      });
    }));
    $('btn-pause-bg').addEventListener('click', () => {
      const paused = document.body.classList.toggle('paused-bg');
      $('btn-pause-bg').innerHTML = icons[paused ? 'play' : 'pause'] || '';
    });
    $('btn-drawer-close').addEventListener('click', () => api.invoke('drawer:toggle', false));
    document.querySelectorAll('.seg-btn').forEach((b) => b.addEventListener('click', () => api.invoke('proxy:set-mode', b.dataset.mode)));
    $('dr-next').addEventListener('click', () => api.invoke('proxy:next'));
    $('dr-refresh').addEventListener('click', () => api.invoke('proxy:refresh'));
    $('btn-vpn-add').addEventListener('click', () => {
      const val = $('vpn-link-input').value.trim();
      if (!val) return;
      api.invoke('vpn:add-link', val).then(() => { $('vpn-link-input').value = ''; }).catch(() => {});
    });
    $('btn-open-farvater').addEventListener('click', () => api.invoke('vpn:open-app'));
    $('btn-save-custom').addEventListener('click', () => api.invoke('proxy:save-custom', $('custom-proxy-input').value.trim()).catch(() => {}));
    $('sel-preset').addEventListener('change', (e) => api.invoke('config:update', { feedPreset: e.target.value }));
    $('btn-apply-excluded').addEventListener('click', () => {
      const list = $('inp-excluded').value.split(',').map((s) => s.trim().toUpperCase()).filter(Boolean);
      api.invoke('config:update', { excludedCountries: list });
    });
    $('btn-vid-prev').addEventListener('click', () => api.invoke('video:step', -1));
    $('btn-vid-next').addEventListener('click', () => api.invoke('video:step', 1));
    document.querySelectorAll('.swatch').forEach((sw) => sw.addEventListener('click', () => {
      api.invoke('config:update', { theme: sw.dataset.theme });
    }));
    const bindChk = (id, key) => $(id).addEventListener('change', (e) => api.invoke('config:update', { [key]: e.target.checked }));
    bindChk('tg-nous', 'excludeUS');
    bindChk('tg-ru', 'preferRussianLanguage');
    bindChk('tg-failover', 'autoFailover');
    bindChk('tg-sticky', 'stickyCountry');
    bindChk('tg-autoscroll', 'autoScroll');
    bindChk('tg-adblock', 'adBlockEnabled');
    $('btn-ubol-settings').addEventListener('click', () => api.invoke('adblock:open-settings').catch(() => {}));
    document.querySelectorAll('.live-seg-btn').forEach((b) => b.addEventListener('click', () => {
      api.invoke('config:update', { liveSkipMode: b.dataset.live });
    }));
    bindChk('tg-clean', 'cleanLayout');
    bindChk('tg-pausemin', 'pauseOnMinimize');
    bindChk('tg-pin', 'alwaysOnTop');
    bindChk('tg-tray', 'minimizeToTray');
    bindChk('tg-mute', 'startMuted');
    document.querySelectorAll('.chip-btn').forEach((c) => c.addEventListener('click', () => api.invoke('util:open-tiktok-path', c.dataset.path)));
    $('btn-reset-region').addEventListener('click', () => api.invoke('util:reset-region'));
    $('btn-open-dl').addEventListener('click', () => api.invoke('util:open-downloads-folder'));
    $('btn-open-data').addEventListener('click', () => api.invoke('util:open-data-folder'));
    $('btn-copy-logs').addEventListener('click', () => api.invoke('app:export-logs'));
    document.querySelectorAll('.lf-btn').forEach((b) => b.addEventListener('click', () => {
      logFilter = b.dataset.lvl;
      document.querySelectorAll('.lf-btn').forEach((x) => x.classList.toggle('active', x === b));
      rerenderLogs();
    }));
    api.invoke('app:get-logs').then((logs) => (logs || []).forEach(addLog)).catch(() => {});
  }

  api.onState(render);
  api.onToast((t) => { if (t && t.text) showToast(t.text, t.kind); });
  api.onLog(addLog);
  api.invoke('app:get-state').then(render).catch(() => {});
})();
