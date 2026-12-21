/* Calendrier mensuel : navigation, aujourd'hui, numéros de semaine ISO, jours fériés français et événements des
   agendas ajoutés dans Haayaa (Réglages › Agendas : lien iCal de Google Agenda, Outlook… ou fichier .ics). */
(() => {
  'use strict';
  const { $, h, fmt, storage, icon, sheet: makeSheet } = W;
  const DEFAULTS = { weeks: true, holidays: (fmt.locale || '').startsWith('fr'), sundayFirst: false };
  const MAX_DOTS = 3;
  let cfg = { ...DEFAULTS };
  let view = startOfMonth(new Date());
  let selected = null;
  let calendars = [];
  let byDay = new Map();
  let wantedRange = '';
  let loadToken = 0;
  let daySheet = null;

  function startOfMonth(d) { return new Date(d.getFullYear(), d.getMonth(), 1); }
  const startOfDay = (d) => new Date(d.getFullYear(), d.getMonth(), d.getDate());
  const addDays = (d, n) => new Date(d.getFullYear(), d.getMonth(), d.getDate() + n);
  const sameDay = (a, b) => a && b && a.getFullYear() === b.getFullYear() && a.getMonth() === b.getMonth() && a.getDate() === b.getDate();
  const key = (d) => `${d.getFullYear()}-${d.getMonth() + 1}-${d.getDate()}`;
  const isoDate = (d) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
  const plural = (n, word) => `${n} ${word}${n > 1 ? 's' : ''}`;

  /** Numéro de semaine ISO 8601. */
  function isoWeek(d) {
    const t = new Date(Date.UTC(d.getFullYear(), d.getMonth(), d.getDate()));
    const day = t.getUTCDay() || 7;
    t.setUTCDate(t.getUTCDate() + 4 - day);
    const yearStart = new Date(Date.UTC(t.getUTCFullYear(), 0, 1));
    return Math.ceil(((t - yearStart) / 86400000 + 1) / 7);
  }

  /** Dimanche de Pâques (algorithme de Meeus/Jones/Butcher). */
  function easter(y) {
    const a = y % 19, b = Math.floor(y / 100), c = y % 100, d = Math.floor(b / 4), e = b % 4;
    const f = Math.floor((b + 8) / 25), g = Math.floor((b - f + 1) / 3), hh = (19 * a + b - d - g + 15) % 30;
    const i = Math.floor(c / 4), k = c % 4, l = (32 + 2 * e + 2 * i - hh - k) % 7, m = Math.floor((a + 11 * hh + 22 * l) / 451);
    const month = Math.floor((hh + l - 7 * m + 114) / 31), day = ((hh + l - 7 * m + 114) % 31) + 1;
    return new Date(y, month - 1, day);
  }

  const holidayCache = new Map();
  function holidays(y) {
    if (holidayCache.has(y)) return holidayCache.get(y);
    const e = easter(y);
    const plus = (n) => new Date(e.getFullYear(), e.getMonth(), e.getDate() + n);
    const list = [
      [new Date(y, 0, 1), "Jour de l'an"], [plus(1), 'Lundi de Pâques'], [new Date(y, 4, 1), 'Fête du Travail'],
      [new Date(y, 4, 8), 'Victoire 1945'], [plus(39), 'Ascension'], [plus(50), 'Lundi de Pentecôte'],
      [new Date(y, 6, 14), 'Fête nationale'], [new Date(y, 7, 15), 'Assomption'], [new Date(y, 10, 1), 'Toussaint'],
      [new Date(y, 10, 11), 'Armistice 1918'], [new Date(y, 11, 25), 'Noël'],
    ];
    const map = new Map(list.map(([d, n]) => [key(d), n]));
    holidayCache.set(y, map);
    return map;
  }

  const holidayName = (d) => (cfg.holidays ? holidays(d.getFullYear()).get(key(d)) : undefined);

  // ------------------------------------------------------------------ Agendas

  const canRead = () => !!(app.calendars && app.permissions.has('calendars.read'));

  function gridStart() {
    const firstDow = cfg.sundayFirst ? 0 : 1;
    const offset = (view.getDay() - firstDow + 7) % 7;
    return new Date(view.getFullYear(), view.getMonth(), 1 - offset);
  }

  /**
   * Charge les événements des six semaines affichées (une seule fois par période, sauf actualisation). Seule la
   * dernière période demandée compte : la réponse d'une requête dépassée (mois suivant puis retour) est ignorée.
   */
  async function loadEvents(force) {
    if (!canRead()) {
      byDay = new Map();
      return;
    }
    const start = gridStart();
    const end = addDays(start, 42);
    const range = isoDate(start) + '/' + isoDate(end);
    if (!force && range === wantedRange) return; // déjà chargée, ou en cours de chargement
    wantedRange = range;
    const token = ++loadToken;
    try {
      const list = await app.calendars.events(isoDate(start), isoDate(end));
      if (token !== loadToken) return;
      byDay = indexByDay(Array.isArray(list) ? list : [], start, end);
    } catch (e) {
      if (token !== loadToken) return;
      byDay = new Map();
      wantedRange = ''; // nouvel essai au prochain affichage
      console.warn('[calendrier] événements indisponibles :', e.message);
    }
  }

  /** Événements de chaque jour : un événement de plusieurs jours apparaît sur chacun (sa fin est exclue). */
  function indexByDay(list, start, end) {
    const map = new Map();
    for (const ev of list) {
      ev.startDate = new Date(ev.start);
      ev.endDate = new Date(ev.end);
      if (isNaN(ev.startDate) || isNaN(ev.endDate)) continue;
      const last = ev.endDate > ev.startDate ? new Date(ev.endDate.getTime() - 1) : ev.startDate;
      let d = startOfDay(ev.startDate < start ? start : ev.startDate);
      for (let i = 0; i < 42 && d <= last && d < end; i++, d = addDays(d, 1)) {
        const k = key(d);
        if (!map.has(k)) map.set(k, []);
        map.get(k).push(ev);
      }
    }
    return map;
  }

  const eventsOf = (d) => byDay.get(key(d)) || [];

  /** « 10:00 – 11:00 », « Journée », « … – 11:00 » (commencé la veille). */
  function timeLabel(ev, d) {
    if (ev.allDay) return 'Journée';
    const dayStart = startOfDay(d);
    const dayEnd = addDays(dayStart, 1);
    const s = ev.startDate < dayStart ? '…' : fmt.time(ev.startDate);
    if (+ev.endDate === +ev.startDate) return s;
    return s + ' – ' + (ev.endDate > dayEnd ? '…' : fmt.time(ev.endDate));
  }

  function manage() {
    if (!app.calendars) return;
    app.calendars.manage().catch((e) => console.warn('[calendrier] réglages indisponibles :', e.message));
  }

  // ------------------------------------------------------------------ Affichage

  function render() {
    const today = new Date();
    const monthName = new Intl.DateTimeFormat(fmt.locale, { month: 'long' }).format(view);
    $('#month').replaceChildren(fmt.capitalize(monthName), h('span', { class: 'year', text: view.getFullYear() }));

    const grid = $('#grid');
    grid.classList.toggle('weeks', cfg.weeks);
    const cells = [];
    if (cfg.weeks) cells.push(h('div', { class: 'wd', text: '' }));
    const firstDow = cfg.sundayFirst ? 0 : 1;
    const wdFmt = new Intl.DateTimeFormat(fmt.locale, { weekday: 'narrow' });
    for (let i = 0; i < 7; i++) {
      const d = new Date(2024, 0, 7 + firstDow + i); // 7 janvier 2024 : un dimanche
      cells.push(h('div', { class: 'wd', text: wdFmt.format(d) }));
    }

    const start = gridStart();
    for (let w = 0; w < 6; w++) {
      const weekStart = addDays(start, w * 7);
      if (cfg.weeks) {
        const thursday = addDays(weekStart, (4 - weekStart.getDay() + 7) % 7);
        cells.push(h('div', { class: 'wk', text: isoWeek(thursday) }));
      }
      for (let i = 0; i < 7; i++) {
        const d = addDays(weekStart, i);
        const dow = d.getDay();
        const hol = holidayName(d);
        const evs = eventsOf(d);
        const classes = ['day'];
        if (d.getMonth() !== view.getMonth()) classes.push('out');
        if (dow === 0 || dow === 6) classes.push('weekend');
        if (sameDay(d, today)) classes.push('today');
        if (sameDay(d, selected)) classes.push('selected');
        if (hol) classes.push('holiday');
        if (evs.length) classes.push('has-events');
        const dots = [];
        if (hol) dots.push(h('i', { class: 'hol' }));
        for (const ev of evs.slice(0, MAX_DOTS - dots.length)) dots.push(h('i', { class: 'ev', style: { background: ev.color } }));
        cells.push(h('button', {
          class: classes.join(' '),
          dataset: { date: isoDate(d) },
          title: [hol, evs.length ? plural(evs.length, 'événement') : ''].filter(Boolean).join(' · '),
          onclick: () => {
            // Second clic sur le jour choisi : liste de ses événements.
            if (sameDay(d, selected) && evs.length) { openDay(d); return; }
            selected = d;
            if (d.getMonth() !== view.getMonth()) { view = startOfMonth(d); refresh(); } else render();
          },
        }, String(d.getDate()), dots.length ? h('span', { class: 'dots' }, dots) : null));
      }
    }
    grid.replaceChildren(...cells);
    renderFooter(today);
  }

  function renderFooter(today) {
    const d = selected || today;
    const label = fmt.capitalize(fmt.date(d, { weekday: 'long', day: 'numeric', month: 'long' }));
    const parts = [h('b', { text: label })];
    const evs = eventsOf(d);
    if (evs.length) {
      // Aujourd'hui : le prochain événement (ou celui en cours) ; un autre jour : le premier.
      const now = new Date();
      const next = (sameDay(d, today) && evs.find((ev) => ev.endDate > now)) || evs[0];
      parts.push(' · ', next.allDay || next.startDate < startOfDay(d) ? next.title : `${fmt.time(next.startDate)} ${next.title}`);
      if (evs.length > 1) parts.push(h('span', { class: 'more', text: ` +${evs.length - 1}` }));
    } else {
      parts.push(` · semaine ${isoWeek(d)}`);
      const hol = holidayName(d);
      if (hol) parts.push(' · ', hol);
      else if (!selected) {
        const next = nextHoliday(today);
        if (next) parts.push(` · ${next.name} dans ${next.days} j`);
      }
    }
    $('#footer').replaceChildren(...parts);
  }

  /** Liste des événements d'un jour (panneau). */
  function openDay(d) {
    $('#day-title').textContent = fmt.capitalize(fmt.date(d, { weekday: 'long', day: 'numeric', month: 'long' }));
    const box = $('#day-events');
    const hol = holidayName(d);
    const evs = eventsOf(d);
    const items = [];
    if (hol) items.push(h('div', { class: 'event holiday' }, h('i', { class: 'swatch' }), h('div', { class: 'what' }, h('div', { class: 'ev-title', text: hol }), h('div', { class: 'ev-meta', text: 'Jour férié' }))));
    for (const ev of evs) {
      items.push(h('div', { class: 'event' },
        h('i', { class: 'swatch', style: { background: ev.color } }),
        h('div', { class: 'what' },
          h('div', { class: 'ev-title', text: ev.title }),
          h('div', { class: 'ev-meta', text: [timeLabel(ev, d), ev.location].filter(Boolean).join(' · ') }))));
    }

    if (!canRead()) {
      items.push(h('div', { class: 'empty fade-in' },
        h('span', { html: icon('lock') }),
        h('strong', { text: 'Accès aux agendas refusé' }),
        h('span', { class: 'small', text: 'Autorisez « Vos agendas » dans Réglages › Widgets.' })));
    } else if (!calendars.length) {
      items.push(h('div', { class: 'empty fade-in' },
        h('span', { html: icon('calendar') }),
        h('strong', { text: 'Aucun agenda' }),
        h('span', { class: 'small', text: 'Ajoutez le lien iCal d\u2019un agenda Google, Outlook… pour voir ses événements ici.' }),
        h('button', { class: 'btn primary', text: 'Ajouter un agenda…', onclick: manage })));
    } else if (!evs.length) {
      items.push(h('div', { class: 'empty fade-in' }, h('span', { class: 'small', text: 'Aucun événement ce jour-là.' })));
    }
    box.replaceChildren(...items);
    box.scrollTop = 0;
    daySheet.open();
  }

  /** Agendas, dans le panneau de réglages. */
  function renderLegend() {
    const legend = $('#legend');
    if (!canRead()) {
      legend.replaceChildren(h('span', { class: 'small muted', text: 'Accès aux agendas refusé : autorisez « Vos agendas » dans Réglages › Widgets.' }));
      return;
    }
    if (!calendars.length) {
      legend.replaceChildren(h('span', { class: 'small muted', text: 'Aucun agenda. Ajoutez le lien iCal d\u2019un agenda Google, Outlook… ou un fichier .ics.' }));
      return;
    }
    legend.replaceChildren(...calendars.map((c) => h('div', { class: 'cal' + (c.visible ? '' : ' hidden-cal') },
      h('i', { style: { background: c.color } }),
      h('span', { class: 'name', text: c.name }),
      h('span', { class: 'small muted', text: c.error ? 'erreur' : c.visible ? plural(c.events, 'événement') : 'masqué' }))));
  }

  function nextHoliday(from) {
    if (!cfg.holidays) return null;
    for (let i = 1; i <= 120; i++) {
      const d = addDays(from, i);
      const n = holidayName(d);
      if (n) return { name: n, days: i };
    }
    return null;
  }

  /** Affiche tout de suite, puis de nouveau une fois les événements de la période chargés. */
  async function refresh(force) {
    render();
    await loadEvents(force);
    render();
  }

  function go(delta) {
    view = new Date(view.getFullYear(), view.getMonth() + delta, 1);
    refresh();
  }

  // Rafraîchit à minuit (changement de jour).
  function scheduleMidnight() {
    const now = new Date();
    const next = new Date(now.getFullYear(), now.getMonth(), now.getDate() + 1, 0, 0, 5);
    setTimeout(() => { refresh(true); scheduleMidnight(); }, next - now);
  }

  W.ready(async () => {
    const stored = await storage.get('config', null);
    if (stored && typeof stored === 'object') cfg = { ...DEFAULTS, ...stored };
    const panel = makeSheet($('#sheet'), {
      onOpen: () => {
        $('#opt-weeks').checked = cfg.weeks;
        $('#opt-holidays').checked = cfg.holidays;
        $('#opt-sunday').checked = cfg.sundayFirst;
        renderLegend();
      },
    });
    daySheet = makeSheet($('#day-sheet'));
    const bind = (id, prop) => $(id).addEventListener('change', (e) => { cfg[prop] = e.target.checked; storage.set('config', cfg); refresh(); });
    bind('#opt-weeks', 'weeks');
    bind('#opt-holidays', 'holidays');
    bind('#opt-sunday', 'sundayFirst');
    $('#open-settings').addEventListener('click', () => panel.open());
    $('#close-settings').addEventListener('click', () => panel.close());
    $('#close-day').addEventListener('click', () => daySheet.close());
    $('#manage').addEventListener('click', manage);
    $('#footer').addEventListener('click', () => openDay(selected || new Date()));
    $('#prev').addEventListener('click', () => go(-1));
    $('#next').addEventListener('click', () => go(1));
    $('#month').addEventListener('click', () => { view = startOfMonth(new Date()); selected = null; refresh(); });
    $('#grid').addEventListener('wheel', (e) => { e.preventDefault(); go(e.deltaY > 0 ? 1 : -1); }, { passive: false });
    document.addEventListener('visibilitychange', () => { if (!document.hidden) refresh(); });

    if (canRead()) {
      // Agendas ajoutés, retirés ou actualisés par Haayaa : nouvelle lecture des événements.
      app.calendars.subscribe((list) => {
        calendars = Array.isArray(list) ? list : [];
        renderLegend();
        refresh(true);
      }, (e) => console.warn('[calendrier] mises à jour des agendas indisponibles :', e.message));
      calendars = await app.calendars.list().catch(() => []);
    }
    await refresh(true);
    scheduleMidnight();
  });
})();
