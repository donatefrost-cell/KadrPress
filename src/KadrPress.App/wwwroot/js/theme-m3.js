(() => {
  'use strict';

  const PRESET_SEEDS = [
    { id: 'system', name: 'Обои Windows', hex: '#4F8BFF', isSystem: true },
    { id: 'lavender', name: 'Лаванда', hex: '#6750A4' },
    { id: 'ocean', name: 'Океан', hex: '#2B6CB0' },
    { id: 'sage', name: 'Шалфей', hex: '#3F6B52' },
    { id: 'terracotta', name: 'Терракота', hex: '#A44A32' },
    { id: 'amber', name: 'Янтарь', hex: '#8F6414' }
  ];

  function hexToRgb(hex) {
    const clean = String(hex || '#6750A4').replace('#', '').trim();
    const full = clean.length === 3
      ? clean.split('').map((c) => c + c).join('')
      : clean.padEnd(6, '0').slice(0, 6);
    const num = parseInt(full, 16);
    return {
      r: (num >> 16) & 255,
      g: (num >> 8) & 255,
      b: num & 255
    };
  }

  function rgbToHsl(r, g, b) {
    r /= 255; g /= 255; b /= 255;
    const max = Math.max(r, g, b);
    const min = Math.min(r, g, b);
    let h = 0, s = 0;
    const l = (max + min) / 2;
    if (max !== min) {
      const d = max - min;
      s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
      switch (max) {
        case r: h = (g - b) / d + (g < b ? 6 : 0); break;
        case g: h = (b - r) / d + 2; break;
        case b: h = (r - g) / d + 4; break;
      }
      h /= 6;
    }
    return { h: h * 360, s: s * 100, l: l * 100 };
  }

  function hslToHex(h, s, l) {
    const hue = ((h % 360) + 360) % 360;
    const sat = Math.max(0, Math.min(100, s)) / 100;
    const lig = Math.max(0, Math.min(100, l)) / 100;

    const c = (1 - Math.abs(2 * lig - 1)) * sat;
    const x = c * (1 - Math.abs(((hue / 60) % 2) - 1));
    const m = lig - c / 2;
    let r = 0, g = 0, b = 0;

    if (hue < 60) { r = c; g = x; b = 0; }
    else if (hue < 120) { r = x; g = c; b = 0; }
    else if (hue < 180) { r = 0; g = c; b = x; }
    else if (hue < 240) { r = 0; g = x; b = c; }
    else if (hue < 300) { r = x; g = 0; b = c; }
    else { r = c; g = 0; b = x; }

    const toHex = (v) => Math.round((v + m) * 255).toString(16).padStart(2, '0');
    return `#${toHex(r)}${toHex(g)}${toHex(b)}`.toUpperCase();
  }

  function buildTokens(seedHex, mode) {
    const { r, g, b } = hexToRgb(seedHex);
    const base = rgbToHsl(r, g, b);
    const h = base.h;
    const sat = Math.max(38, Math.min(82, base.s < 12 ? 52 : base.s));
    const secH = (h + 14) % 360;
    const terH = (h + 58) % 360;
    const isDark = mode !== 'light';

    if (isDark) {
      return {
        // M3 Dark Tonal Surfaces (tinted softly with seed hue)
        '--md-sys-color-surface-dim': hslToHex(h, 14, 7),
        '--md-sys-color-surface': hslToHex(h, 15, 9),
        '--md-sys-color-surface-container-lowest': hslToHex(h, 16, 6),
        '--md-sys-color-surface-container-low': hslToHex(h, 15, 12),
        '--md-sys-color-surface-container': hslToHex(h, 15, 14.5),
        '--md-sys-color-surface-container-high': hslToHex(h, 16, 18.5),
        '--md-sys-color-surface-container-highest': hslToHex(h, 16, 22.5),

        '--md-sys-color-on-surface': hslToHex(h, 14, 91),
        '--md-sys-color-on-surface-variant': hslToHex(h, 12, 74),
        '--md-sys-color-outline': hslToHex(h, 10, 56),
        '--md-sys-color-outline-variant': hslToHex(h, 12, 28),

        '--md-sys-color-primary': hslToHex(h, Math.min(85, sat + 10), 79),
        '--md-sys-color-on-primary': hslToHex(h, sat, 18),
        '--md-sys-color-primary-container': hslToHex(h, Math.max(35, sat - 10), 30),
        '--md-sys-color-on-primary-container': hslToHex(h, 85, 91),

        '--md-sys-color-secondary': hslToHex(secH, 34, 76),
        '--md-sys-color-on-secondary': hslToHex(secH, 34, 19),
        '--md-sys-color-secondary-container': hslToHex(secH, 28, 28),
        '--md-sys-color-on-secondary-container': hslToHex(secH, 42, 89),

        '--md-sys-color-tertiary': hslToHex(terH, 55, 77),
        '--md-sys-color-on-tertiary': hslToHex(terH, 48, 19),
        '--md-sys-color-tertiary-container': hslToHex(terH, 40, 28),
        '--md-sys-color-on-tertiary-container': hslToHex(terH, 70, 90),

        '--md-sys-color-error': '#FFB4AB',
        '--md-sys-color-on-error': '#690005',
        '--md-sys-color-error-container': '#93000A',
        '--md-sys-color-on-error-container': '#FFDAD6',

        '--md-sys-color-saved': '#7CE0A6',
        '--md-sys-color-saved-container': '#174A31',
        '--md-sys-color-on-saved-container': '#B7F4CE',

        '--md-sys-color-warn': '#F2C97D',
        '--md-sys-color-warn-container': '#4A3711',
        '--md-sys-color-on-warn-container': '#FDE3B0',

        '--md-sys-color-scrim': 'rgba(0, 0, 0, 0.56)',
        '--md-sys-state-hover': 'rgba(255, 255, 255, 0.08)',
        '--md-sys-state-pressed': 'rgba(255, 255, 255, 0.14)'
      };
    }

    // M3 Light Tonal Surfaces
    return {
      '--md-sys-color-surface-dim': hslToHex(h, 16, 87),
      '--md-sys-color-surface': hslToHex(h, 24, 97),
      '--md-sys-color-surface-container-lowest': '#FFFFFF',
      '--md-sys-color-surface-container-low': hslToHex(h, 22, 94.5),
      '--md-sys-color-surface-container': hslToHex(h, 20, 92),
      '--md-sys-color-surface-container-high': hslToHex(h, 18, 89.5),
      '--md-sys-color-surface-container-highest': hslToHex(h, 16, 87),

      '--md-sys-color-on-surface': hslToHex(h, 18, 12),
      '--md-sys-color-on-surface-variant': hslToHex(h, 14, 32),
      '--md-sys-color-outline': hslToHex(h, 10, 48),
      '--md-sys-color-outline-variant': hslToHex(h, 14, 78),

      '--md-sys-color-primary': hslToHex(h, sat, 40),
      '--md-sys-color-on-primary': '#FFFFFF',
      '--md-sys-color-primary-container': hslToHex(h, Math.min(88, sat + 12), 89),
      '--md-sys-color-on-primary-container': hslToHex(h, sat, 14),

      '--md-sys-color-secondary': hslToHex(secH, 28, 41),
      '--md-sys-color-on-secondary': '#FFFFFF',
      '--md-sys-color-secondary-container': hslToHex(secH, 40, 89),
      '--md-sys-color-on-secondary-container': hslToHex(secH, 32, 16),

      '--md-sys-color-tertiary': hslToHex(terH, 46, 40),
      '--md-sys-color-on-tertiary': '#FFFFFF',
      '--md-sys-color-tertiary-container': hslToHex(terH, 60, 89),
      '--md-sys-color-on-tertiary-container': hslToHex(terH, 52, 15),

      '--md-sys-color-error': '#BA1A1A',
      '--md-sys-color-on-error': '#FFFFFF',
      '--md-sys-color-error-container': '#FFDAD6',
      '--md-sys-color-on-error-container': '#410002',

      '--md-sys-color-saved': '#146C3F',
      '--md-sys-color-saved-container': '#C4F1D4',
      '--md-sys-color-on-saved-container': '#072B17',

      '--md-sys-color-warn': '#7D5700',
      '--md-sys-color-warn-container': '#FFDF9E',
      '--md-sys-color-on-warn-container': '#281A00',

      '--md-sys-color-scrim': 'rgba(18, 19, 24, 0.36)',
      '--md-sys-state-hover': 'rgba(0, 0, 0, 0.06)',
      '--md-sys-state-pressed': 'rgba(0, 0, 0, 0.12)'
    };
  }

  function applyTheme(seedId, mode, systemAccentHex) {
    const seeds = getSeeds(systemAccentHex);
    const chosen = seeds.find((s) => s.id === seedId) || seeds[0];
    const tokens = buildTokens(chosen.hex, mode);
    const root = document.documentElement;
    root.dataset.themeMode = mode === 'light' ? 'light' : 'dark';
    root.dataset.themeSeed = chosen.id;

    Object.entries(tokens).forEach(([k, v]) => {
      root.style.setProperty(k, v);
    });

    return {
      seedId: chosen.id,
      seedHex: chosen.hex,
      mode: root.dataset.themeMode,
      surfaceHex: tokens['--md-sys-color-surface']
    };
  }

  function getSeeds(systemAccentHex) {
    return PRESET_SEEDS.map((s) =>
      s.isSystem && systemAccentHex ? { ...s, hex: systemAccentHex } : { ...s }
    );
  }

  function attachRipples() {
    document.addEventListener('pointerdown', (e) => {
      const target = e.target.closest('.m3-ripple-host');
      if (!target || target.disabled) return;
      const rect = target.getBoundingClientRect();
      const size = Math.max(rect.width, rect.height) * 1.45;
      const x = e.clientX - rect.left - size / 2;
      const y = e.clientY - rect.top - size / 2;
      const wave = document.createElement('span');
      wave.className = 'm3-ripple';
      wave.style.width = `${size}px`;
      wave.style.height = `${size}px`;
      wave.style.left = `${x}px`;
      wave.style.top = `${y}px`;
      target.appendChild(wave);
      wave.addEventListener('animationend', () => wave.remove(), { once: true });
    });
  }

  window.KadrThemeM3 = {
    getSeeds,
    applyTheme,
    buildTokens,
    attachRipples
  };
})();
