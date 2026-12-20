// Exemple du guide : compteur enregistré (permission « storage ») et processeur (permission « system.read »).
W.ready(async (app) => {
  const value = W.$('#value');
  let count = await W.storage.get('count', 0);

  const show = () => { value.textContent = W.fmt.number(count); };
  const change = (n) => {
    count = n;
    show();
    W.storage.set('count', count); // enregistré dans le stockage propre au widget
  };

  W.$('#plus').addEventListener('click', () => change(count + 1));
  W.$('#minus').addEventListener('click', () => change(count - 1));
  W.$('#reset').addEventListener('click', () => change(0));
  show();

  // Données système : uniquement si l'utilisateur a accordé la permission (l'hôte vérifie de toute façon).
  const cpu = W.$('#cpu');
  if (app.permissions.has('system.read')) {
    app.system.subscribe((s) => { cpu.textContent = `Processeur : ${W.fmt.percent(s.cpu.usage)}`; });
  } else {
    cpu.textContent = 'Processeur : permission non accordée';
  }
});
