/* Tâches : ajout, modification en place, glisser-déposer pour réordonner, filtres. Stockage propre au widget. */
(() => {
  'use strict';
  const { $, h, icon, storage, debounce } = W;
  let items = [];
  let filter = 'all';
  let dragId = null;
  const save = debounce(() => storage.set('items', items), 200);
  const newId = () => Date.now().toString(36) + Math.random().toString(36).slice(2, 7);

  function visible() {
    if (filter === 'active') return items.filter((i) => !i.done);
    if (filter === 'done') return items.filter((i) => i.done);
    return items;
  }

  function render(enterId) {
    const list = $('#list');
    const shown = visible();
    if (!shown.length) {
      const msg = items.length === 0 ? 'Rien à faire pour l\u2019instant ✨' : filter === 'done' ? 'Aucune tâche terminée' : 'Tout est fait 🎉';
      list.replaceChildren(h('li', { class: 'empty-list', text: msg }));
    } else {
      list.replaceChildren(...shown.map((it) => row(it, it.id === enterId)));
    }
    const left = items.filter((i) => !i.done).length;
    $('#count').textContent = items.length ? `${left} / ${items.length}` : '0';
    $('#count').title = `${left} à faire`;
    $('#clear').disabled = !items.some((i) => i.done);
    for (const b of document.querySelectorAll('#filters button')) b.classList.toggle('on', b.dataset.filter === filter);
  }

  function row(it, enter) {
    const text = h('span', { class: 'text', text: it.text, contenteditable: 'plaintext-only', spellcheck: 'true' });
    text.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') { e.preventDefault(); text.blur(); }
      if (e.key === 'Escape') { text.textContent = it.text; text.blur(); }
    });
    text.addEventListener('blur', () => {
      const v = text.textContent.trim();
      if (!v) { remove(it.id); return; }
      if (v !== it.text) { it.text = v; save(); }
    });
    const li = h('li', { class: 'item' + (it.done ? ' done' : '') + (enter ? ' enter' : ''), draggable: 'true', 'data-id': it.id },
      h('input', { type: 'checkbox', class: 'check', checked: it.done, title: it.done ? 'Marquer comme à faire' : 'Marquer comme faite',
        onchange: (e) => { it.done = e.target.checked; it.doneAt = it.done ? Date.now() : undefined; save(); render(); } }),
      text,
      h('button', { class: 'icon-btn del', title: 'Supprimer', html: icon('trash'), onclick: () => remove(it.id) }));

    // Glisser-déposer pour réordonner (sauf pendant la modification du texte).
    li.addEventListener('dragstart', (e) => {
      if (document.activeElement === text) { e.preventDefault(); return; }
      dragId = it.id;
      e.dataTransfer.effectAllowed = 'move';
      e.dataTransfer.setData('text/plain', it.text);
      requestAnimationFrame(() => li.classList.add('dragging'));
    });
    li.addEventListener('dragend', () => { dragId = null; clearDropMarks(); li.classList.remove('dragging'); });
    li.addEventListener('dragover', (e) => {
      if (!dragId || dragId === it.id) return;
      e.preventDefault();
      const after = e.offsetY > li.clientHeight / 2;
      clearDropMarks();
      li.classList.add(after ? 'drop-after' : 'drop-before');
    });
    li.addEventListener('drop', (e) => {
      e.preventDefault();
      if (!dragId || dragId === it.id) return;
      const after = li.classList.contains('drop-after');
      const from = items.findIndex((x) => x.id === dragId);
      const [moved] = items.splice(from, 1);
      let to = items.findIndex((x) => x.id === it.id);
      if (after) to += 1;
      items.splice(to, 0, moved);
      save();
      render();
    });
    return li;
  }

  const clearDropMarks = () => document.querySelectorAll('.drop-before, .drop-after').forEach((el) => el.classList.remove('drop-before', 'drop-after'));

  function remove(id) {
    items = items.filter((i) => i.id !== id);
    save();
    render();
  }

  W.ready(async () => {
    const stored = await storage.get('items', null);
    items = Array.isArray(stored) ? stored.filter((i) => i && typeof i.text === 'string') : [
      { id: newId(), text: 'Glisser les widgets en mode édition (Ctrl+Alt+E)', done: false },
      { id: newId(), text: 'Choisir la ville de la météo', done: false },
      { id: newId(), text: 'Découvrir Haayaa', done: true },
    ];
    filter = (await storage.get('filter', 'all')) || 'all';

    $('#add-form').addEventListener('submit', (e) => {
      e.preventDefault();
      const input = $('#add-input');
      const v = input.value.trim();
      if (!v) return;
      const it = { id: newId(), text: v, done: false, createdAt: Date.now() };
      items.unshift(it);
      input.value = '';
      if (filter === 'done') { filter = 'all'; storage.set('filter', filter); }
      save();
      render(it.id);
    });
    for (const b of document.querySelectorAll('#filters button')) {
      b.addEventListener('click', () => { filter = b.dataset.filter; storage.set('filter', filter); render(); });
    }
    $('#clear').addEventListener('click', () => { items = items.filter((i) => !i.done); save(); render(); });
    window.addEventListener('pagehide', () => save.flush());
    render();
  });
})();
