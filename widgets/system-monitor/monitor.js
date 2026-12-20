/* Moniteur système : abonnement à app.system (permission system.read), historique de 60 s par mesure. */
(() => {
  'use strict';
  const { $, h, fmt, sparkline, permissionNotice } = W;
  const CAPACITY = 60;
  const history = { cpu: [], mem: [], gpu: [], disk: [], down: [], up: [] };
  let unsubscribe = null;

  const push = (key, v) => {
    const arr = history[key];
    arr.push(Number.isFinite(v) ? v : 0);
    if (arr.length > CAPACITY) arr.shift();
  };

  function setValue(tile, value, unit) {
    tile.querySelector('.v').innerHTML = '';
    tile.querySelector('.v').append(value, unit ? h('span', { class: 'unit', text: unit }) : '');
  }

  function render(s) {
    // Processeur
    const cpu = s.cpu;
    push('cpu', cpu.usage);
    const tCpu = $('#t-cpu');
    setValue(tCpu, fmt.number(cpu.usage, 0), '%');
    const speed = cpu.speedMHz ? fmt.number(cpu.speedMHz / 1000, 2) + ' GHz · ' : '';
    tCpu.querySelector('.sub').textContent = speed + cpu.logicalProcessors + ' threads';
    tCpu.querySelector('.sub').title = cpu.name;
    const cores = tCpu.querySelector('.cores');
    if (cores.childElementCount !== cpu.cores.length) cores.replaceChildren(...cpu.cores.map(() => h('i')));
    cpu.cores.forEach((u, i) => { cores.children[i].style.height = Math.max(8, u) + '%'; });
    sparkline(tCpu.querySelector('.spark'), [{ values: history.cpu }], { max: 100, capacity: CAPACITY });

    // Mémoire
    const m = s.memory;
    push('mem', m.usage);
    const tMem = $('#t-mem');
    setValue(tMem, fmt.number(m.usage, 0), '%');
    tMem.querySelector('.sub').textContent = `${fmt.bytes(m.used, 1)} / ${fmt.bytes(m.total, 0)}`;
    sparkline(tMem.querySelector('.spark'), [{ values: history.mem, color: '#4fc3b8' }], { max: 100, capacity: CAPACITY });

    // Carte graphique (la plus utilisée si plusieurs)
    const tGpu = $('#t-gpu');
    const gpu = (s.gpus || []).slice().sort((a, b) => (b.usage || 0) - (a.usage || 0))[0];
    if (gpu) {
      push('gpu', gpu.usage ?? 0);
      setValue(tGpu, gpu.usage == null ? '—' : fmt.number(gpu.usage, 0), gpu.usage == null ? '' : '%');
      const vram = gpu.memoryUsed != null && gpu.memoryTotal ? ` · ${fmt.bytes(gpu.memoryUsed, 1)} / ${fmt.bytes(gpu.memoryTotal, 0)}` : '';
      tGpu.querySelector('.sub').textContent = shortGpu(gpu.name) + vram;
      tGpu.querySelector('.sub').title = gpu.name;
      sparkline(tGpu.querySelector('.spark'), [{ values: history.gpu, color: '#b98cff' }], { max: 100, capacity: CAPACITY });
    }
    tGpu.classList.toggle('hidden-gpu', !gpu);
    $('#t-disk').classList.toggle('wide', !gpu);

    // Disque (activité globale)
    const tDisk = $('#t-disk');
    const io = s.diskIo;
    push('disk', io ? io.activeTime : 0);
    setValue(tDisk, io ? fmt.number(io.activeTime, 0) : '—', io ? '%' : '');
    tDisk.querySelector('.sub').textContent = io ? `L ${fmt.rate(io.readBytesPerSec)} · É ${fmt.rate(io.writeBytesPerSec)}` : 'Activité indisponible';
    sparkline(tDisk.querySelector('.spark'), [{ values: history.disk, color: '#f5b942' }], { max: 100, capacity: CAPACITY });

    // Réseau
    const n = s.network;
    push('down', n.downloadBytesPerSec);
    push('up', n.uploadBytesPerSec);
    $('#net-down').textContent = fmt.rate(n.downloadBytesPerSec);
    $('#net-up').textContent = fmt.rate(n.uploadBytesPerSec);
    sparkline($('#t-net .spark'), [{ values: history.down }, { values: history.up, color: '#f08a5d', fillAlpha: 0.18 }], { capacity: CAPACITY });

    // Volumes
    $('#volumes').replaceChildren(...(s.disks || []).slice(0, 3).map((d) => {
      const pct = d.usage;
      return h('div', { class: 'volume', title: `${d.label || d.name} (${d.format})` },
        h('b', { text: d.name.replace(/\\$/, '') }),
        h('div', { class: 'bar' }, h('i', { class: pct > 92 ? 'crit' : pct > 80 ? 'warn' : '', style: { width: pct + '%' } })),
        h('span', { text: `${fmt.bytes(d.free, 0)} libres` }));
    }));

    // Batterie
    const b = s.battery;
    const chip = $('#battery');
    if (b && b.present && b.percent != null) {
      chip.classList.remove('hidden');
      chip.textContent = `${b.charging ? '⚡ ' : ''}${fmt.number(b.percent, 0)} %`;
      chip.title = b.remainingSeconds ? `Autonomie : ${fmt.clock(b.remainingSeconds * 1000)}` : (b.pluggedIn ? 'Sur secteur' : 'Batterie');
    } else {
      chip.classList.add('hidden');
    }
  }

  const shortGpu = (name) => (name || '').replace(/^(NVIDIA|AMD|Intel\(R\)|Intel)\s+/i, '').replace(/\s*\(R\)|\s*\(TM\)/gi, '');

  W.ready((app) => {
    if (!app.permissions.has('system.read')) {
      permissionNotice($('#card'), 'Informations système non autorisées',
        'Ce widget a besoin de « Informations système ». Autorisez-la dans Réglages › Widgets.');
      return;
    }
    unsubscribe = app.system.subscribe(render, (err) => permissionNotice($('#card'), 'Données système indisponibles', err.message));
    app.system.get().then(render).catch(() => {});
    window.addEventListener('pagehide', () => unsubscribe && unsubscribe());
  });
})();
