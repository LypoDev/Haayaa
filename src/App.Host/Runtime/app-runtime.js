/*
 * Haayaa — runtime injecté dans chaque widget avant ses propres scripts.
 * Il définit window.app (API filtrée par permissions, vérifiées côté hôte),
 * applique le thème (data-theme, variables CSS) et affiche le cadre du mode édition.
 */
(() => {
  'use strict';
  if (window.top !== window || window.app) return;
  const webview = window.chrome && window.chrome.webview;
  if (!webview) return;

  const INIT = /*__HAAYAA_INIT__*/null || {};
  let state = INIT;
  const pending = new Map();
  const listeners = new Map();
  let seq = 0;

  // ------------------------------------------------------------------ Transport

  const call = (method, params) => new Promise((resolve, reject) => {
    const id = ++seq;
    pending.set(id, { resolve, reject });
    try {
      webview.postMessage({ id, method, params: params === undefined ? null : params });
    } catch (err) {
      pending.delete(id);
      reject(err);
    }
  });

  const emit = (name, data) => {
    const set = listeners.get(name);
    if (!set) return;
    for (const cb of Array.from(set)) {
      try { cb(data); } catch (err) { console.error('[app] erreur dans un écouteur « ' + name + ' »', err); }
    }
  };

  const off = (name, cb) => {
    const set = listeners.get(name);
    if (set) set.delete(cb);
  };

  const on = (name, cb) => {
    if (typeof cb !== 'function') throw new TypeError('app.on : la fonction de rappel est obligatoire');
    let set = listeners.get(name);
    if (!set) listeners.set(name, (set = new Set()));
    set.add(cb);
    return () => off(name, cb);
  };

  webview.addEventListener('message', (ev) => {
    const msg = ev.data;
    if (!msg || typeof msg !== 'object') return;
    if (typeof msg.id === 'number') {
      const p = pending.get(msg.id);
      if (!p) return;
      pending.delete(msg.id);
      if (msg.error) {
        const err = new Error(msg.error.message || msg.error.code || 'Erreur');
        err.code = msg.error.code;
        p.reject(err);
      } else {
        p.resolve(msg.result);
      }
      return;
    }
    if (typeof msg.event === 'string') {
      if (msg.event === 'host.state') applyState(msg.data || {});
      else if (msg.event === 'host.geometry') applyGeometry(msg.data || {});
      else emit(msg.event, msg.data);
    }
  });

  // Mise à jour légère pendant un déplacement : taille et position du fond flouté.
  function applyGeometry(g) {
    const sizeChanged = !state.size || state.size.width !== g.width || state.size.height !== g.height;
    state = Object.assign({}, state, { size: { width: g.width, height: g.height } });
    if (state.backdrop) state.backdrop = Object.assign({}, state.backdrop, { x: g.x, y: g.y });
    applyVisuals();
    if (sizeChanged) emit('resize', snapshot().size);
  }

  // ------------------------------------------------------------------ État, thème, fond

  const snapshot = () => JSON.parse(JSON.stringify(state));

  function applyState(next) {
    const before = { theme: JSON.stringify(state.theme), edit: !!state.editMode, size: JSON.stringify(state.size) };
    state = Object.assign({}, state, next);
    applyVisuals();
    emit('state', snapshot());
    if (before.theme !== JSON.stringify(state.theme)) emit('theme', snapshot().theme);
    if (before.edit !== !!state.editMode) emit('editmode', !!state.editMode);
    if (before.size !== JSON.stringify(state.size)) emit('resize', snapshot().size);
  }

  function applyVisuals() {
    const el = document.documentElement;
    if (!el) return;
    const t = state.theme || {};
    el.dataset.theme = t.mode === 'light' ? 'light' : 'dark';
    el.dataset.appEdit = state.editMode ? 'true' : 'false';
    el.dataset.appBlur = t.blur ? 'true' : 'false';
    el.dataset.appShadow = t.shadow === false ? 'false' : 'true';
    const st = el.style;
    const set = (k, v) => (v === undefined || v === null || v === '') ? st.removeProperty(k) : st.setProperty(k, String(v));
    set('--app-accent', t.accent);
    set('--app-accent-text', t.accentText);
    set('--app-tint', t.tint);
    set('--app-text', t.text);
    set('--app-text-muted', t.textMuted);
    set('--app-card-opacity', t.cardOpacity);
    set('--app-radius', typeof t.radius === 'number' ? t.radius + 'px' : null);
    const palette = Array.isArray(t.palette) ? t.palette : [];
    for (let i = 0; i < 6; i++) set('--app-palette-' + i, palette[i]);
    const b = state.backdrop;
    if (b && b.url) {
      set('--app-backdrop-image', 'url("' + b.url + '")');
      set('--app-backdrop-size', b.width + 'px ' + b.height + 'px');
      set('--app-backdrop-position', (-b.x) + 'px ' + (-b.y) + 'px');
    } else {
      set('--app-backdrop-image', 'none');
      set('--app-backdrop-size', null);
      set('--app-backdrop-position', null);
    }
    updateEditOverlay();
  }

  // ------------------------------------------------------------------ Mode édition (cadre isolé dans un shadow DOM fermé)

  let overlay = null;
  let overlayRoot = null;

  function updateEditOverlay() {
    const el = document.documentElement;
    if (!el) return;
    if (!state.editMode) {
      if (overlay) overlay.style.display = 'none';
      return;
    }
    if (!overlay) createOverlay();
    if (!overlay.isConnected) el.appendChild(overlay);
    overlay.style.display = 'block';
    const w = state.widget || {};
    overlayRoot.querySelector('.name').textContent = w.name || '';
    const s = state.size || {};
    overlayRoot.querySelector('.size').textContent = s.width && s.height ? Math.round(s.width) + ' × ' + Math.round(s.height) : '';
    overlayRoot.querySelector('.grip').style.display = w.resizable === false ? 'none' : 'block';
  }

  function createOverlay() {
    overlay = document.createElement('haayaa-edit-overlay');
    overlay.style.cssText = 'all:initial;position:fixed;inset:0;z-index:2147483647;display:block;';
    overlayRoot = overlay.attachShadow({ mode: 'closed' });
    overlayRoot.innerHTML = `
      <style>
        .frame { position: fixed; inset: 0; box-sizing: border-box; cursor: move; user-select: none;
                 border: 2px dashed var(--app-accent, #7c8cff); border-radius: var(--app-radius, 14px);
                 background: color-mix(in srgb, var(--app-accent, #7c8cff) 14%, transparent);
                 font: 600 12px "Segoe UI Variable Text", "Segoe UI", system-ui, sans-serif; }
        .bar { position: absolute; top: 6px; left: 8px; right: 6px; display: flex; align-items: center; gap: 6px; pointer-events: none; }
        .name { flex: 0 1 auto; min-width: 0; color: #fff; background: rgba(0,0,0,.45); padding: 3px 9px; border-radius: 999px;
                white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
        .spacer { flex: 1; }
        .del { pointer-events: auto; flex: none; width: 26px; height: 26px; border-radius: 50%; border: 0; cursor: pointer;
               background: #e5484d; color: #fff; font: 700 13px "Segoe UI", sans-serif; box-shadow: 0 2px 8px rgba(0,0,0,.35); }
        .del:hover { background: #ff5c61; transform: scale(1.06); }
        .size { position: absolute; left: 8px; bottom: 6px; color: #fff; background: rgba(0,0,0,.45); padding: 2px 8px;
                border-radius: 999px; font-weight: 500; font-size: 11px; pointer-events: none; }
        .size:empty { display: none; }
        .grip { position: absolute; right: 0; bottom: 0; width: 22px; height: 22px; cursor: nwse-resize;
                border-bottom-right-radius: var(--app-radius, 14px);
                background: linear-gradient(135deg, transparent 0 52%, var(--app-accent, #7c8cff) 52% 100%); }
      </style>
      <div class="frame">
        <div class="bar"><span class="name"></span><span class="spacer"></span>
          <button class="del" title="Retirer ce widget" aria-label="Retirer ce widget">✕</button></div>
        <div class="size"></div>
        <div class="grip" title="Redimensionner"></div>
      </div>`;
    const frame = overlayRoot.querySelector('.frame');
    frame.addEventListener('pointerdown', (ev) => {
      if (ev.button !== 0) return;
      const target = ev.composedPath()[0];
      if (target && target.classList && target.classList.contains('del')) return;
      ev.preventDefault();
      const mode = target && target.classList && target.classList.contains('grip') ? 'resize' : 'move';
      call('host.edit.begin', { mode }).catch(() => {});
    });
    frame.addEventListener('contextmenu', (ev) => ev.stopPropagation(), true);
    overlayRoot.querySelector('.del').addEventListener('click', (ev) => {
      ev.preventDefault();
      ev.stopPropagation();
      call('host.edit.remove').catch(() => {});
    });
  }

  // ------------------------------------------------------------------ Abonnements (système, multimédia, agendas, lumières)

  const subscriptions = Object.create(null);

  function subscribe(kind, eventName, cb, onError) {
    if (typeof cb !== 'function') throw new TypeError('subscribe : la fonction de rappel est obligatoire');
    const remove = on(eventName, cb);
    subscriptions[kind] = (subscriptions[kind] || 0) + 1;
    if (subscriptions[kind] === 1) {
      call(kind + '.subscribe').catch((err) => {
        subscriptions[kind] = 0;
        remove();
        if (typeof onError === 'function') onError(err); else console.warn('[app] abonnement « ' + kind + ' » refusé :', err.message);
      });
    }
    let active = true;
    return () => {
      if (!active) return;
      active = false;
      remove();
      subscriptions[kind] = Math.max(0, (subscriptions[kind] || 1) - 1);
      if (subscriptions[kind] === 0) call(kind + '.unsubscribe').catch(() => {});
    };
  }

  // ------------------------------------------------------------------ API publique

  const freeze = Object.freeze;
  let readyResolve;
  const readyPromise = new Promise((r) => { readyResolve = r; });

  const app = freeze({
    /** Version de l'application hôte. */
    get version() { return state.appVersion; },
    /** Promesse résolue quand l'état initial a été reçu. */
    get ready() { return readyPromise; },
    /** Informations sur le widget : id, instanceId, name, version, resizable. */
    get widget() { return freeze(Object.assign({}, state.widget)); },
    /** Copie de l'état courant (thème, fond, mode édition, taille…). */
    get state() { return snapshot(); },
    /** Vrai en mode édition. */
    get editMode() { return !!state.editMode; },
    /** Paramètres régionaux (ex. « fr-FR »). */
    get locale() { return state.locale || navigator.language; },

    on, off,

    permissions: freeze({
      /** Vrai si la permission est demandée et accordée (information ; l'hôte vérifie chaque appel). */
      has: (p) => Array.isArray(state.permissions) && state.permissions.includes(p),
      get granted() { return Array.isArray(state.permissions) ? state.permissions.slice() : []; },
      list: () => call('permissions.list'),
    }),

    system: freeze({
      /** Instantané : cpu, memory, gpu, disks, diskIo, network, battery (permission system.read). */
      get: () => call('system.get'),
      /** Mise à jour chaque seconde. Renvoie une fonction de désabonnement. */
      subscribe: (cb, onError) => subscribe('system', 'system.update', cb, onError),
    }),

    storage: freeze({
      get: (key, fallback) => call('storage.get', { key: String(key) }).then((v) => (v === null || v === undefined ? fallback : v)),
      set: (key, value) => call('storage.set', { key: String(key), value: value === undefined ? null : value }),
      remove: (key) => call('storage.remove', { key: String(key) }),
      keys: () => call('storage.keys'),
      getAll: () => call('storage.getAll'),
      clear: () => call('storage.clear'),
    }),

    theme: freeze({
      /** « dark » ou « light » (toujours disponible). */
      get mode() { return (state.theme && state.theme.mode) || 'dark'; },
      /** Thème appliqué (couleurs d'accent, teinte…). */
      get current() { return snapshot().theme || {}; },
      /** Palette extraite du fond d'écran (permission theme.read). */
      get: () => call('theme.get'),
      onChange: (cb) => on('theme', cb),
    }),

    notifications: freeze({
      show: (options) => call('notifications.show', options || {}),
      /** Programme une notification (fiable même si la page est mise en veille). */
      schedule: (options) => call('notifications.schedule', options || {}),
      cancel: (id) => call('notifications.cancel', { id: String(id) }),
    }),

    media: freeze({
      get: () => call('media.get'),
      /** action : playPause | play | pause | next | previous | stop */
      control: (action) => call('media.control', { action: String(action) }),
      subscribe: (cb, onError) => subscribe('media', 'media.update', cb, onError),
    }),

    calendars: freeze({
      /** Agendas ajoutés dans Haayaa : id, name, color, visible, events, updated, error (permission calendars.read). */
      list: () => call('calendars.list'),
      /** Événements entre deux dates locales (« 2026-12-01 », fin exclue, 400 jours au plus), triés. */
      events: (from, to) => call('calendars.events', { from: localDate(from), to: localDate(to) }),
      /** Appelé quand un agenda est ajouté, retiré ou actualisé (reçoit la liste des agendas). */
      subscribe: (cb, onError) => subscribe('calendars', 'calendars.update', cb, onError),
      /** Ouvre Réglages › Agendas, où l'utilisateur ajoute un lien iCal ou un fichier .ics. */
      manage: () => call('calendars.manage'),
    }),

    hue: freeze({
      /**
       * État des lumières (permission hue) : { sync: { status, mode, intensity, brightness }, bridge: { status, rooms } }.
       * Une partie manque tant qu'elle est inconnue.
       */
      get: () => call('hue.get'),
      /** Haayaa n'est relié au pont et à Hue Sync que pendant un abonnement : les commandes en demandent un. */
      subscribe: (cb, onError) => subscribe('hue', 'hue.update', cb, onError),

      /** Allume, éteint ou règle une pièce : { on, brightness } (de 0 à 100), l'un ou l'autre ou les deux. */
      setLights: (room, change) => call('hue.setLights', Object.assign({ room: String(room) }, change)),
      recallScene: (scene) => call('hue.recallScene', { scene: String(scene) }),
      /** Associe Haayaa au pont : l'utilisateur a une minute pour appuyer sur son bouton (suivre bridge.status). */
      link: () => call('hue.link'),
      cancelLink: () => call('hue.cancelLink'),
      /** Oublie le pont. */
      unlink: () => call('hue.unlink'),

      /** Démarre la synchronisation, ou change de mode si elle est en cours. mode : video | games | music (le dernier par défaut). */
      start: (mode) => call('hue.start', mode === undefined || mode === null ? {} : { mode: String(mode) }),
      stop: () => call('hue.stop'),
      /** intensity : subtle | moderate | high | extreme (pendant la synchronisation) */
      setIntensity: (intensity) => call('hue.setIntensity', { intensity: String(intensity) }),
      /** De 0 à 100. */
      setBrightness: (brightness) => call('hue.setBrightness', { brightness: Number(brightness) }),
      /** Affiche l'application Hue Sync (au plus une fois toutes les 2 secondes). */
      open: () => call('hue.open'),
    }),

    /** Écrit dans le journal de l'application. */
    log: (...args) => call('log', { level: 'info', message: args.map((a) => (typeof a === 'string' ? a : safeJson(a))).join(' ') }).catch(() => {}),
  });

  function safeJson(v) {
    try { return JSON.stringify(v); } catch { return String(v); }
  }

  /** Date locale « 2026-12-01 » (accepte aussi un objet Date). */
  function localDate(v) {
    if (v instanceof Date && !isNaN(v)) {
      return v.getFullYear() + '-' + String(v.getMonth() + 1).padStart(2, '0') + '-' + String(v.getDate()).padStart(2, '0');
    }
    return String(v);
  }

  Object.defineProperty(window, 'app', { value: app, writable: false, configurable: false, enumerable: true });

  // Erreurs JavaScript non gérées → journal de l'hôte (limité).
  let reported = 0;
  window.addEventListener('error', (e) => {
    if (reported++ < 20) call('log', { level: 'error', message: (e.message || 'Erreur') + ' @ ' + (e.filename || '') + ':' + (e.lineno || 0) }).catch(() => {});
  });
  window.addEventListener('unhandledrejection', (e) => {
    if (reported++ < 20) call('log', { level: 'warn', message: 'Promesse rejetée : ' + ((e.reason && e.reason.message) || String(e.reason)) }).catch(() => {});
  });

  // Application du thème au plus tôt (avant le premier rendu), puis synchronisation avec l'hôte.
  if (document.documentElement) {
    applyVisuals();
  } else {
    const mo = new MutationObserver(() => {
      if (document.documentElement) {
        mo.disconnect();
        applyVisuals();
      }
    });
    mo.observe(document, { childList: true });
  }

  const start = () => {
    applyVisuals();
    call('host.ready').then((s) => {
      if (s && typeof s === 'object') applyState(s);
      readyResolve(app);
    }).catch(() => readyResolve(app));
  };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start, { once: true });
  else start();
})();
