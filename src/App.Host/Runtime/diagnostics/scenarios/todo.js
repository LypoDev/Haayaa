// Scénario de test de la liste de tâches.
async (t) => {
  await t.until(() => t.$$('#list .item').length > 0 || t.$('#list .empty'), 'liste chargée');
  t.click('#filters button[data-filter="all"]');
  await t.sleep(60);
  const before = t.$$('#list .item').length;
  const label = 'Tâche de test ' + Date.now();
  const has = (sel) => t.$$(sel).some((li) => li.textContent.includes(label));

  t.input('#add-input', label);
  t.$('#add-form').requestSubmit();
  await t.until(() => has('#list .item'), 'tâche ajoutée');
  t.check('ajout d\u2019une tâche', t.$$('#list .item').length === before + 1, `${before} → ${t.$$('#list .item').length}`);
  t.check('champ de saisie vidé', t.$('#add-input').value === '');

  const item = t.$$('#list .item').find((li) => li.textContent.includes(label));
  t.click(item.querySelector('.check'));
  await t.until(() => has('#list .item.done'), 'tâche cochée');
  t.check('tâche cochée', has('#list .item.done'));

  t.click('#filters button[data-filter="active"]');
  await t.sleep(80);
  t.check('filtre « À faire »', !has('#list .item'));
  t.click('#filters button[data-filter="done"]');
  await t.sleep(80);
  t.check('filtre « Faites »', has('#list .item'));
  t.click('#filters button[data-filter="all"]');
  await t.sleep(80);

  const stored = await t.until(async () => {
    const items = await W.storage.get('items', null);
    return Array.isArray(items) && items.some((i) => i.text === label && i.done) ? items : null;
  }, 'tâche enregistrée', 3000);
  t.check('enregistrement (stockage du widget)', !!stored);

  const again = t.$$('#list .item').find((li) => li.textContent.includes(label));
  t.click(again.querySelector('.del'));
  await t.until(() => !has('#list .item'), 'tâche supprimée');
  t.check('suppression', t.$$('#list .item').length === before, `${t.$$('#list .item').length} / ${before}`);
  t.check('compteur', /\d/.test(t.text('#count')), t.text('#count'));
}
