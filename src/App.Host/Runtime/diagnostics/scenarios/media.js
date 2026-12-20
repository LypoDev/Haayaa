// Scénario de test du lecteur multimédia (lecture seule : aucune commande n'est envoyée).
async (t) => {
  await t.until(() => t.text('#title').length > 0, 'titre ou état vide');
  t.check('titre ou « Aucun média »', t.text('#title').length > 0);
  t.check('commandes présentes', ['#prev', '#play', '#next'].every((s) => t.$(s)));
  const state = await app.media.get();
  t.check('API media.get', state === null || typeof state === 'object', state ? 'session active' : 'aucune session');
  if (state && state.title) {
    t.check('titre = session en cours', t.text('#title') === state.title, 'comparaison effectuée');
  } else {
    t.check('état vide', t.text('#title') === 'Aucun média', t.text('#title'));
  }
}
