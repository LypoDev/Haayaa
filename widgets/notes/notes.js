/* Note rapide : texte et titre enregistrés automatiquement (stockage propre à cette instance). */
(() => {
  'use strict';
  const { $, h, storage, debounce } = W;
  const COLORS = [['none', 'Sans couleur'], ['yellow', 'Jaune'], ['green', 'Vert'], ['blue', 'Bleu'], ['pink', 'Rose'], ['purple', 'Violet'], ['accent', 'Couleur d\u2019accentuation']];
  let note = { title: '', text: '', color: 'yellow', size: 'm', updatedAt: 0 };
  let savedTimer = 0;

  const persist = async () => {
    note.updatedAt = Date.now();
    await storage.set('note', note);
    const el = $('#saved');
    el.textContent = 'Enregistré';
    el.style.opacity = '1';
    clearTimeout(savedTimer);
    savedTimer = setTimeout(() => { el.style.opacity = '0'; }, 1500);
  };
  const save = debounce(persist, 600);

  function applyLook() {
    $('#card').dataset.color = note.color;
    $('#card').dataset.size = note.size;
    for (const b of document.querySelectorAll('#swatches button')) b.classList.toggle('on', b.dataset.color === note.color);
    for (const b of document.querySelectorAll('#sizes button')) b.classList.toggle('on', b.dataset.size === note.size);
  }

  W.ready(async () => {
    const stored = await storage.get('note', null);
    if (stored && typeof stored === 'object') note = { ...note, ...stored };
    $('#title').value = note.title || '';
    $('#text').value = note.text || '';

    // Pastilles : mêmes couleurs que le papier (voir notes.css).
    const swatchColor = { yellow: '#ffd84d', green: '#5fd38d', blue: '#5aa9ff', pink: '#ff7eb6', purple: '#b18cff', accent: 'var(--accent)' };
    $('#swatches').replaceChildren(...COLORS.map(([c, name]) => h('button', {
      'data-color': c,
      title: name,
      style: swatchColor[c] ? { background: swatchColor[c] } : null,
      onclick: () => { note.color = c; applyLook(); save(); },
    })));
    for (const b of document.querySelectorAll('#sizes button')) b.addEventListener('click', () => { note.size = b.dataset.size; applyLook(); save(); });

    const pop = $('#popover');
    $('#palette-btn').addEventListener('click', (e) => { e.stopPropagation(); pop.classList.toggle('hidden'); });
    document.addEventListener('click', (e) => { if (!pop.contains(e.target)) pop.classList.add('hidden'); });
    document.addEventListener('keydown', (e) => { if (e.key === 'Escape') pop.classList.add('hidden'); });

    $('#text').addEventListener('input', () => { note.text = $('#text').value; save(); });
    $('#title').addEventListener('input', () => { note.title = $('#title').value; save(); });
    $('#title').addEventListener('keydown', (e) => { if (e.key === 'Enter') { e.preventDefault(); $('#text').focus(); } });
    // Tabulation : insère une indentation au lieu de quitter la zone de texte.
    $('#text').addEventListener('keydown', (e) => {
      if (e.key === 'Tab' && !e.ctrlKey && !e.altKey) {
        e.preventDefault();
        document.execCommand('insertText', false, '\t');
      }
    });
    window.addEventListener('pagehide', () => save.flush());
    window.addEventListener('blur', () => save.flush());
    applyLook();
  });
})();
