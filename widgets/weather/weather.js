/* Météo : Open-Meteo (sans clé). Permission « network » requise ; ville et unités dans le stockage du widget. */
(() => {
  'use strict';
  const { $, h, icon, fmt, storage, sheet: makeSheet, permissionNotice } = W;
  const { weatherIcon, label } = window.WeatherIcons;
  const REFRESH_MS = 20 * 60000;
  const DEFAULT_PLACE = { name: 'Paris', admin: 'Île-de-France', country: 'France', lat: 48.8566, lon: 2.3522 };

  let cfg = { place: DEFAULT_PLACE, unit: 'celsius' };
  let cache = null; // { key, at, data }
  let timer = 0;
  let loading = false;

  const placeKey = () => `${cfg.place.lat.toFixed(3)},${cfg.place.lon.toFixed(3)},${cfg.unit}`;
  const deg = (v) => (Number.isFinite(v) ? Math.round(v) + '°' : '—');

  async function getJson(url) {
    const ctrl = new AbortController();
    const t = setTimeout(() => ctrl.abort(), 12000);
    try {
      const r = await fetch(url, { signal: ctrl.signal, cache: 'no-store', credentials: 'omit' });
      if (!r.ok) throw new Error(`HTTP ${r.status}`);
      return await r.json();
    } finally {
      clearTimeout(t);
    }
  }

  async function refresh(force) {
    clearTimeout(timer);
    timer = setTimeout(() => refresh(false), REFRESH_MS);
    if (!force && cache && cache.key === placeKey() && Date.now() - cache.at < REFRESH_MS - 30000) { render(); return; }
    if (loading) return;
    loading = true;
    setStatus('Mise à jour…');
    const p = cfg.place;
    const url = 'https://api.open-meteo.com/v1/forecast'
      + `?latitude=${p.lat}&longitude=${p.lon}`
      + '&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,wind_speed_10m,is_day'
      + '&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max'
      + '&timezone=auto&forecast_days=5'
      + (cfg.unit === 'fahrenheit' ? '&temperature_unit=fahrenheit' : '');
    try {
      const data = await getJson(url);
      cache = { key: placeKey(), at: Date.now(), data };
      storage.set('cache', cache);
      render();
    } catch (e) {
      console.warn('[météo]', e.message);
      render(cache && cache.key === placeKey() ? null : 'Impossible de joindre Open-Meteo.');
    } finally {
      loading = false;
    }
  }

  function render(error) {
    $('#city').textContent = cfg.place.name;
    $('#place').title = [cfg.place.name, cfg.place.admin, cfg.place.country].filter(Boolean).join(', ') + ' — changer de ville';
    const d = cache && cache.key === placeKey() ? cache.data : null;
    if (!d) {
      $('#cond').textContent = error || 'Chargement…';
      $('#temp').textContent = '—';
      $('#icon').innerHTML = '';
      $('#details').replaceChildren();
      $('#days').replaceChildren();
      setStatus(error ? 'Nouvel essai dans quelques minutes' : '');
      return;
    }
    const c = d.current;
    const isDay = c.is_day !== 0;
    $('#icon').innerHTML = weatherIcon(c.weather_code, isDay);
    $('#temp').textContent = deg(c.temperature_2m);
    $('#cond').textContent = label(c.weather_code);
    $('#details').replaceChildren(
      h('span', { title: 'Ressenti', html: icon('thermo') + ' ressenti ' + deg(c.apparent_temperature) }),
      h('span', { title: 'Humidité', html: icon('drop') + ' ' + fmt.number(c.relative_humidity_2m) + ' %' }),
      h('span', { title: 'Vent', html: icon('wind') + ' ' + fmt.number(c.wind_speed_10m) + ' km/h' }));

    const daily = d.daily;
    const days = daily.time.map((iso, i) => {
      const [y, m, dd] = iso.split('-').map(Number);
      const date = new Date(y, m - 1, dd);
      const name = i === 0 ? 'Auj.' : new Intl.DateTimeFormat(fmt.locale, { weekday: 'short' }).format(date).replace('.', '');
      const pp = daily.precipitation_probability_max ? daily.precipitation_probability_max[i] : null;
      return h('div', { class: 'day', title: `${fmt.capitalize(fmt.date(date))} · ${label(daily.weather_code[i])}` },
        h('span', { class: 'dn', text: name }),
        h('span', { class: 'di', html: weatherIcon(daily.weather_code[i], true) }),
        h('span', { class: 'tt' }, deg(daily.temperature_2m_max[i]), h('span', { class: 'lo', text: deg(daily.temperature_2m_min[i]) })),
        h('span', { class: 'pp', text: pp != null && pp >= 20 ? `💧 ${pp} %` : '' }));
    });
    $('#days').replaceChildren(...days);
    setStatus((error ? 'Hors ligne · ' : 'Open-Meteo · ') + 'mis à jour ' + fmt.ago(cache.at));
  }

  const setStatus = (text) => { $('#status').textContent = text; };

  // ------------------------------------------------------------------ Recherche de ville

  async function search(q) {
    const results = $('#results');
    q = q.trim();
    if (q.length < 2) { results.replaceChildren(h('div', { class: 'msg', text: 'Tapez au moins deux lettres.' })); return; }
    results.replaceChildren(h('div', { class: 'msg', text: 'Recherche…' }));
    try {
      const lang = (fmt.locale || 'fr').slice(0, 2);
      const data = await getJson(`https://geocoding-api.open-meteo.com/v1/search?name=${encodeURIComponent(q)}&count=8&language=${lang}&format=json`);
      const list = data.results || [];
      if (!list.length) { results.replaceChildren(h('div', { class: 'msg', text: 'Aucune ville trouvée.' })); return; }
      results.replaceChildren(...list.map((r) => {
        const place = { name: r.name, admin: r.admin1 || '', country: r.country || '', lat: r.latitude, lon: r.longitude };
        const current = Math.abs(place.lat - cfg.place.lat) < 0.01 && Math.abs(place.lon - cfg.place.lon) < 0.01;
        return h('button', { class: current ? 'current' : '', onclick: () => choose(place) },
          h('span', { text: r.name }),
          h('small', { text: [r.admin1, r.country].filter(Boolean).join(', ') + (r.population ? ` · ${fmt.number(r.population)} hab.` : '') }));
      }));
    } catch (e) {
      results.replaceChildren(h('div', { class: 'msg', text: 'Recherche impossible : ' + e.message }));
    }
  }

  let panel;
  function choose(place) {
    cfg.place = place;
    storage.set('config', cfg);
    panel.close();
    render();
    refresh(true);
  }

  function renderUnits() {
    for (const b of document.querySelectorAll('#units button')) b.classList.toggle('on', b.dataset.unit === cfg.unit);
  }

  // ------------------------------------------------------------------ Démarrage

  W.ready(async (app) => {
    if (!app.permissions.has('network')) {
      permissionNotice($('#card'), 'Accès à Internet non autorisé',
        'La météo provient d\u2019Open-Meteo. Autorisez « Accès à Internet » dans Réglages › Widgets.');
      return;
    }
    const stored = await storage.get('config', null);
    if (stored && stored.place && Number.isFinite(stored.place.lat)) cfg = { ...cfg, ...stored };
    const storedCache = await storage.get('cache', null);
    if (storedCache && storedCache.data) cache = storedCache;

    panel = makeSheet($('#sheet'), {
      onOpen: () => {
        renderUnits();
        $('#results').replaceChildren(h('div', { class: 'msg', text: `Ville actuelle : ${cfg.place.name}${cfg.place.country ? ', ' + cfg.place.country : ''}` }));
        setTimeout(() => { if (panel.isOpen) $('#search').focus({ preventScroll: true }); }, 250);
      },
    });
    $('#open-settings').addEventListener('click', () => panel.open());
    $('#place').addEventListener('click', () => panel.open());
    $('#close-settings').addEventListener('click', () => panel.close());
    $('#search-form').addEventListener('submit', (e) => { e.preventDefault(); search($('#search').value); });
    for (const b of document.querySelectorAll('#units button')) {
      b.addEventListener('click', () => {
        if (cfg.unit === b.dataset.unit) return;
        cfg.unit = b.dataset.unit;
        storage.set('config', cfg);
        renderUnits();
        refresh(true);
      });
    }
    $('#content').addEventListener('dblclick', () => refresh(true));
    document.addEventListener('visibilitychange', () => { if (!document.hidden) refresh(false); });
    window.addEventListener('online', () => refresh(true));
    render();
    refresh(false);
  });
})();
