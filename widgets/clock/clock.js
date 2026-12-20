/* Horloge : numérique ou analogique, fuseaux horaires supplémentaires (réglages dans le stockage du widget). */
(() => {
  'use strict';
  const { $, h, icon, fmt, storage, debounce, sheet: makeSheet } = W;

  // Villes proposées (nom français → fuseau IANA). Tout autre fuseau IANA reste accessible par la recherche.
  const CITIES = [
    ['Paris', 'Europe/Paris'], ['Londres', 'Europe/London'], ['Lisbonne', 'Europe/Lisbon'], ['Madrid', 'Europe/Madrid'],
    ['Berlin', 'Europe/Berlin'], ['Rome', 'Europe/Rome'], ['Bruxelles', 'Europe/Brussels'], ['Genève', 'Europe/Zurich'],
    ['Athènes', 'Europe/Athens'], ['Istanbul', 'Europe/Istanbul'], ['Moscou', 'Europe/Moscow'], ['Dubaï', 'Asia/Dubai'],
    ['Mumbai', 'Asia/Kolkata'], ['Bangkok', 'Asia/Bangkok'], ['Singapour', 'Asia/Singapore'], ['Hong Kong', 'Asia/Hong_Kong'],
    ['Shanghai', 'Asia/Shanghai'], ['Séoul', 'Asia/Seoul'], ['Tokyo', 'Asia/Tokyo'], ['Sydney', 'Australia/Sydney'],
    ['Auckland', 'Pacific/Auckland'], ['Nouméa', 'Pacific/Noumea'], ['Papeete', 'Pacific/Tahiti'], ['Honolulu', 'Pacific/Honolulu'],
    ['Los Angeles', 'America/Los_Angeles'], ['Denver', 'America/Denver'], ['Chicago', 'America/Chicago'], ['Mexico', 'America/Mexico_City'],
    ['New York', 'America/New_York'], ['Montréal', 'America/Toronto'], ['Pointe-à-Pitre', 'America/Guadeloupe'],
    ['Fort-de-France', 'America/Martinique'], ['Cayenne', 'America/Cayenne'], ['São Paulo', 'America/Sao_Paulo'],
    ['Buenos Aires', 'America/Argentina/Buenos_Aires'], ['Dakar', 'Africa/Dakar'], ['Casablanca', 'Africa/Casablanca'],
    ['Le Caire', 'Africa/Cairo'], ['Johannesburg', 'Africa/Johannesburg'], ['Saint-Denis (La Réunion)', 'Indian/Reunion'],
    ['UTC', 'UTC'],
  ];

  const DEFAULTS = { mode: 'digital', seconds: true, hour12: null, date: true, zones: [
    { tz: 'America/New_York', label: 'New York' },
    { tz: 'Asia/Tokyo', label: 'Tokyo' },
  ] };

  let cfg = structuredClone(DEFAULTS);
  let timer = 0;
  const localTz = Intl.DateTimeFormat().resolvedOptions().timeZone;
  const allZones = (() => { try { return Intl.supportedValuesOf('timeZone'); } catch { return []; } })();
  const save = debounce(() => storage.set('config', cfg), 300);

  const hour12 = () => cfg.hour12 ?? new Intl.DateTimeFormat(fmt.locale, { hour: 'numeric' }).resolvedOptions().hour12 ?? false;

  // ------------------------------------------------------------------ Rendu

  function buildFace() {
    const ticks = $('#ticks');
    const nums = $('#numbers');
    for (let i = 0; i < 60; i++) {
      const major = i % 5 === 0;
      const a = (i / 60) * Math.PI * 2;
      const r1 = major ? 80 : 86;
      const r2 = 91;
      ticks.append(svg('line', {
        class: 'tick ' + (major ? 'major' : 'minor'),
        x1: 100 + Math.sin(a) * r1, y1: 100 - Math.cos(a) * r1, x2: 100 + Math.sin(a) * r2, y2: 100 - Math.cos(a) * r2,
      }));
    }
    for (const n of [12, 3, 6, 9]) {
      const a = (n / 12) * Math.PI * 2;
      const t = svg('text', { class: 'num', x: 100 + Math.sin(a) * 66, y: 100 - Math.cos(a) * 66 });
      t.textContent = n;
      nums.append(t);
    }
  }

  function svg(tag, attrs) {
    const el = document.createElementNS('http://www.w3.org/2000/svg', tag);
    for (const [k, v] of Object.entries(attrs)) el.setAttribute(k, typeof v === 'number' ? v.toFixed(2) : v);
    return el;
  }

  let lastSecondAngle = 0;
  function render() {
    const now = new Date();
    const analog = cfg.mode === 'analog';
    $('#digital').classList.toggle('hidden', analog);
    $('#analog').classList.toggle('hidden', !analog);

    if (analog) {
      const s = now.getSeconds();
      const m = now.getMinutes() + s / 60;
      const hh = (now.getHours() % 12) + m / 60;
      $('#hand-h').style.transform = `rotate(${hh * 30}deg)`;
      $('#hand-m').style.transform = `rotate(${m * 6}deg)`;
      const sec = $('#hand-s');
      sec.classList.toggle('hidden', !cfg.seconds);
      // Angle cumulatif : pas de retour arrière animé à 60 s.
      let angle = s * 6;
      while (angle < lastSecondAngle - 180) angle += 360;
      sec.classList.toggle('tick-anim', angle - lastSecondAngle <= 12);
      lastSecondAngle = angle;
      sec.style.transform = `rotate(${angle}deg)`;
    } else {
      const parts = new Intl.DateTimeFormat(fmt.locale, { hour: '2-digit', minute: '2-digit', hour12: hour12() }).formatToParts(now);
      const hm = parts.filter((p) => p.type === 'hour' || p.type === 'minute' || (p.type === 'literal' && p.value.trim() === ':'))
        .map((p) => p.value).join('');
      const period = parts.find((p) => p.type === 'dayPeriod');
      $('#hm').textContent = hm;
      $('#ampm').textContent = period ? period.value : '';
      $('#sec').textContent = cfg.seconds ? String(now.getSeconds()).padStart(2, '0') : '';
      $('#date').textContent = cfg.date ? fmt.capitalize(fmt.date(now, { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' })) : '';
      $('#date').classList.toggle('hidden', !cfg.date);
    }
    renderZones(now);
  }

  /** Décalage (minutes) d'un fuseau par rapport à UTC, à l'instant donné. */
  function offsetMinutes(tz, date) {
    const p = Object.fromEntries(new Intl.DateTimeFormat('en-US', {
      timeZone: tz, hourCycle: 'h23', year: 'numeric', month: 'numeric', day: 'numeric', hour: 'numeric', minute: 'numeric',
    }).formatToParts(date).map((x) => [x.type, x.value]));
    const asUtc = Date.UTC(+p.year, +p.month - 1, +p.day, +p.hour, +p.minute);
    return Math.round((asUtc - Math.floor(date.getTime() / 60000) * 60000) / 60000);
  }

  function describeDiff(minutes) {
    if (minutes === 0) return 'même heure';
    const sign = minutes > 0 ? '+' : '−';
    const a = Math.abs(minutes);
    const hh = Math.floor(a / 60);
    const mm = a % 60;
    return `${sign}${hh} h${mm ? ' ' + String(mm).padStart(2, '0') : ''}`;
  }

  function renderZones(now) {
    const list = $('#zones');
    const zones = cfg.zones.filter((z) => z.tz !== localTz || z.label);
    $('#layout').classList.toggle('has-zones', zones.length > 0);
    const localOffset = offsetMinutes(localTz, now);
    const localDay = dayKey(now, localTz);
    const rows = zones.map((z) => {
      let time;
      let diff;
      let isDay = true;
      try {
        time = new Intl.DateTimeFormat(fmt.locale, { timeZone: z.tz, hour: '2-digit', minute: '2-digit', hour12: hour12() }).format(now);
        const off = offsetMinutes(z.tz, now);
        diff = describeDiff(off - localOffset);
        const d = dayKey(now, z.tz);
        if (d > localDay) diff += ' · demain';
        else if (d < localDay) diff += ' · hier';
        const hour = +new Intl.DateTimeFormat('en-US', { timeZone: z.tz, hour: 'numeric', hourCycle: 'h23' }).format(now);
        isDay = hour >= 7 && hour < 19;
      } catch {
        time = '—';
        diff = 'fuseau inconnu';
      }
      return h('div', { class: 'zone', title: z.tz },
        h('span', { class: 'dn ' + (isDay ? 'day' : 'night'), html: isDay ? SUN : MOON }),
        h('span', { class: 'name' }, h('span', { text: z.label || cityOf(z.tz) }), h('small', { text: diff })),
        h('span', { class: 't', text: time }));
    });
    list.replaceChildren(...rows);
  }

  const SUN = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><circle cx="12" cy="12" r="4"/><path d="M12 2.5v2M12 19.5v2M2.5 12h2M19.5 12h2M5.3 5.3l1.4 1.4M17.3 17.3l1.4 1.4M5.3 18.7l1.4-1.4M17.3 6.7l1.4-1.4"/></svg>';
  const MOON = '<svg viewBox="0 0 24 24" fill="currentColor"><path d="M20 14.5A8 8 0 0 1 9.5 4a8 8 0 1 0 10.5 10.5z"/></svg>';

  const dayKey = (date, tz) => new Intl.DateTimeFormat('en-CA', { timeZone: tz, year: 'numeric', month: '2-digit', day: '2-digit' }).format(date);
  const cityOf = (tz) => (CITIES.find((c) => c[1] === tz) || [tz.split('/').pop().replace(/_/g, ' ')])[0];

  function schedule() {
    clearTimeout(timer);
    render();
    const now = Date.now();
    const period = cfg.seconds ? 1000 : 10000;
    timer = setTimeout(schedule, period - (now % period) + 15);
  }

  // ------------------------------------------------------------------ Réglages

  function renderSettings() {
    for (const b of document.querySelectorAll('#mode button')) b.classList.toggle('on', b.dataset.mode === cfg.mode);
    $('#opt-seconds').checked = cfg.seconds;
    $('#opt-12h').checked = hour12();
    $('#opt-date').checked = cfg.date;
    $('#zone-list').replaceChildren(...cfg.zones.map((z, i) => h('div', { class: 'zone-edit' },
      h('span', {}, z.label || cityOf(z.tz), ' ', h('small', { text: z.tz })),
      h('button', { class: 'icon-btn', title: 'Retirer', html: icon('close'), onclick: () => { cfg.zones.splice(i, 1); changed(); } }))));
  }

  function changed() {
    save();
    renderSettings();
    schedule();
  }

  function search(q) {
    const results = $('#zone-results');
    q = q.trim().toLocaleLowerCase(fmt.locale);
    if (!q) { results.replaceChildren(); return; }
    const norm = (s) => s.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();
    const nq = norm(q);
    const seen = new Set(cfg.zones.map((z) => z.tz));
    const matches = [];
    for (const [label, tz] of CITIES) if (norm(label).includes(nq) && !seen.has(tz)) matches.push({ label, tz });
    for (const tz of allZones) {
      if (matches.length >= 8) break;
      if (!seen.has(tz) && norm(tz.replace(/_/g, ' ')).includes(nq) && !matches.some((m) => m.tz === tz)) matches.push({ label: cityOf(tz), tz });
    }
    results.replaceChildren(...matches.slice(0, 8).map((m) => h('button', {
      onclick: () => { cfg.zones.push(m); $('#zone-search').value = ''; results.replaceChildren(); changed(); },
    }, h('span', { text: m.label }), h('small', { text: m.tz }))));
  }

  // ------------------------------------------------------------------ Démarrage

  W.ready(async () => {
    buildFace();
    const stored = await storage.get('config', null);
    if (stored && typeof stored === 'object') cfg = Object.assign(structuredClone(DEFAULTS), stored);
    const panel = makeSheet($('#sheet'), { onOpen: renderSettings });
    $('#open-settings').addEventListener('click', () => panel.open());
    $('#close-settings').addEventListener('click', () => panel.close());
    for (const b of document.querySelectorAll('#mode button')) b.addEventListener('click', () => { cfg.mode = b.dataset.mode; changed(); });
    $('#opt-seconds').addEventListener('change', (e) => { cfg.seconds = e.target.checked; changed(); });
    $('#opt-12h').addEventListener('change', (e) => { cfg.hour12 = e.target.checked; changed(); });
    $('#opt-date').addEventListener('change', (e) => { cfg.date = e.target.checked; changed(); });
    $('#zone-search').addEventListener('input', (e) => search(e.target.value));
    $('#zone-search').addEventListener('keydown', (e) => {
      if (e.key === 'Enter') { const first = $('#zone-results button'); if (first) first.click(); }
    });
    document.addEventListener('visibilitychange', () => { if (!document.hidden) schedule(); });
    schedule();
  });
})();
