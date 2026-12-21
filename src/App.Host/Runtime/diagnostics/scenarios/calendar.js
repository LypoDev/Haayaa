// Scénario de test du calendrier.
async (t) => {
  await t.until(() => t.$$('#grid .day').length >= 28, 'grille du mois');
  const now = new Date();
  const monthName = (d) => new Intl.DateTimeFormat(W.fmt.locale, { month: 'long' }).format(d).toLowerCase();
  const iso = (d) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
  const today = t.$('#grid .day.today');
  t.check('aujourd\u2019hui mis en évidence', today && +today.firstChild.textContent === now.getDate(), today && today.textContent);
  const title = t.text('#month');
  t.check('titre du mois courant', title.toLowerCase().includes(monthName(now)) && title.includes(String(now.getFullYear())), title);
  t.check('numéros de semaine ISO', t.$$('#grid .wk').length >= 4, t.$$('#grid .wk').length);

  // Agendas : l'hôte a importé un agenda de test (trois événements aujourd'hui, dont un hebdomadaire).
  if (app.permissions.has('calendars.read')) {
    const dots = () => t.$$('#grid .day.today .dots i.ev').length;
    await t.until(() => dots() >= 2, 'pastilles des événements du jour');
    t.check('pastilles des agendas', dots() >= 2, dots());
    t.check('événement dans le pied de page', /de test/.test(t.text('#footer')), t.text('#footer'));
    t.click('#footer');
    await t.until(() => t.$('#day-sheet.open'), 'liste du jour');
    const titles = t.$$('#day-events .event:not(.holiday) .ev-title').map((e) => e.textContent).filter((s) => / de test$/.test(s)).join(' | ');
    t.check('événements du jour (journée entière en premier)', titles === 'Journée de test | Hebdo de test | Réunion de test', titles);
    const meta = t.$$('#day-events .event .ev-meta').map((e) => e.textContent).join(' | ');
    t.check('horaires et lieu', /10:00\s*–\s*11:00 · Salle 1/.test(meta) && /Journée/.test(meta), meta);
    t.click('#close-day');
    await t.until(() => !t.$('#day-sheet.open'), 'fermeture de la liste du jour');
    const nextWeek = t.$(`#grid .day[data-date="${iso(new Date(now.getFullYear(), now.getMonth(), now.getDate() + 7))}"]`);
    if (nextWeek) t.check('répétition hebdomadaire', nextWeek.classList.contains('has-events'), nextWeek.title);
    const list = await app.calendars.list();
    t.check('agenda listé, sans adresse', list.filter((c) => c.name === 'Agenda de test').length === 1 && list.every((c) => !('url' in c) && !('path' in c)), JSON.stringify(list));
    let rejected = false;
    try { await app.calendars.events('2026-01-01', '2028-01-01'); } catch { rejected = true; }
    t.check('période trop longue refusée', rejected);
  } else {
    t.note('agendas : permission non accordée');
  }

  t.click('#next');
  await t.until(() => t.text('#month') !== title, 'mois suivant');
  const next = new Date(now.getFullYear(), now.getMonth() + 1, 1);
  t.check('navigation : mois suivant', t.text('#month').toLowerCase().includes(monthName(next)), t.text('#month'));
  t.click('#prev');
  await t.until(() => t.text('#month') === title, 'retour au mois courant');
  t.check('navigation : retour', t.text('#month') === title);
  if (app.permissions.has('calendars.read')) {
    // Régression : mois suivant puis retour aussitôt, la réponse du mois suivant arrivait en dernier et l'emportait.
    t.click('#next');
    t.click('#prev');
    await t.sleep(700);
    const dots = t.$$('#grid .day.today .dots i.ev').length;
    t.check('événements du mois affiché après un aller-retour rapide', dots >= 2, dots);
  }

  // Jours fériés français : on avance jusqu'en décembre et on vérifie Noël.
  for (let i = 0; i < 12 && t.$$('#grid .day:not(.out)').length && !t.text('#month').toLowerCase().includes(monthName(new Date(2000, 11, 1))); i++) {
    t.click('#next');
    await t.sleep(20);
  }
  const xmas = t.$$('#grid .day:not(.out)').find((d) => d.firstChild.textContent === '25');
  if ((W.fmt.locale || '').startsWith('fr')) {
    t.check('25 décembre férié', xmas && xmas.classList.contains('holiday'), xmas && xmas.title);
  } else {
    t.note('jours fériés français non affichés (langue ' + W.fmt.locale + ')');
  }
  t.click(xmas);
  await t.until(() => /25/.test(t.text('#footer')), 'pied de page');
  const footer = t.text('#footer');
  t.check('sélection d\u2019un jour', /25/.test(footer) && (/semaine/.test(footer) || t.$('#grid .day.selected.has-events')), footer);
}
