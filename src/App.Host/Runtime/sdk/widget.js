/*
 * Haayaa — utilitaires communs des widgets intégrés (window.W).
 * Inclure avec : <script src="https://app.haayaa.example/sdk/widget.js"></script>
 * Dépend de window.app (injecté par l'hôte avant tout script de la page).
 */
(() => {
  'use strict';
  const app = window.app;

  // ------------------------------------------------------------------ DOM

  const $ = (sel, root = document) => root.querySelector(sel);
  const $$ = (sel, root = document) => Array.from(root.querySelectorAll(sel));

  /** Crée un élément : h('button', { class: 'btn', onclick: f, text: 'OK' }, enfant…) */
  function h(tag, props, ...children) {
    const el = document.createElement(tag);
    if (props) {
      for (const [k, v] of Object.entries(props)) {
        if (v === undefined || v === null || v === false) continue;
        if (k === 'class') el.className = v;
        else if (k === 'text') el.textContent = v;
        else if (k === 'html') el.innerHTML = v;
        else if (k === 'style' && typeof v === 'object') Object.assign(el.style, v);
        else if (k === 'dataset') Object.assign(el.dataset, v);
        else if (k.startsWith('on') && typeof v === 'function') el.addEventListener(k.slice(2), v);
        else if (v === true) el.setAttribute(k, '');
        else el.setAttribute(k, v);
      }
    }
    for (const c of children.flat()) {
      if (c === null || c === undefined || c === false) continue;
      el.append(c instanceof Node ? c : document.createTextNode(String(c)));
    }
    return el;
  }

  // ------------------------------------------------------------------ Icônes (SVG en ligne, trait 1.8)

  const P = {
    gear: '<circle cx="12" cy="12" r="3"/><path d="M19.4 15a1.7 1.7 0 0 0 .3 1.8l.1.1a2 2 0 1 1-2.8 2.8l-.1-.1a1.7 1.7 0 0 0-1.8-.3 1.7 1.7 0 0 0-1 1.5V21a2 2 0 1 1-4 0v-.1a1.7 1.7 0 0 0-1.1-1.5 1.7 1.7 0 0 0-1.8.3l-.1.1a2 2 0 1 1-2.8-2.8l.1-.1a1.7 1.7 0 0 0 .3-1.8 1.7 1.7 0 0 0-1.5-1H3a2 2 0 1 1 0-4h.1a1.7 1.7 0 0 0 1.5-1.1 1.7 1.7 0 0 0-.3-1.8l-.1-.1a2 2 0 1 1 2.8-2.8l.1.1a1.7 1.7 0 0 0 1.8.3H9a1.7 1.7 0 0 0 1-1.5V3a2 2 0 1 1 4 0v.1a1.7 1.7 0 0 0 1 1.5 1.7 1.7 0 0 0 1.8-.3l.1-.1a2 2 0 1 1 2.8 2.8l-.1.1a1.7 1.7 0 0 0-.3 1.8V9a1.7 1.7 0 0 0 1.5 1H21a2 2 0 1 1 0 4h-.1a1.7 1.7 0 0 0-1.5 1z"/>',
    plus: '<path d="M12 5v14M5 12h14"/>',
    close: '<path d="M6 6l12 12M18 6L6 18"/>',
    check: '<path d="M5 12.5l4.5 4.5L19 7.5"/>',
    trash: '<path d="M4 7h16M10 11v6M14 11v6M6 7l1 12a2 2 0 0 0 2 2h6a2 2 0 0 0 2-2l1-12M9 7V4h6v3"/>',
    play: '<path d="M8 5.5v13a.6.6 0 0 0 .9.5l10.2-6.5a.6.6 0 0 0 0-1L8.9 5a.6.6 0 0 0-.9.5z" fill="currentColor" stroke="none"/>',
    pause: '<rect x="6.5" y="5" width="4" height="14" rx="1.2" fill="currentColor" stroke="none"/><rect x="13.5" y="5" width="4" height="14" rx="1.2" fill="currentColor" stroke="none"/>',
    next: '<path d="M6 6.5v11a.6.6 0 0 0 .9.5l8-5.5a.6.6 0 0 0 0-1l-8-5.5a.6.6 0 0 0-.9.5z" fill="currentColor" stroke="none"/><rect x="16.5" y="6" width="2.6" height="12" rx="1" fill="currentColor" stroke="none"/>',
    prev: '<path d="M18 6.5v11a.6.6 0 0 1-.9.5l-8-5.5a.6.6 0 0 1 0-1l8-5.5a.6.6 0 0 1 .9.5z" fill="currentColor" stroke="none"/><rect x="4.9" y="6" width="2.6" height="12" rx="1" fill="currentColor" stroke="none"/>',
    reset: '<path d="M4 12a8 8 0 1 0 2.3-5.6M4 4v4.5h4.5"/>',
    flag: '<path d="M5 21V4M5 4h11l-2 4 2 4H5"/>',
    left: '<path d="M15 5l-7 7 7 7"/>',
    right: '<path d="M9 5l7 7-7 7"/>',
    search: '<circle cx="11" cy="11" r="6.5"/><path d="M20 20l-4.2-4.2"/>',
    refresh: '<path d="M20 12a8 8 0 1 1-2.3-5.6M20 4v4.5h-4.5"/>',
    pin: '<path d="M12 21s-6.5-6.1-6.5-11.2a6.5 6.5 0 0 1 13 0C18.5 14.9 12 21 12 21z"/><circle cx="12" cy="9.8" r="2.3"/>',
    drop: '<path d="M12 3.5s6 6.4 6 10.6a6 6 0 0 1-12 0c0-4.2 6-10.6 6-10.6z"/>',
    wind: '<path d="M3 9h11a3 3 0 1 0-3-3M3 15h15a3 3 0 1 1-3 3M3 12h8"/>',
    thermo: '<path d="M14 14.8V5a2 2 0 0 0-4 0v9.8a4 4 0 1 0 4 0z"/>',
    music: '<path d="M9 18V5.5l11-2V16"/><circle cx="6.5" cy="18" r="2.5"/><circle cx="17.5" cy="16" r="2.5"/>',
    lock: '<rect x="5" y="11" width="14" height="9" rx="2"/><path d="M8 11V8a4 4 0 0 1 8 0v3"/>',
    globe: '<circle cx="12" cy="12" r="8.5"/><path d="M3.5 12h17M12 3.5c2.5 2.6 3.6 5.4 3.6 8.5s-1.1 5.9-3.6 8.5c-2.5-2.6-3.6-5.4-3.6-8.5s1.1-5.9 3.6-8.5z"/>',
    note: '<path d="M5 4h14v12l-4 4H5z"/><path d="M15 20v-4h4"/>',
    list: '<path d="M9 6h11M9 12h11M9 18h11"/><circle cx="4.5" cy="6" r="1" fill="currentColor"/><circle cx="4.5" cy="12" r="1" fill="currentColor"/><circle cx="4.5" cy="18" r="1" fill="currentColor"/>',
    calendar: '<rect x="3.5" y="5" width="17" height="15.5" rx="2.5"/><path d="M3.5 10h17M8 3v4M16 3v4"/>',
    timer: '<circle cx="12" cy="13.5" r="7.5"/><path d="M12 13.5V9.5M9.5 2.5h5"/>',
    cpu: '<rect x="6" y="6" width="12" height="12" rx="2"/><rect x="9.5" y="9.5" width="5" height="5" rx="1"/><path d="M9 2.5V6M15 2.5V6M9 18v3.5M15 18v3.5M2.5 9H6M2.5 15H6M18 9h3.5M18 15h3.5"/>',
  };

  /** Renvoie le SVG d'une icône (chaîne). */
  function icon(name, extraClass) {
    const body = P[name] || P.plus;
    return `<svg class="${extraClass || ''}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${body}</svg>`;
  }

  /** Remplace chaque <i data-icon="nom"> par l'icône correspondante. */
  function hydrateIcons(root = document) {
    for (const el of $$('[data-icon]', root)) {
      el.innerHTML = icon(el.dataset.icon);
    }
  }

  // ------------------------------------------------------------------ Formatage (paramètres régionaux de l'utilisateur)

  const locale = (app && app.locale) || navigator.language || 'fr-FR';
  const nf = (digits) => new Intl.NumberFormat(locale, { maximumFractionDigits: digits, minimumFractionDigits: digits });
  const units = ['o', 'Ko', 'Mo', 'Go', 'To', 'Po'];

  const fmt = {
    locale,
    number(n, digits = 0) { return Number.isFinite(n) ? nf(digits).format(n) : '—'; },
    percent(n, digits = 0) { return Number.isFinite(n) ? nf(digits).format(n) + ' %' : '—'; },
    bytes(n, digits) {
      if (!Number.isFinite(n)) return '—';
      let i = 0;
      let v = Math.abs(n);
      while (v >= 1024 && i < units.length - 1) { v /= 1024; i++; }
      const d = digits !== undefined ? digits : (v >= 100 || i === 0 ? 0 : 1);
      return nf(d).format(v) + ' ' + units[i];
    },
    rate(n) { return fmt.bytes(n) + '/s'; },
    /** Durée en ms → « 1:02:03 » ou « 02:03 ». */
    clock(ms, withTenths) {
      const neg = ms < 0;
      ms = Math.abs(ms);
      const total = Math.floor(ms / 1000);
      const hh = Math.floor(total / 3600);
      const mm = Math.floor((total % 3600) / 60);
      const ss = total % 60;
      const pad = (x) => String(x).padStart(2, '0');
      let s = (hh > 0 ? hh + ':' + pad(mm) : pad(mm)) + ':' + pad(ss);
      if (withTenths) s += ',' + String(Math.floor((ms % 1000) / 10)).padStart(2, '0');
      return (neg ? '-' : '') + s;
    },
    time(date, opts) { return new Intl.DateTimeFormat(locale, Object.assign({ hour: '2-digit', minute: '2-digit' }, opts)).format(date); },
    date(date, opts) { return new Intl.DateTimeFormat(locale, opts || { weekday: 'long', day: 'numeric', month: 'long' }).format(date); },
    /** « il y a 5 min » */
    ago(ts) {
      const rtf = new Intl.RelativeTimeFormat(locale, { numeric: 'auto' });
      const s = Math.round((ts - Date.now()) / 1000);
      if (Math.abs(s) < 60) return rtf.format(s, 'second');
      const m = Math.round(s / 60);
      if (Math.abs(m) < 60) return rtf.format(m, 'minute');
      const hh = Math.round(m / 60);
      if (Math.abs(hh) < 24) return rtf.format(hh, 'hour');
      return rtf.format(Math.round(hh / 24), 'day');
    },
    capitalize(s) { return s ? s.charAt(0).toLocaleUpperCase(locale) + s.slice(1) : s; },
  };

  // ------------------------------------------------------------------ Stockage (avec repli silencieux si la permission manque)

  const memory = new Map();
  const storage = {
    async get(key, fallback) {
      try {
        if (app && app.permissions.has('storage')) return await app.storage.get(key, fallback);
      } catch (e) {
        console.warn('[widget] lecture impossible :', e.message);
      }
      return memory.has(key) ? memory.get(key) : fallback;
    },
    async set(key, value) {
      memory.set(key, value);
      try {
        if (app && app.permissions.has('storage')) await app.storage.set(key, value);
      } catch (e) {
        console.warn('[widget] enregistrement impossible :', e.message);
      }
    },
  };

  // ------------------------------------------------------------------ Divers

  function debounce(fn, ms) {
    let t = 0;
    const d = (...args) => { clearTimeout(t); t = setTimeout(() => fn(...args), ms); };
    d.flush = (...args) => { clearTimeout(t); fn(...args); };
    return d;
  }

  /** Lit une variable CSS calculée (ex. « --accent »). */
  function cssVar(name, el = document.documentElement) {
    return getComputedStyle(el).getPropertyValue(name).trim();
  }

  /**
   * Mini-graphique sur un <canvas> : series = [{ values, color?, fill? }], max facultatif.
   * Le canvas est redimensionné à sa taille CSS × devicePixelRatio.
   */
  function sparkline(canvas, series, options = {}) {
    const dpr = window.devicePixelRatio || 1;
    const w = Math.max(1, Math.round(canvas.clientWidth * dpr));
    const hgt = Math.max(1, Math.round(canvas.clientHeight * dpr));
    if (canvas.width !== w || canvas.height !== hgt) { canvas.width = w; canvas.height = hgt; }
    const ctx = canvas.getContext('2d');
    ctx.clearRect(0, 0, w, hgt);
    const capacity = options.capacity || Math.max(...series.map((s) => s.values.length), 2);
    let max = options.max;
    if (!max) {
      max = 0;
      for (const s of series) for (const v of s.values) if (v > max) max = v;
      max = max > 0 ? max * 1.15 : 1;
    }
    const accent = cssVar('--accent') || '#7c8cff';
    const pad = 1.5 * dpr;
    for (const s of series) {
      const values = s.values;
      if (values.length < 2) continue;
      const color = s.color || accent;
      const step = (w - pad * 2) / (capacity - 1);
      const x0 = w - pad - (values.length - 1) * step;
      const y = (v) => hgt - pad - (Math.min(v, max) / max) * (hgt - pad * 2);
      ctx.beginPath();
      values.forEach((v, i) => (i === 0 ? ctx.moveTo(x0, y(v)) : ctx.lineTo(x0 + i * step, y(v))));
      if (s.fill !== false) {
        const grad = ctx.createLinearGradient(0, 0, 0, hgt);
        grad.addColorStop(0, withAlpha(color, s.fillAlpha || 0.32));
        grad.addColorStop(1, withAlpha(color, 0));
        ctx.save();
        ctx.lineTo(x0 + (values.length - 1) * step, hgt);
        ctx.lineTo(x0, hgt);
        ctx.closePath();
        ctx.fillStyle = grad;
        ctx.fill();
        ctx.restore();
        ctx.beginPath();
        values.forEach((v, i) => (i === 0 ? ctx.moveTo(x0, y(v)) : ctx.lineTo(x0 + i * step, y(v))));
      }
      ctx.lineWidth = (s.width || 1.6) * dpr;
      ctx.lineJoin = 'round';
      ctx.strokeStyle = color;
      ctx.stroke();
    }
  }

  /** Couleur (#rrggbb ou rgb()) avec transparence. */
  function withAlpha(color, alpha) {
    const c = color.trim();
    if (c.startsWith('#') && (c.length === 7 || c.length === 4)) {
      const full = c.length === 4 ? '#' + c[1] + c[1] + c[2] + c[2] + c[3] + c[3] : c;
      const n = parseInt(full.slice(1), 16);
      return `rgba(${(n >> 16) & 255}, ${(n >> 8) & 255}, ${n & 255}, ${alpha})`;
    }
    return `color-mix(in srgb, ${c} ${Math.round(alpha * 100)}%, transparent)`;
  }

  /** Panneau de réglages interne (.sheet) : ouverture/fermeture, Échap pour fermer. */
  function sheet(el, { onOpen, onClose } = {}) {
    const api = {
      get isOpen() { return el.classList.contains('open'); },
      open() { if (!api.isOpen) { el.classList.add('open'); el.setAttribute('aria-hidden', 'false'); if (onOpen) onOpen(); } },
      close() { if (api.isOpen) { el.classList.remove('open'); el.setAttribute('aria-hidden', 'true'); if (onClose) onClose(); } },
      toggle() { api.isOpen ? api.close() : api.open(); },
    };
    el.setAttribute('aria-hidden', 'true');
    el.addEventListener('keydown', (e) => { if (e.key === 'Escape') api.close(); });
    return api;
  }

  /** Message affiché quand une permission nécessaire a été refusée. */
  function permissionNotice(container, title, detail) {
    container.replaceChildren(h('div', { class: 'empty fade-in' },
      h('span', { html: icon('lock') }),
      h('strong', { text: title }),
      h('span', { class: 'small', text: detail || 'Autorisez-la dans Réglages › Widgets.' })));
  }

  /** Bip court (Web Audio), utilisé par le minuteur. */
  function chime(times = 3) {
    try {
      const ctx = new AudioContext();
      const now = ctx.currentTime;
      for (let i = 0; i < times; i++) {
        for (const [freq, delay] of [[880, 0], [1318.5, 0.14]]) {
          const osc = ctx.createOscillator();
          const gain = ctx.createGain();
          osc.type = 'sine';
          osc.frequency.value = freq;
          const t = now + i * 0.6 + delay;
          gain.gain.setValueAtTime(0, t);
          gain.gain.linearRampToValueAtTime(0.22, t + 0.02);
          gain.gain.exponentialRampToValueAtTime(0.0001, t + 0.45);
          osc.connect(gain).connect(ctx.destination);
          osc.start(t);
          osc.stop(t + 0.5);
        }
      }
      setTimeout(() => ctx.close(), times * 600 + 800);
    } catch (e) {
      console.warn('[widget] son indisponible :', e.message);
    }
  }

  const W = Object.freeze({
    $, $$, h, icon, hydrateIcons, fmt, storage, debounce, cssVar, sparkline, withAlpha, sheet, permissionNotice, chime,
    /** Exécute fn quand l'état initial (thème, permissions…) est disponible. */
    ready(fn) { return (app ? app.ready : Promise.resolve()).then(() => fn(app)); },
  });

  Object.defineProperty(window, 'W', { value: W, enumerable: true });
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', () => hydrateIcons());
  else hydrateIcons();
})();
