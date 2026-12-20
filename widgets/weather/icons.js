/* Icônes météo en SVG (dessinées à la main) et libellés des codes WMO utilisés par Open-Meteo. */
(() => {
  'use strict';
  const SUN = '#ffc53d';
  const MOON = '#e8e4ff';
  const CLOUD = 'var(--cloud, #e9edf5)';
  const DARK_CLOUD = '#9aa3b5';
  const RAIN = '#5aa9ff';
  const SNOW = '#ffffff';
  const BOLT = '#ffd23d';

  const sun = (cx = 32, cy = 30, r = 11) => {
    let rays = '';
    for (let i = 0; i < 8; i++) {
      const a = (i * Math.PI) / 4;
      const x1 = cx + Math.cos(a) * (r + 5), y1 = cy + Math.sin(a) * (r + 5);
      const x2 = cx + Math.cos(a) * (r + 10), y2 = cy + Math.sin(a) * (r + 10);
      rays += `<line x1="${x1.toFixed(1)}" y1="${y1.toFixed(1)}" x2="${x2.toFixed(1)}" y2="${y2.toFixed(1)}"/>`;
    }
    return `<g stroke="${SUN}" stroke-width="3.2" stroke-linecap="round">${rays}</g><circle cx="${cx}" cy="${cy}" r="${r}" fill="${SUN}"/>`;
  };
  const moon = (cx = 34, cy = 28) =>
    `<path d="M${cx + 8} ${cy + 11}a14 14 0 1 1 -6 -26a11 11 0 0 0 6 26z" transform="translate(-4 0)" fill="${MOON}"/>`;
  const cloud = (dx = 0, dy = 0, fill = CLOUD, s = 1) =>
    `<path transform="translate(${dx} ${dy}) scale(${s})" d="M18 50h30a10 10 0 0 0 1-20a14 14 0 0 0-27-3a11 11 0 0 0-4 23z" fill="${fill}"/>`;
  const drops = (n = 3, color = RAIN, y = 52) => {
    let s = '';
    for (let i = 0; i < n; i++) {
      const x = 22 + i * (24 / Math.max(1, n - 1));
      s += `<line x1="${x}" y1="${y}" x2="${x - 3}" y2="${y + 8}" stroke="${color}" stroke-width="3" stroke-linecap="round"/>`;
    }
    return s;
  };
  const flakes = (n = 3) => {
    let s = '';
    for (let i = 0; i < n; i++) {
      const x = 22 + i * (24 / Math.max(1, n - 1));
      s += `<circle cx="${x}" cy="${i % 2 ? 60 : 56}" r="2.6" fill="${SNOW}" stroke="${DARK_CLOUD}" stroke-width=".8"/>`;
    }
    return s;
  };
  const bolt = () => `<path d="M33 48l-6 10h6l-4 9l11-13h-6l4-6z" fill="${BOLT}"/>`;
  const fog = () => `<g stroke="${DARK_CLOUD}" stroke-width="3" stroke-linecap="round"><line x1="14" y1="54" x2="50" y2="54"/><line x1="18" y1="60" x2="46" y2="60"/></g>`;
  const wrap = (body) => `<svg viewBox="0 0 64 64">${body}</svg>`;

  /** Icône selon le code WMO et le jour/la nuit. */
  function weatherIcon(code, isDay = true) {
    const sky = (dx, dy) => (isDay ? sun(dx, dy, 9) : moon(dx + 2, dy));
    switch (true) {
      case code === 0: return wrap(isDay ? sun() : moon());
      case code === 1: return wrap(isDay ? sun(30, 28) : moon(32, 26));
      case code === 2: return wrap(sky(24, 22) + cloud(8, 4));
      case code === 3: return wrap(cloud(-6, -6, DARK_CLOUD, .9) + cloud(4, 2));
      case code === 45 || code === 48: return wrap(cloud(2, -6) + fog());
      case code >= 51 && code <= 57: return wrap(cloud(2, -4) + drops(2));
      case code >= 61 && code <= 67: return wrap(cloud(2, -4, code >= 65 ? DARK_CLOUD : CLOUD) + drops(code >= 63 ? 3 : 2));
      case code >= 71 && code <= 77: return wrap(cloud(2, -4) + flakes(code >= 73 ? 3 : 2));
      case code >= 80 && code <= 82: return wrap(sky(24, 18) + cloud(6, -2) + drops(code >= 81 ? 3 : 2));
      case code === 85 || code === 86: return wrap(sky(24, 18) + cloud(6, -2) + flakes(code === 86 ? 3 : 2));
      case code >= 95: return wrap(cloud(2, -6, DARK_CLOUD) + bolt() + (code >= 96 ? drops(2, RAIN, 50) : ''));
      default: return wrap(cloud(2, 0));
    }
  }

  const LABELS = {
    0: 'Ciel dégagé', 1: 'Plutôt dégagé', 2: 'Partiellement nuageux', 3: 'Couvert',
    45: 'Brouillard', 48: 'Brouillard givrant',
    51: 'Bruine légère', 53: 'Bruine', 55: 'Bruine dense', 56: 'Bruine verglaçante', 57: 'Bruine verglaçante dense',
    61: 'Pluie faible', 63: 'Pluie', 65: 'Forte pluie', 66: 'Pluie verglaçante', 67: 'Forte pluie verglaçante',
    71: 'Neige faible', 73: 'Neige', 75: 'Forte neige', 77: 'Grains de neige',
    80: 'Averses', 81: 'Averses', 82: 'Violentes averses', 85: 'Averses de neige', 86: 'Fortes averses de neige',
    95: 'Orage', 96: 'Orage avec grêle', 99: 'Orage violent avec grêle',
  };

  window.WeatherIcons = Object.freeze({ weatherIcon, label: (code) => LABELS[code] || 'Conditions inconnues' });
})();
