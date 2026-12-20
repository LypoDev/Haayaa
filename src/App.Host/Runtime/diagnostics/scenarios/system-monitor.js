// Scénario de test du moniteur système (lecture seule).
async (t) => {
  await t.until(() => /\d/.test(t.text('#t-cpu .v')), 'valeur CPU', 6000);
  const num = (s) => parseFloat(t.text(s).replace(/\s/g, '').replace(',', '.'));
  const cpu = num('#t-cpu .v');
  t.check('CPU entre 0 et 100 %', cpu >= 0 && cpu <= 100, t.text('#t-cpu .v'));
  const mem = num('#t-mem .v');
  t.check('mémoire entre 1 et 100 %', mem > 0 && mem <= 100, t.text('#t-mem .v'));
  t.check('volumes listés', t.$$('#volumes .volume').length >= 1, t.$$('#volumes .volume').map((v) => v.title).join(' | '));
  t.check('réseau', /\d/.test(t.text('#net-down')) && /\d/.test(t.text('#net-up')), `${t.text('#net-down')} / ${t.text('#net-up')}`);

  // Les mini-graphiques se remplissent au fil des mesures (une par seconde).
  await t.sleep(2500);
  const canvas = t.$('#t-cpu canvas');
  let drawn = 0;
  if (canvas && canvas.width > 0) {
    const data = canvas.getContext('2d').getImageData(0, 0, canvas.width, canvas.height).data;
    for (let i = 3; i < data.length; i += 4) if (data[i] > 0) drawn++;
  }
  t.check('mini-graphique CPU dessiné', drawn > 20, `${drawn} pixels`);
}
