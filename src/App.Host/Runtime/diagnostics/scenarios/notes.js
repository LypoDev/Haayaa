// Scénario de test des notes rapides.
async (t) => {
  await t.until(() => t.$('#text'), 'zone de texte');
  const original = await W.storage.get('note', null);
  const text = 'Note de test ' + Date.now();
  t.input('#text', text);
  await t.until(() => t.text('#saved') === 'Enregistré' && t.$('#saved').style.opacity === '1', 'indicateur « Enregistré »', 3000);
  t.check('indicateur « Enregistré »', true);
  const note = await W.storage.get('note', null);
  t.check('note enregistrée', note && note.text === text, JSON.stringify(note).slice(0, 160));

  t.click('#palette-btn');
  await t.until(() => t.visible('#popover'), 'palette ouverte');
  const before = t.$('#card').dataset.color;
  const other = t.$$('#swatches button').find((b) => b.dataset.color !== before);
  t.click(other);
  await t.sleep(80);
  t.check('couleur du papier', t.$('#card').dataset.color !== before, `${before} → ${t.$('#card').dataset.color}`);
  const size = t.$$('#sizes button').find((b) => b.dataset.size === 'l');
  t.click(size);
  await t.sleep(80);
  t.check('taille du texte', t.$('#card').dataset.size === 'l', t.$('#card').dataset.size);

  // Remise en état (le test ne laisse pas de trace visible).
  if (original) {
    t.click(t.$$('#swatches button').find((b) => b.dataset.color === original.color) || other);
    t.click(t.$$('#sizes button').find((b) => b.dataset.size === original.size) || size);
    t.input('#text', original.text || '');
  } else {
    t.click(t.$$('#sizes button').find((b) => b.dataset.size === 'm') || size);
    t.input('#text', '');
  }
  t.click('#palette-btn');
}
