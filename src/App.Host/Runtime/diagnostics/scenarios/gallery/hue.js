// Scénario de test de Philips Hue. L'hôte remplace le pont et Hue Sync par des faux : aucune vraie lumière n'est touchée.
async (t) => {
  const pressed = (group) => t.$$(`#${group} button.current`).map((b) => b.dataset.mode || b.dataset.view || b.dataset.level || b.title).join();
  const syncing = () => t.$('#card').classList.contains('syncing');
  const idle = () => !t.$('#sync').disabled;
  const room = async (id) => (await app.hue.get()).bridge.rooms.find((r) => r.id === id);
  const mode = (name) => t.click(`#modes [data-mode="${name}"]`);
  const scenes = () => t.click('#modes [data-view="scenes"]');

  // ---- Hue Sync seul : le pont n'est pas encore relié
  await t.until(() => t.visible('#sync-area'), 'liaison avec Hue Sync');
  t.check('à l\u2019arrêt', t.text('#state') === 'Connecté au pont' && !syncing(), t.text('#state'));
  t.check('luminosité de Hue Sync', t.$('#brightness').value === '56' && t.text('#percent') === '56 %', t.text('#percent'));
  t.check('allumage réservé au pont', !t.visible('#power') && t.visible('#sun'));
  t.check('intensité réglable seulement pendant la synchronisation', t.$$('#levels button').every((b) => b.disabled));
  const [card, sync, disc] = ['#card', '#sync', '.disc'].map((s) => t.$(s).getBoundingClientRect());
  t.check('tout tient dans la carte', sync.bottom < card.bottom - 8 && Math.abs(disc.width - disc.height) < 1,
    `bouton à ${Math.round(card.bottom - sync.bottom)} px du bord, rond de ${Math.round(disc.width)} × ${Math.round(disc.height)}`);

  mode('games');
  await t.until(() => syncing() && pressed('modes') === 'games' && idle(), 'démarrage en mode Jeux');
  t.check('un mode démarre la synchronisation', /Arrêter/.test(t.text('#sync')), t.text('#sync'));
  t.check('intensité propre au mode', pressed('levels') === 'high', pressed('levels'));
  mode('music');
  await t.until(() => pressed('modes') === 'music' && idle(), 'mode Musique');
  t.check('changement de mode sans arrêt', syncing());
  t.click('#levels [data-level="extreme"]');
  await t.until(() => pressed('levels') === 'extreme' && idle(), 'intensité extrême');
  t.check('changement d\u2019intensité', pressed('levels') === 'extreme');

  // Le curseur glisse vite : seule la dernière valeur compte.
  for (let value = 50; value >= 20; value -= 2) {
    t.input('#brightness', value);
    await t.sleep(12);
  }
  await t.until(async () => (await app.hue.get()).sync.brightness === 20, 'luminosité 20 %');
  await t.sleep(1700);
  t.check('luminosité du curseur atteinte', t.$('#brightness').value === '20', t.text('#percent'));
  t.click('#sync');
  await t.until(() => !syncing() && idle(), 'arrêt');
  t.check('arrêt', /Démarrer/.test(t.text('#sync')) && pressed('modes') === 'music', t.text('#sync'));

  // ---- Association du pont
  scenes();
  t.check('pont à relier', t.text('#notice-title') === 'Reliez votre pont Hue' && t.text('#notice-action') === 'Relier le pont', t.text('#notice-title'));
  t.click('#notice-action');
  await t.until(() => /Appuyez sur le bouton/.test(t.text('#notice-title')), 'attente du bouton');
  t.check('annulation possible', t.text('#notice-action') === 'Annuler');
  await t.until(() => t.visible('#scenes'), 'pont relié', 10000);
  t.check('pièce synchronisée affichée d\u2019abord', t.text('#title') === 'Bureau' && t.text('#state') === '2 lumières', `${t.text('#title')}, ${t.text('#state')}`);
  t.check('scènes de la pièce', t.$$('#scenes button').length === 3 && pressed('scenes') === 'Lecture', pressed('scenes'));
  t.check('couleurs des scènes', t.$$('.swatch').every((s) => /gradient|rgb/.test(s.style.background)), t.$('.swatch').style.background);
  const secret = JSON.stringify(await app.hue.get());
  t.check('ni clé ni adresse du pont', !/127\.0\.0\.1|001788|key|host/i.test(secret));

  // ---- Allumage, luminosité, scènes
  t.click('#power');
  await t.until(() => t.text('#percent') === 'Éteint', 'extinction');
  t.check('extinction', t.$('#power').getAttribute('aria-pressed') === 'false' && !(await room('room-bureau')).on);
  await t.sleep(1000);
  t.click('#power');
  await t.until(() => t.text('#percent') === '70 %', 'allumage');
  t.check('allumage', (await room('room-bureau')).on);
  t.input('#brightness', 35);
  await t.until(async () => (await room('room-bureau')).brightness === 35, 'luminosité de la pièce');
  t.check('luminosité de la pièce', true);
  t.click('#scenes [data-scene="scene-aurore"]');
  await t.until(() => pressed('scenes') === 'Aurore boréale', 'scène');
  t.check('scène appliquée', pressed('scenes') === 'Aurore boréale', pressed('scenes'));

  // ---- Une scène pendant la synchronisation l'arrête d'abord
  mode('music');
  await t.until(async () => syncing() && (await room('room-bureau')).syncing, 'musique');
  scenes();
  t.check('aucune scène active pendant la synchronisation', pressed('scenes') === '', pressed('scenes'));
  await t.sleep(300);
  t.click('#scenes [data-scene="scene-savane"]');
  await t.until(() => !syncing() && pressed('scenes') === 'Coucher de soleil sur la savane', 'scène pendant la musique', 9000);
  t.check('la scène remplace la synchronisation', !syncing());

  // ---- Réglages du widget : autre pièce, puis oubli du pont
  t.click('#settings');
  await t.until(() => t.$('#sheet.open'), 'réglages');
  t.check('plusieurs pièces : une liste', t.visible('#room-row'));
  t.check('pièces, et maison entière en dernier', t.$$('#room option').map((o) => o.textContent).join() === 'Bureau,Salon,Toute la maison', t.$$('#room option').map((o) => o.textContent).join());
  t.$('#room').value = 'room-salon';
  t.$('#room').dispatchEvent(new Event('change', { bubbles: true }));
  t.check('autre pièce', t.text('#title') === 'Salon' && t.text('#percent') === 'Éteint' && t.text('#state') === '1 lumière', t.text('#title'));
  t.check('pièce retenue', (await app.storage.get('room')) === 'room-salon');
  t.click('#bridge-action');
  t.check('oubli à confirmer', t.text('#bridge-action') === 'Confirmer' && t.text('#title') === 'Salon');
  t.click('#bridge-action');
  await t.until(() => t.text('#bridge-state') === 'Non relié', 'oubli du pont');
  t.check('pont oublié', t.text('#title') === 'Philips Hue' && !t.visible('#power'), t.text('#title'));

  let refused = 0;
  for (const call of [() => app.hue.start('disco'), () => app.hue.setLights('room-bureau', { brightness: 300 }), () => app.hue.setLights('room-bureau', { on: 'non' }), () => app.hue.setIntensity()]) {
    try { await call(); } catch (e) { refused += e.code === 'invalid_params'; }
  }
  t.check('valeurs incorrectes refusées', refused === 4, refused);
  t.check('pont oublié : commande sans effet', (await app.hue.setLights('room-bureau', { on: true })) === false);

  // ---- Messages : états annoncés par l'hôte, simulés ici
  const announce = (data) => chrome.webview.dispatchEvent(new MessageEvent('message', { data: { event: 'hue.update', data } }));
  t.click('#close-settings');
  const messages = [];
  for (const [status, title, button] of [['none', 'Reliez', true], ['searching', 'Recherche', true], ['press', 'Appuyez', true], ['notFound', 'Aucun pont', true],
    ['expired', 'non pressé', true], ['connecting', 'Connexion', false], ['unreachable', 'injoignable', false], ['refused', 'de nouveau', true]]) {
    announce({ sync: { status: 'closed' }, bridge: { status, rooms: [] } });
    if (!t.text('#notice-title').includes(title) || t.visible('#notice-action') !== button || t.visible('#light')) messages.push(status);
  }
  mode('music');
  for (const [status, title, button] of [['missing', 'pas installé', false], ['closed', 'fermé', true], ['starting', 'démarre', false], ['locked', 'Autorisez', true], ['noBridge', 'ne joint pas', true]]) {
    announce({ sync: { status }, bridge: { status: 'none', rooms: [] } });
    if (!t.text('#notice-title').includes(title) || t.visible('#notice-action') !== button) messages.push(status);
  }
  announce({ sync: { status: 'closed' }, bridge: { status: 'connected', rooms: [{ id: 'seule', name: 'Bureau', lights: 2, on: true, brightness: 50, syncing: false, scenes: [] }] } });
  t.check('une seule pièce : pas de liste', !t.visible('#room-row') && t.text('#title') === 'Bureau', t.text('#title'));
  t.check('chaque état est expliqué', messages.length === 0, messages.join());

  // ---- Pont relié de nouveau, pour le rendu (--capture-widgets)
  announce(await app.hue.get());
  await app.storage.remove('room');
  scenes();
  t.click('#notice-action');
  await t.until(() => t.visible('#scenes'), 'nouvelle association', 10000);
  t.$('#room').value = 'room-bureau';
  t.$('#room').dispatchEvent(new Event('change', { bubbles: true }));
  t.click('#scenes [data-scene="scene-aurore"]');
  await t.until(() => pressed('scenes') === 'Aurore boréale', 'scène finale');
}
