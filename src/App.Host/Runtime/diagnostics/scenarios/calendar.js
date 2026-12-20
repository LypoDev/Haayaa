// Scénario de test du calendrier.
async (t) => {
  await t.until(() => t.$$('#grid .day').length >= 28, 'grille du mois');
  const now = new Date();
  const monthName = (d) => new Intl.DateTimeFormat(W.fmt.locale, { month: 'long' }).format(d).toLowerCase();
  const today = t.$('#grid .day.today');
  t.check('aujourd\u2019hui mis en évidence', today && +today.textContent === now.getDate(), today && today.textContent);
  const title = t.text('#month');
  t.check('titre du mois courant', title.toLowerCase().includes(monthName(now)) && title.includes(String(now.getFullYear())), title);
  t.check('numéros de semaine ISO', t.$$('#grid .wk').length >= 4, t.$$('#grid .wk').length);

  t.click('#next');
  await t.until(() => t.text('#month') !== title, 'mois suivant');
  const next = new Date(now.getFullYear(), now.getMonth() + 1, 1);
  t.check('navigation : mois suivant', t.text('#month').toLowerCase().includes(monthName(next)), t.text('#month'));
  t.click('#prev');
  await t.until(() => t.text('#month') === title, 'retour au mois courant');
  t.check('navigation : retour', t.text('#month') === title);

  // Jours fériés français : on avance jusqu'en décembre et on vérifie Noël.
  for (let i = 0; i < 12 && t.$$('#grid .day:not(.out)').length && !t.text('#month').toLowerCase().includes(monthName(new Date(2000, 11, 1))); i++) {
    t.click('#next');
    await t.sleep(20);
  }
  const xmas = t.$$('#grid .day:not(.out)').find((d) => d.textContent === '25');
  if ((W.fmt.locale || '').startsWith('fr')) {
    t.check('25 décembre férié', xmas && xmas.classList.contains('holiday'), xmas && xmas.title);
  } else {
    t.note('jours fériés français non affichés (langue ' + W.fmt.locale + ')');
  }
  t.click(xmas);
  await t.until(() => /25/.test(t.text('#footer')), 'pied de page');
  t.check('sélection d\u2019un jour', /25/.test(t.text('#footer')) && /semaine/.test(t.text('#footer')), t.text('#footer'));
}
