// Scénario de test de la météo (Open-Meteo ; le réseau peut être indisponible).
async (t) => {
  const state = await t.until(() => {
    const s = t.text('#status');
    if (/^Open-Meteo/.test(s)) return 'ok';
    if (/Hors ligne|Nouvel essai/.test(s)) return 'offline';
    return null;
  }, 'chargement des prévisions', 20000);
  if (state === 'ok') {
    t.check('température actuelle', /-?\d+\s*°/.test(t.text('#temp')), t.text('#temp'));
    t.check('conditions', t.text('#cond').length > 2, t.text('#cond'));
    t.check('prévisions sur 5 jours', t.$$('#days .day').length === 5, t.$$('#days .day').length);
    t.check('icône météo', !!t.$('#icon svg'));
  } else {
    t.note('réseau indisponible : prévisions non vérifiées', t.text('#status'));
  }
  t.check('ville affichée', t.text('#city').length > 1, t.text('#city'));

  t.click('#open-settings');
  await t.until(() => t.$('#sheet').classList.contains('open'), 'réglages ouverts');
  t.check('réglages : champ de recherche', t.visible('#search'));
  t.click('#close-settings');
  await t.until(() => !t.$('#sheet').classList.contains('open'), 'réglages fermés');
}
