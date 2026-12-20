/* Lecteur média : session multimédia de Windows (permission « media »), position extrapolée localement. */
(() => {
  'use strict';
  const { $, icon, fmt, permissionNotice } = W;
  let state = null;
  let receivedAt = 0;
  let tick = 0;
  let app = null;

  function position() {
    if (!state || state.positionSeconds == null) return null;
    let p = state.positionSeconds;
    if (state.status === 'playing') p += (Date.now() - receivedAt) / 1000;
    if (state.durationSeconds) p = Math.min(p, state.durationSeconds);
    return Math.max(0, p);
  }

  function render(s) {
    if (s !== undefined) {
      state = s;
      receivedAt = Date.now();
    }
    const has = !!(state && (state.title || state.artist));
    $('#title').textContent = has ? state.title || 'Sans titre' : 'Aucun média';
    $('#artist').textContent = has ? [state.artist, state.album].filter(Boolean).join(' — ') || '\u00a0' : 'Lancez une musique ou une vidéo';
    $('#source').textContent = has && state.appName ? state.appName : 'Lecture en cours';
    $('#title').title = $('#title').textContent;
    $('#artist').title = $('#artist').textContent;

    const art = $('#art');
    const thumb = has && state.thumbnail ? state.thumbnail : null;
    art.style.backgroundImage = thumb ? `url("${thumb}")` : '';
    art.classList.toggle('has-image', !!thumb);
    $('#glow').style.backgroundImage = thumb ? `url("${thumb}")` : '';
    $('#glow').classList.toggle('on', !!thumb);

    const playing = has && state.status === 'playing';
    const play = $('#play');
    play.innerHTML = icon(playing ? 'pause' : 'play');
    play.title = playing ? 'Pause' : 'Lecture';
    play.disabled = !has || !(playing ? state.canPause : state.canPlay);
    $('#prev').disabled = !has || !state.canPrevious;
    $('#next').disabled = !has || !state.canNext;
    renderProgress();
    clearInterval(tick);
    if (playing && state.durationSeconds) tick = setInterval(renderProgress, 500);
  }

  function renderProgress() {
    const pos = position();
    const dur = state && state.durationSeconds;
    const ok = pos != null && dur > 0;
    $('#progress').classList.toggle('hidden-progress', !ok);
    if (!ok) return;
    $('#pos').textContent = fmt.clock(pos * 1000);
    $('#dur').textContent = fmt.clock(dur * 1000);
    $('#bar').style.width = Math.min(100, (pos / dur) * 100) + '%';
  }

  async function control(action) {
    try {
      await app.media.control(action);
    } catch (e) {
      console.warn('[média]', e.message);
    }
  }

  W.ready((a) => {
    app = a;
    if (!app.permissions.has('media')) {
      permissionNotice($('#card'), 'Contrôle multimédia non autorisé',
        'Autorisez « Contrôle multimédia » dans Réglages › Widgets.');
      return;
    }
    $('#play').addEventListener('click', () => control('playPause'));
    $('#prev').addEventListener('click', () => control('previous'));
    $('#next').addEventListener('click', () => control('next'));
    app.media.subscribe((s) => render(s || null), (err) => console.warn('[média]', err.message));
    app.media.get().then((s) => render(s || null)).catch(() => render(null));
  });
})();
