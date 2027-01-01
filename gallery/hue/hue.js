/*
 * Philips Hue (permission « hue »). Deux sources, réunies par Haayaa :
 *  - le pont Hue : allumage, luminosité et scènes de chaque pièce ;
 *  - l'application Hue Sync : synchronisation avec les jeux, la musique et la vidéo.
 * L'état affiché est toujours celui qu'elles annoncent.
 */
(() => {
  'use strict';
  const { $, $$, h, permissionNotice, sheet, storage } = W;
  const SLIDER_MS = 150; // au plus un envoi par intervalle pendant que le curseur glisse
  const OPEN = 'Ouvrir Hue Sync';
  const LINK = 'Relier le pont';

  // Pour chaque état : nom court (réglages du widget), puis titre, détail et bouton du message.
  const SYNC = {
    unknown: { short: '…', title: 'Recherche de Hue Sync…' },
    ready: { short: 'Connecté' },
    syncing: { short: 'Synchronisation en cours' },
    missing: { short: 'Non installé', title: 'Hue Sync n’est pas installé', text: 'Installez Philips Hue Sync sur ce PC pour synchroniser vos lumières.' },
    closed: { short: 'Fermé', title: 'Hue Sync est fermé', text: 'Ouvrez-le pour synchroniser vos lumières.', button: OPEN },
    starting: { short: 'Démarre…', title: 'Hue Sync démarre…' },
    locked: { short: 'À autoriser', title: 'Autorisez Haayaa dans Hue Sync', text: 'Paramètres › Préférences générales : activez «\u00a0Commande\u00a0tierce\u00a0».', button: OPEN },
    noBridge: { short: 'Pont injoignable', title: 'Hue Sync ne joint pas le pont', text: 'Vérifiez que le pont est allumé et relié au réseau.', button: OPEN },
  };
  const BRIDGE = {
    connected: { short: 'Relié', title: 'Aucune pièce avec des lumières', text: 'Créez-en une dans l’application Philips Hue.' },
    none: { short: 'Non relié', title: 'Reliez votre pont Hue', text: 'Pour allumer, éteindre et choisir une scène d’ici.', button: LINK },
    searching: { short: 'Recherche…', title: 'Recherche du pont…', button: 'Annuler' },
    press: { short: 'En attente du bouton', title: 'Appuyez sur le bouton du pont', text: 'Le gros bouton au centre du pont, dans la minute.', button: 'Annuler' },
    notFound: { short: 'Introuvable', title: 'Aucun pont trouvé', text: 'Il doit être allumé, sur le même réseau que ce PC.', button: 'Réessayer' },
    expired: { short: 'Non relié', title: 'Bouton non pressé', text: 'Réessayez, puis appuyez sur le bouton du pont.', button: 'Réessayer' },
    connecting: { short: 'Connexion…', title: 'Connexion au pont…' },
    unreachable: { short: 'Injoignable', title: 'Pont Hue injoignable', text: 'Vérifiez qu’il est allumé et relié au réseau.' },
    refused: { short: 'À relier de nouveau', title: 'Pont à relier de nouveau', text: 'Il ne reconnaît plus Haayaa.', button: LINK },
  };
  const NO_SCENE = { title: 'Aucune scène dans cette pièce', text: 'Créez-en dans l’application Philips Hue.' };

  const slider = $('#brightness');
  let app = null;
  let panel = null;
  let sync = { status: 'unknown' };
  let bridge = { status: 'connecting', rooms: [] };
  let room = null; // pièce affichée ; null tant que le pont n'est pas relié
  let roomId = null;
  let chosenView = null; // « scenes » ou « sync », retenu d'une session à l'autre
  let busy = false;
  let sliding = 0; // minuterie du geste en cours : le curseur suit la main, puis se recale sur l'état réel
  let sendTimer = 0;
  let sent = null;
  let warnTimer = 0;
  let confirmTimer = 0;

  const view = () => chosenView || (sync.status === 'missing' ? 'scenes' : 'sync');
  const canSync = () => sync.status === 'ready' || sync.status === 'syncing';
  const isLinking = () => bridge.status === 'searching' || bridge.status === 'press';
  /** Pendant la synchronisation de la pièce, la luminosité est celle de Hue Sync. */
  const followsSync = () => !room || (sync.status === 'syncing' && room.syncing);

  // ------------------------------------------------------------------ Affichage

  function render() {
    const syncing = sync.status === 'syncing';
    room = (bridge.status === 'connected' && (bridge.rooms.find((r) => r.id === roomId) || bridge.rooms[0])) || null;
    $('#card').classList.toggle('syncing', syncing);
    $('#card').classList.toggle('busy', busy);
    $('#title').textContent = room ? room.name : 'Philips Hue';
    if (!warnTimer) {
      $('#state').textContent = syncing || (room && room.syncing) ? 'Synchronisation en cours'
        : room ? room.lights + (room.lights > 1 ? ' lumières' : ' lumière')
          : canSync() ? 'Connecté au pont' : '';
    }

    renderLight();
    for (const button of $$('#modes button')) {
      const { mode } = button.dataset;
      button.classList.toggle('running', !!mode && syncing && mode === sync.mode);
      button.classList.toggle('unavailable', !!mode && !canSync());
      mark(button, mode ? view() === 'sync' && canSync() && mode === sync.mode : view() === 'scenes');
    }

    const scenes = view() === 'scenes' && !!room && room.scenes.length > 0;
    const controls = view() === 'sync' && canSync();
    $('#scenes').classList.toggle('hidden', !scenes);
    $('#sync-area').classList.toggle('hidden', !controls);
    $('#notice').classList.toggle('hidden', scenes || controls);
    if (scenes) renderScenes();
    else if (controls) renderSync(syncing);
    else renderNotice(view() === 'sync' ? SYNC[sync.status] : room ? NO_SCENE : BRIDGE[bridge.status]);
    renderSettings();
  }

  function mark(button, current) {
    button.classList.toggle('current', current);
    button.setAttribute('aria-pressed', current);
  }

  function renderLight() {
    const on = !room || room.on || followsSync();
    const brightness = followsSync() ? sync.brightness : room.brightness;
    $('#light').classList.toggle('hidden', !room && !canSync());
    $('#light').classList.toggle('dark-room', !on);
    $('#power').classList.toggle('hidden', !room);
    $('#sun').classList.toggle('hidden', !!room);
    $('#power').setAttribute('aria-pressed', on);
    $('#power').title = on ? 'Éteindre' : 'Allumer';
    slider.disabled = brightness == null;
    if (!sliding) showBrightness(on ? brightness || 0 : 0, on);
  }

  function showBrightness(value, on = true) {
    slider.value = value;
    slider.style.setProperty('--at', (slider.value - slider.min) / (slider.max - slider.min));
    $('#percent').textContent = on ? value + ' %' : 'Éteint';
  }

  function renderSync(syncing) {
    for (const button of $$('#levels button')) {
      mark(button, button.dataset.level === sync.intensity);
      button.disabled = !syncing;
    }
    $('#sync').innerHTML = busy ? 'Un instant…' : `${syncing ? 'Arrêter' : 'Démarrer'}<span class="more"> la synchronisation</span>`;
    $('#sync').disabled = busy;
  }

  function renderScenes() {
    fill($('#scenes'), room.scenes.map((s) => [s.id, s.name, s.colors]), ([id, name, colors]) => h('button',
      { dataset: { scene: id }, title: name, onclick: () => run(() => app.hue.recallScene(id)) },
      h('span', { class: 'swatch', style: { background: colors.length > 1 ? `conic-gradient(from 45deg, ${[...colors, colors[0]].join()})` : colors[0] || '' } }),
      h('span', { class: 'ellipsis', text: name })));
    for (const button of $$('#scenes button')) {
      const scene = room.scenes.find((s) => s.id === button.dataset.scene);
      mark(button, scene.active && room.on && !room.syncing);
    }
  }

  function renderNotice({ title, text, button }) {
    $('#notice-title').textContent = title;
    $('#notice-text').textContent = text || '';
    $('#notice-action').textContent = button || '';
    $('#notice-action').classList.toggle('hidden', !button);
  }

  function renderSettings() {
    $('#room-row').classList.toggle('hidden', bridge.rooms.length < 2); // une seule pièce : rien à choisir
    fill($('#room'), bridge.rooms.map((r) => [r.id, r.name]), ([id, name]) => h('option', { value: id, text: name }));
    if (room) $('#room').value = room.id;
    $('#bridge-state').textContent = BRIDGE[bridge.status].short;
    $('#bridge-action').textContent = confirmTimer ? 'Confirmer' : isLinked() ? 'Oublier' : isLinking() ? 'Annuler' : 'Relier';
    $('#bridge-action').disabled = bridge.status === 'connecting';
    $('#sync-state').textContent = SYNC[sync.status].short;
    $('#sync-open').classList.toggle('hidden', sync.status === 'missing');
  }

  /** Remplit une liste seulement si son contenu change : défilement, focus et menu ouvert sont conservés. */
  function fill(container, items, create) {
    const content = JSON.stringify(items);
    if (container.dataset.content === content) return;
    container.dataset.content = content;
    container.replaceChildren(...items.map(create));
  }

  // ------------------------------------------------------------------ Commandes

  /** Envoie une commande ; prévient si elle reste sans effet. */
  async function run(command) {
    if (busy) return;
    busy = true;
    render();
    const done = await command().catch((e) => console.warn('[hue]', e.message));
    busy = false;
    if (!done) warn('Pas de réaction');
    render();
  }

  function warn(text) {
    clearTimeout(warnTimer);
    $('#state').textContent = text;
    $('#state').classList.add('warn');
    warnTimer = setTimeout(() => {
      warnTimer = 0;
      $('#state').classList.remove('warn');
      render();
    }, 5000);
  }

  function show(view) {
    chosenView = view;
    storage.set('view', view);
    render();
  }

  function choose(mode) {
    show('sync');
    if (canSync() && !(sync.status === 'syncing' && sync.mode === mode)) run(() => app.hue.start(mode));
  }

  function sendBrightness() {
    const value = Number(slider.value);
    sendTimer = 0;
    if (value === sent) return;
    sent = value;
    (followsSync() ? app.hue.setBrightness(value) : app.hue.setLights(room.id, { brightness: value }))
      .catch((e) => console.warn('[hue]', e.message));
    sendTimer = setTimeout(sendBrightness, SLIDER_MS);
  }

  // ------------------------------------------------------------------ Association du pont

  const isLinked = () => bridge.status === 'connected' || bridge.status === 'unreachable';

  function link() {
    panel.close();
    show('scenes');
    app.hue.link();
  }

  /** Bouton du pont dans les réglages : relier, annuler, ou oublier (après confirmation). */
  function bridgeAction() {
    if (isLinking()) {
      app.hue.cancelLink();
    } else if (!isLinked()) {
      link();
    } else if (confirmTimer) {
      clearTimeout(confirmTimer);
      confirmTimer = 0;
      app.hue.unlink();
    } else {
      confirmTimer = setTimeout(() => { confirmTimer = 0; render(); }, 4000);
      render();
    }
  }

  // ------------------------------------------------------------------ Démarrage

  W.ready(async (a) => {
    app = a;
    if (!app.permissions.has('hue')) {
      permissionNotice($('#card'), 'Lumières Philips Hue non autorisées', 'Autorisez «\u00a0Lumières Philips Hue\u00a0» dans Réglages › Widgets.');
      return;
    }

    panel = sheet($('#sheet'));
    chosenView = await storage.get('view', null);
    roomId = await storage.get('room', null);

    $('#power').addEventListener('click', () => {
      const on = $('#power').getAttribute('aria-pressed') !== 'true';
      run(() => app.hue.setLights(room.id, { on }));
    });
    slider.addEventListener('input', () => {
      if (!sliding) sent = null;
      clearTimeout(sliding);
      sliding = setTimeout(() => { sliding = 0; render(); }, 1500);
      showBrightness(Number(slider.value));
      if (!sendTimer) sendBrightness();
    });
    for (const button of $$('#modes button')) {
      button.addEventListener('click', () => (button.dataset.mode ? choose(button.dataset.mode) : show('scenes')));
    }
    for (const button of $$('#levels button')) {
      button.addEventListener('click', () => run(() => app.hue.setIntensity(button.dataset.level)));
    }
    $('#sync').addEventListener('click', () => run(() => (sync.status === 'syncing' ? app.hue.stop() : app.hue.start())));
    $('#notice-action').addEventListener('click', () => {
      if (view() === 'sync') app.hue.open();
      else if (isLinking()) app.hue.cancelLink();
      else link();
    });
    $('#settings').addEventListener('click', () => panel.open());
    $('#close-settings').addEventListener('click', () => panel.close());
    $('#room').addEventListener('change', () => {
      roomId = $('#room').value;
      storage.set('room', roomId);
      render();
    });
    $('#bridge-action').addEventListener('click', bridgeAction);
    for (const button of [$('#open'), $('#sync-open')]) button.addEventListener('click', () => app.hue.open());

    const update = (state) => {
      sync = state.sync || { status: 'unknown' };
      bridge = state.bridge || { status: 'connecting', rooms: [] };
      render();
    };
    render();
    app.hue.subscribe(update, (e) => console.warn('[hue]', e.message));
    app.hue.get().then(update);
  });
})();
