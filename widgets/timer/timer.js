/* Minuteur, chronomètre et Pomodoro. Les échéances sont mémorisées (stockage) et notifiées par l'hôte. */
(() => {
  'use strict';
  const { $, h, icon, fmt, storage, debounce, chime } = W;
  const PRESETS = [1, 3, 5, 10, 15, 25, 45, 60];
  const POMO = { work: 25, short: 5, long: 15, cycles: 4 };
  const PHASES = { work: 'Concentration', short: 'Pause courte', long: 'Pause longue' };
  const RING = 2 * Math.PI * 52;

  let state = {
    tab: 'timer',
    timer: { duration: 5 * 60000, endAt: null, remaining: null },
    stopwatch: { startAt: null, elapsed: 0, laps: [] },
    pomodoro: { phase: 'work', cycle: 0, endAt: null, remaining: null },
  };
  const save = debounce(() => storage.set('state', state), 250);
  let app = null;
  let raf = 0;

  // ------------------------------------------------------------------ Notifications (programmées côté hôte)

  async function notifyAt(id, at, title, body) {
    if (!app || !app.permissions.has('notifications')) return;
    try { await app.notifications.schedule({ id, at, title, body }); } catch (e) { console.warn(e.message); }
  }

  function cancelNotify(id) {
    if (app && app.permissions.has('notifications')) app.notifications.cancel(id).catch(() => {});
  }

  // ------------------------------------------------------------------ Minuteur

  const t = () => state.timer;
  const timerRemaining = () => (t().endAt ? Math.max(0, t().endAt - Date.now()) : t().remaining ?? t().duration);

  function timerToggle() {
    const s = t();
    if (s.endAt) {
      s.remaining = Math.max(0, s.endAt - Date.now());
      s.endAt = null;
      cancelNotify('timer');
    } else {
      const rest = s.remaining ?? s.duration;
      if (rest <= 0) return;
      s.endAt = Date.now() + rest;
      s.remaining = null;
      notifyAt('timer', s.endAt, 'Minuteur terminé', `${fmt.clock(s.duration)} écoulées.`);
    }
    changed();
  }

  function timerReset() {
    t().endAt = null;
    t().remaining = null;
    cancelNotify('timer');
    changed();
  }

  function timerSet(ms) {
    const s = t();
    s.duration = Math.min(Math.max(ms, 10000), 24 * 3600000);
    if (s.endAt) {
      s.endAt = Date.now() + s.duration;
      notifyAt('timer', s.endAt, 'Minuteur terminé', `${fmt.clock(s.duration)} écoulées.`);
    } else {
      s.remaining = null;
    }
    changed();
  }

  function timerAddMinute() {
    const s = t();
    if (s.endAt) {
      s.endAt += 60000;
      s.duration += 60000;
      notifyAt('timer', s.endAt, 'Minuteur terminé', `${fmt.clock(s.duration)} écoulées.`);
      changed();
    } else if (s.remaining != null) {
      s.remaining += 60000;
      s.duration += 60000;
      changed();
    } else {
      timerSet(s.duration + 60000);
    }
  }

  // ------------------------------------------------------------------ Chronomètre

  const sw = () => state.stopwatch;
  const swElapsed = () => sw().elapsed + (sw().startAt ? Date.now() - sw().startAt : 0);

  function swToggle() {
    const s = sw();
    if (s.startAt) { s.elapsed += Date.now() - s.startAt; s.startAt = null; } else { s.startAt = Date.now(); }
    changed();
  }

  function swLap() {
    if (!sw().startAt) return;
    sw().laps.push(swElapsed());
    changed();
  }

  function swReset() {
    state.stopwatch = { startAt: null, elapsed: 0, laps: [] };
    changed();
  }

  // ------------------------------------------------------------------ Pomodoro

  const p = () => state.pomodoro;
  const phaseLength = (phase) => POMO[phase] * 60000;
  const pomoRemaining = () => (p().endAt ? Math.max(0, p().endAt - Date.now()) : p().remaining ?? phaseLength(p().phase));

  function nextPhase(s) {
    if (s.phase === 'work') {
      s.cycle += 1;
      return s.cycle % POMO.cycles === 0 ? 'long' : 'short';
    }
    if (s.phase === 'long') s.cycle = 0;
    return 'work';
  }

  function pomoSchedule() {
    const s = p();
    const after = nextPhase({ ...s });
    notifyAt('pomodoro', s.endAt, s.phase === 'work' ? 'Pause !' : 'Au travail !',
      s.phase === 'work' ? `${PHASES[after]} de ${POMO[after]} min.` : `${POMO.work} min de concentration.`);
  }

  function pomoToggle() {
    const s = p();
    if (s.endAt) {
      s.remaining = Math.max(0, s.endAt - Date.now());
      s.endAt = null;
      cancelNotify('pomodoro');
    } else {
      s.endAt = Date.now() + (s.remaining ?? phaseLength(s.phase));
      s.remaining = null;
      pomoSchedule();
    }
    changed();
  }

  function pomoAdvance(autoStart) {
    const s = p();
    s.phase = nextPhase(s);
    s.remaining = null;
    s.endAt = autoStart ? Date.now() + phaseLength(s.phase) : null;
    if (autoStart) pomoSchedule(); else cancelNotify('pomodoro');
    changed();
  }

  function pomoReset() {
    state.pomodoro = { phase: 'work', cycle: 0, endAt: null, remaining: null };
    cancelNotify('pomodoro');
    changed();
  }

  // ------------------------------------------------------------------ Rendu

  function setToggle(btn, running, label) {
    btn.innerHTML = icon(running ? 'pause' : 'play');
    btn.title = running ? 'Pause' : label || 'Démarrer';
  }

  function ring(el, fraction) {
    el.style.strokeDasharray = RING;
    el.style.strokeDashoffset = RING * (1 - Math.min(1, Math.max(0, fraction)));
  }

  function render() {
    for (const b of document.querySelectorAll('#tabs button')) b.classList.toggle('on', b.dataset.tab === state.tab);
    for (const v of ['timer', 'stopwatch', 'pomodoro']) $('#v-' + v).classList.toggle('hidden', state.tab !== v);

    // Minuteur
    const tr = timerRemaining();
    $('#timer-time').textContent = fmt.clock(tr);
    ring($('#timer-ring'), t().duration ? tr / t().duration : 0);
    setToggle($('#timer-toggle'), !!t().endAt);
    $('#timer-hint').textContent = t().endAt
      ? 'Fin à ' + fmt.time(new Date(t().endAt))
      : (t().remaining != null ? 'En pause' : 'Molette pour ajuster');
    for (const b of document.querySelectorAll('#presets button')) {
      b.classList.toggle('on', +b.dataset.min * 60000 === t().duration && !t().endAt && t().remaining == null);
    }

    // Chronomètre
    renderStopwatchTime();
    setToggle($('#sw-toggle'), !!sw().startAt);
    renderLaps();

    // Pomodoro
    const pr = pomoRemaining();
    $('#pomo-time').textContent = fmt.clock(pr);
    ring($('#pomo-ring'), pr / phaseLength(p().phase));
    $('#pomo-ring').closest('.dial').classList.toggle('break', p().phase !== 'work');
    $('#pomo-phase').textContent = PHASES[p().phase];
    setToggle($('#pomo-toggle'), !!p().endAt);
    const dots = [];
    for (let i = 0; i < POMO.cycles; i++) {
      const done = i < p().cycle % POMO.cycles || (p().phase === 'long' && i < POMO.cycles);
      const current = p().phase === 'work' && i === p().cycle % POMO.cycles;
      dots.push(h('i', { class: (done ? 'done ' : '') + (current ? 'current' : '') }));
    }
    $('#pomo-dots').replaceChildren(...dots);
  }

  function renderStopwatchTime() {
    const ms = swElapsed();
    const s = fmt.clock(ms, true);
    const [main, cs] = s.split(',');
    $('#sw-time').replaceChildren(main, h('span', { class: 'cs', text: ',' + cs }));
  }

  let lapCount = -1;
  function renderLaps() {
    const laps = sw().laps;
    if (laps.length === lapCount) return;
    lapCount = laps.length;
    const durations = laps.map((v, i) => v - (i ? laps[i - 1] : 0));
    const best = durations.length > 1 ? Math.min(...durations) : -1;
    const worst = durations.length > 1 ? Math.max(...durations) : -1;
    $('#laps').replaceChildren(...durations.map((d, i) => h('div', { class: 'lap' + (d === best ? ' best' : d === worst ? ' worst' : '') },
      h('span', { class: 'n', text: 'Tour ' + (i + 1) }),
      h('span', { class: 'd', text: fmt.clock(d, true) }),
      h('span', { class: 'total', text: fmt.clock(laps[i], true) }))).reverse());
  }

  // Boucles actives uniquement quand c'est utile (économie de CPU/GPU sur le bureau) :
  // 4 Hz pour les comptes à rebours, à chaque image pour le chronomètre affiché.
  let interval = 0;
  function updateLoops() {
    const fast = state.tab === 'stopwatch' && !!sw().startAt && !document.hidden;
    const slow = !!(t().endAt || p().endAt);
    if (fast && !raf) raf = requestAnimationFrame(frame);
    if (!fast && raf) { cancelAnimationFrame(raf); raf = 0; }
    if (slow && !interval) interval = setInterval(tick, 250);
    if (!slow && interval) { clearInterval(interval); interval = 0; }
  }

  function frame() {
    raf = requestAnimationFrame(frame);
    renderStopwatchTime();
  }

  function tick() {
    checkExpiry();
    if (state.tab !== 'stopwatch') render();
  }

  function checkExpiry() {
    const now = Date.now();
    // Une échéance dépassée depuis longtemps (application fermée entre-temps) ne sonne pas.
    if (t().endAt && now >= t().endAt) {
      const recent = now - t().endAt < 60000;
      t().endAt = null;
      t().remaining = null;
      if (recent) chime(3);
      changed();
    }
    if (p().endAt && now >= p().endAt) {
      const recent = now - p().endAt < 60000;
      if (recent) chime(2);
      pomoAdvance(recent);
    }
  }

  function changed() {
    save();
    render();
    updateLoops();
  }

  // ------------------------------------------------------------------ Démarrage

  W.ready(async (a) => {
    app = a;
    const stored = await storage.get('state', null);
    if (stored && typeof stored === 'object') {
      state = { ...state, ...stored, timer: { ...state.timer, ...stored.timer }, stopwatch: { ...state.stopwatch, ...stored.stopwatch },
        pomodoro: { ...state.pomodoro, ...stored.pomodoro } };
    }

    $('#presets').replaceChildren(...PRESETS.map((m) => h('button', { 'data-min': m, text: m + ' min', onclick: () => timerSet(m * 60000) })));
    for (const b of document.querySelectorAll('#tabs button')) b.addEventListener('click', () => { state.tab = b.dataset.tab; changed(); });
    $('#timer-toggle').addEventListener('click', timerToggle);
    $('#timer-reset').addEventListener('click', timerReset);
    $('#timer-plus').addEventListener('click', timerAddMinute);
    $('#timer-dial').addEventListener('wheel', (e) => {
      e.preventDefault();
      if (t().endAt) return;
      const step = t().duration >= 10 * 60000 ? 5 * 60000 : 60000;
      timerSet(t().duration + (e.deltaY < 0 ? step : -step));
    }, { passive: false });
    $('#sw-toggle').addEventListener('click', swToggle);
    $('#sw-lap').addEventListener('click', swLap);
    $('#sw-reset').addEventListener('click', swReset);
    $('#pomo-toggle').addEventListener('click', pomoToggle);
    $('#pomo-skip').addEventListener('click', () => pomoAdvance(!!p().endAt));
    $('#pomo-reset').addEventListener('click', pomoReset);
    window.addEventListener('keydown', (e) => {
      if (e.code !== 'Space') return;
      e.preventDefault();
      ({ timer: timerToggle, stopwatch: swToggle, pomodoro: pomoToggle })[state.tab]();
    });

    document.addEventListener('visibilitychange', () => { checkExpiry(); render(); updateLoops(); });
    checkExpiry();
    render();
    updateLoops();
  });
})();
