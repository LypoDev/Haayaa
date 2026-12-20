/* Calendrier mensuel : navigation, aujourd'hui, numéros de semaine ISO et jours fériés français. */
(() => {
  'use strict';
  const { $, h, fmt, storage, sheet: makeSheet } = W;
  const DEFAULTS = { weeks: true, holidays: (fmt.locale || '').startsWith('fr'), sundayFirst: false };
  let cfg = { ...DEFAULTS };
  let view = startOfMonth(new Date());
  let selected = null;

  function startOfMonth(d) { return new Date(d.getFullYear(), d.getMonth(), 1); }
  const sameDay = (a, b) => a && b && a.getFullYear() === b.getFullYear() && a.getMonth() === b.getMonth() && a.getDate() === b.getDate();
  const key = (d) => `${d.getFullYear()}-${d.getMonth() + 1}-${d.getDate()}`;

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

    const offset = (view.getDay() - firstDow + 7) % 7;
    const start = new Date(view.getFullYear(), view.getMonth(), 1 - offset);
    for (let w = 0; w < 6; w++) {
      const weekStart = new Date(start.getFullYear(), start.getMonth(), start.getDate() + w * 7);
      if (cfg.weeks) {
        const thursday = new Date(weekStart.getFullYear(), weekStart.getMonth(), weekStart.getDate() + ((4 - weekStart.getDay() + 7) % 7));
        cells.push(h('div', { class: 'wk', text: isoWeek(thursday) }));
      }
      for (let i = 0; i < 7; i++) {
        const d = new Date(weekStart.getFullYear(), weekStart.getMonth(), weekStart.getDate() + i);
        const dow = d.getDay();
        const hol = holidayName(d);
        const classes = ['day'];
        if (d.getMonth() !== view.getMonth()) classes.push('out');
        if (dow === 0 || dow === 6) classes.push('weekend');
        if (sameDay(d, today)) classes.push('today');
        if (sameDay(d, selected)) classes.push('selected');
        if (hol) classes.push('holiday');
        cells.push(h('button', {
          class: classes.join(' '),
          text: d.getDate(),
          title: hol || '',
          onclick: () => { selected = d; if (d.getMonth() !== view.getMonth()) view = startOfMonth(d); render(); },
        }));
      }
    }
    grid.replaceChildren(...cells);
    renderFooter(today);
  }

  function renderFooter(today) {
    const d = selected || today;
    const label = fmt.capitalize(fmt.date(d, { weekday: 'long', day: 'numeric', month: 'long' }));
    const parts = [h('b', { text: label }), ` · semaine ${isoWeek(d)}`];
    const hol = holidayName(d);
    if (hol) parts.push(' · ', hol);
    else if (!selected) {
      const next = nextHoliday(today);
      if (next) parts.push(` · ${next.name} dans ${next.days} j`);
    }
    $('#footer').replaceChildren(...parts);
  }

  function nextHoliday(from) {
    if (!cfg.holidays) return null;
    for (let i = 1; i <= 120; i++) {
      const d = new Date(from.getFullYear(), from.getMonth(), from.getDate() + i);
      const n = holidayName(d);
      if (n) return { name: n, days: i };
    }
    return null;
  }

  function go(delta) {
    view = new Date(view.getFullYear(), view.getMonth() + delta, 1);
    render();
  }

  // Rafraîchit à minuit (changement de jour).
  function scheduleMidnight() {
    const now = new Date();
    const next = new Date(now.getFullYear(), now.getMonth(), now.getDate() + 1, 0, 0, 5);
    setTimeout(() => { render(); scheduleMidnight(); }, next - now);
  }

  W.ready(async () => {
    const stored = await storage.get('config', null);
    if (stored && typeof stored === 'object') cfg = { ...DEFAULTS, ...stored };
    const panel = makeSheet($('#sheet'), {
      onOpen: () => {
        $('#opt-weeks').checked = cfg.weeks;
        $('#opt-holidays').checked = cfg.holidays;
        $('#opt-sunday').checked = cfg.sundayFirst;
      },
    });
    const bind = (id, prop) => $(id).addEventListener('change', (e) => { cfg[prop] = e.target.checked; storage.set('config', cfg); render(); });
    bind('#opt-weeks', 'weeks');
    bind('#opt-holidays', 'holidays');
    bind('#opt-sunday', 'sundayFirst');
    $('#open-settings').addEventListener('click', () => panel.open());
    $('#close-settings').addEventListener('click', () => panel.close());
    $('#prev').addEventListener('click', () => go(-1));
    $('#next').addEventListener('click', () => go(1));
    $('#month').addEventListener('click', () => { view = startOfMonth(new Date()); selected = null; render(); });
    $('#grid').addEventListener('wheel', (e) => { e.preventDefault(); go(e.deltaY > 0 ? 1 : -1); }, { passive: false });
    document.addEventListener('visibilitychange', () => { if (!document.hidden) render(); });
    render();
    scheduleMidnight();
  });
})();
