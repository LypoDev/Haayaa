// Scénario de test de l'horloge (exécuté dans le widget par « Haayaa --widget-tests »).
async (t) => {
  await t.until(() => /\d{1,2}:\d{2}/.test(t.text('#hm')), 'heure affichée');
  const [, hh, mm] = t.text('#hm').match(/(\d{1,2}):(\d{2})/);
  const now = new Date();
  const diff = Math.abs(+hh * 60 + +mm - (now.getHours() * 60 + now.getMinutes()));
  t.check('heure numérique exacte', diff <= 1 || diff >= 1439, `${t.text('#hm')} (${now.toTimeString().slice(0, 5)})`);
  t.check('date affichée', t.text('#date').length > 4, t.text('#date'));
  t.check('deux fuseaux par défaut', t.$$('#zones .zone').length === 2, t.$$('#zones .zone').length);
  t.check('heures des fuseaux', t.$$('#zones .zone .t').every((z) => /\d{1,2}:\d{2}/.test(z.textContent)), t.$$('#zones .zone .t').map((z) => z.textContent).join(' | '));

  t.click('#open-settings');
  await t.until(() => t.$('#sheet').classList.contains('open'), 'réglages ouverts');
  t.click('#mode button[data-mode="analog"]');
  await t.until(() => !t.$('#analog').classList.contains('hidden'), 'mode analogique');
  t.check('aiguilles positionnées', /rotate/.test(t.$('#hand-m').style.transform) && /rotate/.test(t.$('#hand-h').style.transform), t.$('#hand-m').style.transform);
  const s1 = t.$('#hand-s').style.transform;
  await t.sleep(1150);
  t.check('trotteuse qui avance', t.$('#hand-s').style.transform !== s1, `${s1} → ${t.$('#hand-s').style.transform}`);

  // Ajout puis retrait d'un fuseau par la recherche.
  t.input('#zone-search', 'Londres');
  await t.until(() => t.$$('#zone-results button').length > 0, 'résultats de recherche');
  t.check('recherche de ville', t.$$('#zone-results button').length > 0, t.$$('#zone-results button').map((b) => b.textContent).slice(0, 3).join(' | '));
  t.click(t.$$('#zone-results button')[0]);
  await t.until(() => t.$$('#zones .zone').length === 3, 'fuseau ajouté');
  t.check('fuseau ajouté', t.$$('#zones .zone').length === 3);
  t.click(t.$$('#zone-list .zone-edit button').pop());
  await t.until(() => t.$$('#zones .zone').length === 2, 'fuseau retiré');
  t.check('fuseau retiré', t.$$('#zones .zone').length === 2);

  t.click('#mode button[data-mode="digital"]');
  await t.until(() => !t.$('#digital').classList.contains('hidden'), 'retour au mode numérique');
  t.click('#close-settings');
  await t.until(() => !t.$('#sheet').classList.contains('open'), 'réglages fermés');
  const cfg = await t.until(async () => { const c = await W.storage.get('config', null); return c && c.mode === 'digital' && c.zones.length === 2 ? c : null; }, 'réglages enregistrés', 3000);
  t.check('réglages enregistrés', !!cfg, JSON.stringify(cfg).slice(0, 160));
}
