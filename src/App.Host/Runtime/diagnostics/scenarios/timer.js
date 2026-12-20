// Scénario de test du minuteur, du chronomètre et du Pomodoro.
async (t) => {
  await t.until(() => t.$('#presets button'), 'préréglages');
  t.click('#tabs button[data-tab="timer"]');
  await t.until(() => !t.$('#v-timer').classList.contains('hidden'), 'onglet minuteur');
  t.click('#presets button[data-min="1"]');
  await t.until(() => t.text('#timer-time') === '01:00', 'minuteur réglé sur 1 min');
  t.check('préréglage 1 min', t.text('#timer-time') === '01:00', t.text('#timer-time'));
  t.click('#timer-toggle');
  await t.sleep(1300);
  const running = t.text('#timer-time');
  t.check('décompte en cours', running === '00:59' || running === '00:58', running);
  t.click('#timer-toggle');
  const paused = t.text('#timer-time');
  await t.sleep(1100);
  t.check('pause', t.text('#timer-time') === paused, `${paused} → ${t.text('#timer-time')}`);
  t.click('#timer-reset');
  await t.until(() => t.text('#timer-time') === '01:00', 'réinitialisation');
  t.check('réinitialisation', t.text('#timer-time') === '01:00');

  t.click('#tabs button[data-tab="stopwatch"]');
  await t.until(() => !t.$('#v-stopwatch').classList.contains('hidden'), 'onglet chrono');
  t.click('#sw-toggle');
  await t.sleep(450);
  t.click('#sw-lap');
  await t.sleep(250);
  t.click('#sw-toggle');
  const m = t.text('#sw-time').match(/(\d+):(\d+),(\d+)/);
  const ms = m ? (+m[1] * 60 + +m[2]) * 1000 + +m[3] * 10 : -1;
  t.check('chronomètre', ms >= 500 && ms < 3000, t.text('#sw-time'));
  t.check('tour enregistré', t.$$('#laps .lap').length === 1, t.$$('#laps .lap').length);
  t.click('#sw-reset');
  await t.until(() => t.text('#sw-time').startsWith('00:00,00'), 'chrono remis à zéro');
  t.check('chrono remis à zéro', t.$$('#laps .lap').length === 0, t.text('#sw-time'));

  t.click('#tabs button[data-tab="pomodoro"]');
  await t.until(() => !t.$('#v-pomodoro').classList.contains('hidden'), 'onglet Pomodoro');
  t.check('Pomodoro : 25 min de travail', t.text('#pomo-time') === '25:00', `${t.text('#pomo-time')} · ${t.text('#pomo-phase')}`);
  t.check('Pomodoro : 4 cycles', t.$$('#pomo-dots > *').length === 4, t.$$('#pomo-dots > *').length);
  t.click('#tabs button[data-tab="timer"]');
}
