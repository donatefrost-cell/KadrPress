(() => {
  'use strict';

  const hasWebView = !!(window.chrome && window.chrome.webview);

  const state = {
    capabilities: null,
    ffmpeg: null,
    integration: null,
    presets: [],
    activePresetId: null,
    queue: [],
    selectedItemId: null,
    isEncoding: false,
    settings: defaultSettings(),
    defaultOutputFolder: 'Видео\\КадрПресс',
    windowsAccentHex: '#4F8BFF',
    themeSeed: 'system',
    themeMode: 'dark',
    estimate: null,
    useThumbFallback: false,
    suggestedRes: null,
    loadedMonitorItemId: null,
    loadedMonitorUrl: null,
    currentTimeSec: 0,
    isScrubbing: false,
    playbackRafId: null,
    lastTimeLabel: '',
    lastPctStr: ''
  };

  function defaultSettings() {
    return {
      mode: 'QualityCrf',
      targetSizeMb: 24.5,
      targetPercent: 35,
      manualBitrateKbps: 2500,
      qualityLevel: 72,
      acceleration: 'AutoGpu',
      videoCodec: 'H265',
      container: 'Mp4',
      speed: 'Balanced',
      resolution: 'Original',
      customWidth: 1280,
      customHeight: 720,
      preventUpscale: true,
      fpsMode: 'Original',
      targetFps: 30,
      bitDepth: 'Bit8',
      hdrToSdr: false,
      fastStart: true,
      audioMode: 'Encode',
      audioCodec: 'Aac',
      audioBitrateKbps: 128,
      audioChannels: 'Stereo',
      normalizeAudio: false,
      audioStreamIndex: 0,
      trimStartSeconds: null,
      trimEndSeconds: null,
      rotation: 'None',
      flipHorizontal: false,
      flipVertical: false,
      denoise: 'Off',
      stripMetadata: false,
      stripSubtitles: false,
      outputAction: 'SaveCopy',
      copySuffix: '_compressed',
      outputFolderMode: 'DedicatedFolder',
      customOutputFolder: '',
      recycleOriginalOnReplace: true,
      autoCopyToClipboard: false
    };
  }

  const ENUM_FIX_MAP = {
    mode: { targetSizeMb: 'TargetSizeMb', qualityCrf: 'QualityCrf', targetPercent: 'TargetPercent', manualBitrateKbps: 'ManualBitrateKbps' },
    acceleration: { autoGpu: 'AutoGpu', cpuOnly: 'CpuOnly' },
    videoCodec: { h264: 'H264', h265: 'H265', av1: 'Av1', vp9: 'Vp9' },
    container: { mp4: 'Mp4', mkv: 'Mkv', webm: 'Webm' },
    speed: { fastest: 'Fastest', fast: 'Fast', balanced: 'Balanced', slow: 'Slow', best: 'Best' },
    resolution: { original: 'Original', p2160: 'P2160', p1440: 'P1440', p1080: 'P1080', p720: 'P720', p480: 'P480', p360: 'P360', custom: 'Custom' },
    fpsMode: { original: 'Original', cap: 'Cap', exact: 'Exact' },
    bitDepth: { bit8: 'Bit8', bit10: 'Bit10' },
    audioMode: { encode: 'Encode', copy: 'Copy', mute: 'Mute' },
    audioCodec: { aac: 'Aac', opus: 'Opus', mp3: 'Mp3' },
    audioChannels: { original: 'Original', stereo: 'Stereo', mono: 'Mono' },
    rotation: { none: 'None', cw90: 'Cw90', ccw90: 'Ccw90', rot180: 'Rot180' },
    denoise: { off: 'Off', light: 'Light', medium: 'Medium' },
    outputAction: { saveCopy: 'SaveCopy', replaceOriginal: 'ReplaceOriginal' },
    outputFolderMode: { dedicatedFolder: 'DedicatedFolder', customFolder: 'CustomFolder', sameFolder: 'SameFolder' }
  };

  function normalizeSettings(raw) {
    const merged = { ...defaultSettings(), ...(raw || {}) };
    Object.entries(ENUM_FIX_MAP).forEach(([key, map]) => {
      const val = merged[key];
      if (typeof val === 'string' && map[val]) {
        merged[key] = map[val];
      }
    });
    return merged;
  }

  const $ = (id) => document.getElementById(id);

  function post(type, payload = {}) {
    if (hasWebView) {
      window.chrome.webview.postMessage({ type, ...payload });
    }
  }

  function formatBytes(bytes) {
    if (!bytes || bytes <= 0) return '0 МБ';
    if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(0)} КБ`;
    const mb = bytes / (1024 * 1024);
    if (mb >= 1024) return `${(mb / 1024).toFixed(2)} ГБ`;
    return `${mb.toFixed(mb >= 100 ? 1 : 2)} МБ`;
  }

  function formatTime(sec) {
    const s = Math.max(0, Number(sec) || 0);
    const m = Math.floor(s / 60);
    const rem = s - m * 60;
    return `${String(m).padStart(2, '0')}:${rem.toFixed(1).padStart(4, '0')}`;
  }

  function parseTime(str) {
    const clean = String(str || '').trim();
    if (!clean) return null;
    if (clean.includes(':')) {
      const parts = clean.split(':').map(Number);
      if (parts.some(Number.isNaN)) return null;
      if (parts.length === 2) return parts[0] * 60 + parts[1];
      if (parts.length === 3) return parts[0] * 3600 + parts[1] * 60 + parts[2];
      return null;
    }
    const n = Number(clean);
    return Number.isFinite(n) && n >= 0 ? n : null;
  }

  function showToast(message, kind = 'info') {
    const stack = $('toastStack');
    const el = document.createElement('div');
    el.className = `toast ${kind}`;
    el.textContent = message;
    stack.appendChild(el);
    setTimeout(() => {
      el.style.opacity = '0';
      el.style.transition = 'opacity 180ms ease';
      setTimeout(() => el.remove(), 200);
    }, 3600);
  }

  // Resolve current copy destination folder for display & Open Folder
  function getActiveCopyFolderPath() {
    const s = state.settings;
    if (s.outputFolderMode === 'CustomFolder' && s.customOutputFolder) {
      return s.customOutputFolder;
    }
    if (s.outputFolderMode === 'SameFolder') {
      const item = getSelectedItem();
      if (item?.filePath) {
        const idx = Math.max(item.filePath.lastIndexOf('\\'), item.filePath.lastIndexOf('/'));
        if (idx > 0) return item.filePath.slice(0, idx);
      }
      return 'Папка исходного видео';
    }
    return state.defaultOutputFolder;
  }

  function applyAndPersistTheme(seedId, mode, notifyHost = true) {
    state.themeSeed = seedId || 'system';
    state.themeMode = mode === 'light' ? 'light' : 'dark';
    const applied = window.KadrThemeM3.applyTheme(state.themeSeed, state.themeMode, state.windowsAccentHex);
    renderThemeControls();
    if (notifyHost) {
      post('theme:update', {
        themeSeed: state.themeSeed,
        themeMode: state.themeMode,
        surfaceHex: applied.surfaceHex
      });
    }
  }

  function renderThemeControls() {
    const seeds = window.KadrThemeM3.getSeeds(state.windowsAccentHex);
    const active = seeds.find((s) => s.id === state.themeSeed) || seeds[0];
    $('themeActiveName').textContent = active.name;

    const icon = $('iconThemeMode');
    if (state.themeMode === 'light') {
      icon.innerHTML = '<path d="M12 7c-2.76 0-5 2.24-5 5s2.24 5 5 5 5-2.24 5-5-2.24-5-5-5zM2 13h2c.55 0 1-.45 1-1s-.45-1-1-1H2c-.55 0-1 .45-1 1s.45 1 1 1zm18 0h2c.55 0 1-.45 1-1s-.45-1-1-1h-2c-.55 0-1 .45-1 1s.45 1 1 1zM11 2v2c0 .55.45 1 1 1s1-.45 1-1V2c0-.55-.45-1-1-1s-1 .45-1 1zm0 18v2c0 .55.45 1 1 1s1-.45 1-1v-2c0-.55-.45-1-1-1s-1 .45-1 1zM5.99 4.58a.996.996 0 0 0-1.41 0 .996.996 0 0 0 0 1.41l1.06 1.06c.39.39 1.03.39 1.41 0s.39-1.03 0-1.41L5.99 4.58zm12.37 12.37a.996.996 0 0 0-1.41 0 .996.996 0 0 0 0 1.41l1.06 1.06c.39.39 1.03.39 1.41 0a.996.996 0 0 0 0-1.41l-1.06-1.06zm1.06-10.96a.996.996 0 0 0 0-1.41.996.996 0 0 0-1.41 0l-1.06 1.06c-.39.39-.39 1.03 0 1.41s1.03.39 1.41 0l1.06-1.06zM7.05 18.36a.996.996 0 0 0 0-1.41.996.996 0 0 0-1.41 0l-1.06 1.06c-.39.39-.39 1.03 0 1.41s1.03.39 1.41 0l1.06-1.06z"/>';
    } else {
      icon.innerHTML = '<path d="M12 3a9 9 0 1 0 9 9c0-.46-.04-.92-.1-1.36a5.389 5.389 0 0 1-4.4 2.26 5.403 5.403 0 0 1-3.14-9.8c-.44-.06-.9-.1-1.36-.1z"/>';
    }

    const grid = $('themeSwatchGrid');
    grid.innerHTML = '';
    seeds.forEach((s) => {
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = `theme-swatch-item ${s.id === state.themeSeed ? 'active' : ''}`;
      const tokens = window.KadrThemeM3.buildTokens(s.hex, state.themeMode);

      const orb = document.createElement('span');
      orb.className = 'swatch-orb';
      orb.style.background = tokens['--md-sys-color-primary'];
      const half = document.createElement('span');
      half.className = 'swatch-orb-half';
      half.style.background = tokens['--md-sys-color-tertiary-container'];
      orb.appendChild(half);

      const lbl = document.createElement('span');
      lbl.textContent = s.name;

      btn.appendChild(orb);
      btn.appendChild(lbl);
      btn.onclick = () => {
        applyAndPersistTheme(s.id, state.themeMode, true);
      };
      grid.appendChild(btn);
    });
  }

  if (hasWebView) {
    window.chrome.webview.addEventListener('message', (ev) => {
      const msg = ev.data;
      if (!msg || !msg.type) return;
      handleHostEvent(msg.type, msg.payload || {});
    });
  }

  function handleHostEvent(type, payload) {
    switch (type) {
      case 'app:state':
        state.capabilities = payload.capabilities;
        state.ffmpeg = payload.ffmpeg;
        state.integration = payload.integration;
        state.presets = payload.presets || [];
        if (payload.defaultOutputFolder) {
          state.defaultOutputFolder = payload.defaultOutputFolder;
          $('emptyDefaultDirLabel').textContent = state.defaultOutputFolder;
        }
        if (payload.windowsAccentHex) {
          state.windowsAccentHex = payload.windowsAccentHex;
        }
        applyAndPersistTheme(payload.themeSeed || 'system', payload.themeMode || 'dark', false);

        if (payload.lastSettings) {
          state.settings = normalizeSettings(payload.lastSettings);
        }
        // Trim never persists across sessions or files by default
        state.settings.trimStartSeconds = null;
        state.settings.trimEndSeconds = null;

        state.queue = (payload.queue || []).map((q) => ({
          ...q,
          trimStartSeconds: null,
          trimEndSeconds: null
        }));
        if (payload.quickPreset) {
          const found = state.presets.find((p) => p.id === payload.quickPreset);
          if (found) {
            state.activePresetId = found.id;
            state.settings = normalizeSettings({
              ...found.settings,
              trimStartSeconds: null,
              trimEndSeconds: null,
              outputAction: 'SaveCopy',
              outputFolderMode: state.settings.outputFolderMode,
              customOutputFolder: state.settings.customOutputFolder,
              copySuffix: state.settings.copySuffix,
              recycleOriginalOnReplace: state.settings.recycleOriginalOnReplace,
              autoCopyToClipboard: state.settings.autoCopyToClipboard
            });
          }
        }
        if (state.queue.length > 0) {
          state.selectedItemId = state.queue[0].id;
        }
        syncSettingsTrimFromItem(getSelectedItem());
        renderAll();
        requestEstimate();
        requestAnimationFrame(() => post('ui:rendered'));
        break;

      case 'app:apply-preset':
        applyPresetById(payload.presetId);
        break;

      case 'queue:updated': {
        const trimById = new Map(state.queue.map((q) => [q.id, {
          start: q.trimStartSeconds ?? null,
          end: q.trimEndSeconds ?? null
        }]));
        state.queue = (payload.queue || []).map((q) => {
          const prev = trimById.get(q.id);
          return {
            ...q,
            trimStartSeconds: prev ? prev.start : null,
            trimEndSeconds: prev ? prev.end : null
          };
        });
        if (payload.selectId) {
          state.selectedItemId = payload.selectId;
        } else if (!state.queue.some((q) => q.id === state.selectedItemId)) {
          state.selectedItemId = state.queue.length > 0 ? state.queue[0].id : null;
        }
        syncSettingsTrimFromItem(getSelectedItem());
        renderWorkspaceVisibility();
        renderQueue();
        loadSelectedMonitor(false);
        syncControlsFromSettings();
        requestEstimate();
        break;
      }

      case 'queue:item-updated': {
        const idx = state.queue.findIndex((q) => q.id === payload.id);
        if (idx >= 0) {
          const prev = state.queue[idx];
          state.queue[idx] = {
            ...payload,
            trimStartSeconds: prev.trimStartSeconds ?? null,
            trimEndSeconds: prev.trimEndSeconds ?? null
          };
        }
        if (payload.id === state.selectedItemId) renderGaugePanel();
        renderQueue();
        break;
      }

      case 'estimate:result':
        if (payload.itemId === state.selectedItemId) {
          state.estimate = payload;
          renderEstimate(payload);
        }
        break;

      case 'compress:queue-started':
        state.isEncoding = true;
        renderPrimaryButton();
        renderGaugePanel();
        break;

      case 'compress:progress': {
        const item = state.queue.find((q) => q.id === payload.itemId);
        if (item && payload.progress) {
          item.progressPercent = payload.progress.percent;
          item.liveProgress = payload.progress;
          const pctStr = `${Math.round(payload.progress.percent || 0)}%`;
          const pill = document.querySelector(`.queue-item[data-item-id="${payload.itemId}"] [data-role="status-pill"]`);
          if (pill) {
            pill.textContent = pctStr;
          } else {
            renderQueue();
          }
        }
        if (payload.itemId === state.selectedItemId && payload.progress) {
          renderLiveProgress(payload.progress);
        }
        break;
      }

      case 'compress:queue-finished':
        state.isEncoding = false;
        renderPrimaryButton();
        renderGaugePanel();
        break;

      case 'presets:updated':
        state.presets = payload.presets || [];
        if (payload.selectedId) state.activePresetId = payload.selectedId;
        renderPresets();
        break;

      case 'folder:picked':
        if (payload.path) {
          state.settings.outputAction = 'SaveCopy';
          state.settings.outputFolderMode = 'CustomFolder';
          state.settings.customOutputFolder = payload.path;
          syncControlsFromSettings();
          renderSettingsModal();
          requestEstimate();
          showToast(`Папка сохранения изменена: ${payload.path}`, 'success');
        }
        break;

      case 'folder:reset':
        state.settings.outputFolderMode = 'DedicatedFolder';
        state.settings.customOutputFolder = '';
        if (payload.path) state.defaultOutputFolder = payload.path;
        syncControlsFromSettings();
        renderSettingsModal();
        requestEstimate();
        showToast(`Папка по умолчанию: ${state.defaultOutputFolder}`, 'success');
        break;

      case 'integration:updated': {
        state.integration = payload.status;
        const btnRe = $('btnReinstallMenu');
        const btnUn = $('btnUninstallMenu');
        btnRe.disabled = false;
        btnUn.disabled = false;
        btnRe.textContent = 'Переустановить меню Проводника';
        btnUn.textContent = 'Удалить из меню';
        const logBox = $('integrationLogBox');
        if (payload.ok) {
          logBox.classList.add('hidden');
          logBox.textContent = '';
          showToast('Меню Проводника успешно обновлено', 'success');
        } else {
          logBox.textContent = payload.output || 'Неизвестная ошибка обновления меню.';
          logBox.classList.remove('hidden');
          logBox.classList.add('open');
          showToast('Не удалось обновить меню — подробности в окне настроек', 'error');
        }
        renderSettingsModal();
        break;
      }

      case 'ffmpeg:updated':
        state.ffmpeg = payload.ffmpeg;
        state.capabilities = payload.capabilities;
        renderHeaderStatus();
        renderSettingsModal();
        requestEstimate();
        showToast('Путь к FFmpeg обновлён', 'success');
        break;

      case 'toast':
        showToast(payload.message || '', payload.kind || 'info');
        break;
    }
  }

  function getSelectedItem() {
    return state.queue.find((q) => q.id === state.selectedItemId) || null;
  }

  function getSelectedDuration(item = getSelectedItem()) {
    const video = $('previewVideo');
    const vDur = (video && Number.isFinite(video.duration) && video.duration > 0) ? video.duration : 0;
    return Math.max(0.1, item?.probe?.durationSeconds || vDur || 10);
  }

  function syncSettingsTrimFromItem(item) {
    state.settings.trimStartSeconds = item?.trimStartSeconds ?? null;
    state.settings.trimEndSeconds = item?.trimEndSeconds ?? null;
  }

  function renderAll() {
    renderHeaderStatus();
    renderWorkspaceVisibility();
    renderPresets();
    syncControlsFromSettings();
    renderQueue();
    loadSelectedMonitor();
    renderPrimaryButton();
    renderSettingsModal();
  }

  function renderHeaderStatus() {
    const pill = $('hwPill');
    const txt = $('hwPillText');
    const caps = state.capabilities;
    if (caps && caps.hasAnyGpu) {
      pill.classList.remove('cpu-only');
      const shortGpu = (caps.gpuDisplayName || 'GPU')
        .replace('NVIDIA GeForce ', '')
        .replace(' Laptop GPU', '');
      txt.textContent = `${shortGpu} · NVENC`;
    } else {
      pill.classList.add('cpu-only');
      txt.textContent = 'CPU кодирование';
    }

    const n = state.queue.length;
    $('titleSubtitle').textContent = n > 0
      ? `В работе: ${n} ${n === 1 ? 'видео' : n < 5 ? 'видео' : 'файлов'}`
      : 'Готов к работе';
  }

  function renderWorkspaceVisibility() {
    const hasFiles = state.queue.length > 0;
    $('emptyStage').classList.toggle('hidden', hasFiles);
    $('workspace').classList.toggle('hidden', !hasFiles);
    renderHeaderStatus();
    renderPrimaryButton();
  }

  function renderPresets() {
    const grid = $('presetGrid');
    grid.innerHTML = '';
    state.presets.forEach((p) => {
      const btn = document.createElement('button');
      btn.type = 'button';
      btn.className = `preset-pill m3-ripple-host ${state.activePresetId === p.id ? 'active' : ''}`;
      btn.title = p.description || p.name;

      const check = document.createElement('span');
      check.className = 'preset-check';
      check.textContent = '✓';
      btn.appendChild(check);

      const label = document.createElement('span');
      label.textContent = p.name;
      btn.appendChild(label);

      if (!p.isBuiltIn) {
        const del = document.createElement('span');
        del.className = 'preset-del';
        del.textContent = '×';
        del.title = 'Удалить пресет';
        del.addEventListener('click', (e) => {
          e.stopPropagation();
          post('presets:delete', { id: p.id });
        });
        btn.appendChild(del);
      }

      btn.addEventListener('click', () => applyPresetById(p.id));
      grid.appendChild(btn);
    });
  }

  function applyPresetById(id) {
    const preset = state.presets.find((p) => p.id === id);
    if (!preset) return;
    state.activePresetId = preset.id;
    const preserveOutput = {
      outputAction: state.settings.outputAction,
      copySuffix: state.settings.copySuffix,
      outputFolderMode: state.settings.outputFolderMode,
      customOutputFolder: state.settings.customOutputFolder,
      recycleOriginalOnReplace: state.settings.recycleOriginalOnReplace,
      autoCopyToClipboard: state.settings.autoCopyToClipboard,
      trimStartSeconds: state.settings.trimStartSeconds,
      trimEndSeconds: state.settings.trimEndSeconds
    };
    state.settings = normalizeSettings({ ...preset.settings, ...preserveOutput });
    renderPresets();
    syncControlsFromSettings();
    requestEstimate();
  }

  function updateSliderVisual() {
    const range = $('modeRange');
    const min = Number(range.min) || 0;
    const max = Number(range.max) || 100;
    const val = Number(range.value) || 0;
    const pct = Math.max(0, Math.min(100, ((val - min) / Math.max(0.0001, max - min)) * 100));
    $('modeSliderFill').style.width = `${pct}%`;
    $('modeSliderThumb').style.left = `${pct}%`;
  }

  function syncControlsFromSettings() {
    const s = state.settings;

    document.querySelectorAll('[data-mode]').forEach((b) => {
      b.classList.toggle('active', b.dataset.mode === s.mode);
    });

    const range = $('modeRange');
    const num = $('modeNumber');
    const lbl = $('modeControlLabel');
    const unit = $('modeUnit');
    const chips = $('modeQuickChips');
    chips.innerHTML = '';

    if (s.mode === 'TargetSizeMb') {
      lbl.textContent = 'Целевой размер';
      unit.textContent = 'МБ';
      range.min = '1';
      range.max = '500';
      range.step = '0.5';
      range.value = String(Math.min(500, s.targetSizeMb));
      num.value = String(s.targetSizeMb);
      [
        ['8 МБ', 7.7],
        ['10 МБ (Discord)', 9.6],
        ['25 МБ (Telegram)', 24.5],
        ['50 МБ', 49.0],
        ['100 МБ', 98.0]
      ].forEach(([txt, val]) => {
        const c = document.createElement('button');
        c.type = 'button';
        c.className = 'chip-btn';
        c.textContent = txt;
        c.onclick = () => {
          state.activePresetId = null;
          state.settings.targetSizeMb = val;
          syncControlsFromSettings();
          requestEstimate();
        };
        chips.appendChild(c);
      });
    } else if (s.mode === 'QualityCrf') {
      lbl.textContent = 'Качество кадра';
      unit.textContent = '%';
      range.min = '10';
      range.max = '100';
      range.step = '1';
      range.value = String(s.qualityLevel);
      num.value = String(s.qualityLevel);
      [
        ['Компактно (50%)', 50],
        ['Баланс (72%)', 72],
        ['Чётко (84%)', 84],
        ['Почти оригинал (92%)', 92]
      ].forEach(([txt, val]) => {
        const c = document.createElement('button');
        c.type = 'button';
        c.className = 'chip-btn';
        c.textContent = txt;
        c.onclick = () => {
          state.activePresetId = null;
          state.settings.qualityLevel = val;
          syncControlsFromSettings();
          requestEstimate();
        };
        chips.appendChild(c);
      });
    } else if (s.mode === 'TargetPercent') {
      lbl.textContent = 'Доля от исходника';
      unit.textContent = '%';
      range.min = '5';
      range.max = '95';
      range.step = '1';
      range.value = String(s.targetPercent);
      num.value = String(s.targetPercent);
      [15, 25, 35, 50, 70].forEach((val) => {
        const c = document.createElement('button');
        c.type = 'button';
        c.className = 'chip-btn';
        c.textContent = `${val}%`;
        c.onclick = () => {
          state.activePresetId = null;
          state.settings.targetPercent = val;
          syncControlsFromSettings();
          requestEstimate();
        };
        chips.appendChild(c);
      });
    } else {
      lbl.textContent = 'Видеобитрейт';
      unit.textContent = 'кбит/с';
      range.min = '200';
      range.max = '25000';
      range.step = '100';
      range.value = String(Math.min(25000, s.manualBitrateKbps));
      num.value = String(s.manualBitrateKbps);
      [800, 1500, 2500, 5000, 10000].forEach((val) => {
        const c = document.createElement('button');
        c.type = 'button';
        c.className = 'chip-btn';
        c.textContent = `${val} кбит/с`;
        c.onclick = () => {
          state.activePresetId = null;
          state.settings.manualBitrateKbps = val;
          syncControlsFromSettings();
          requestEstimate();
        };
        chips.appendChild(c);
      });
    }
    updateSliderVisual();

    $('selAcceleration').value = s.acceleration;
    $('selVideoCodec').value = s.videoCodec;
    $('selSpeed').value = s.speed;
    $('selContainer').value = s.container;
    $('selResolution').value = s.resolution;
    $('customResRow').classList.toggle('hidden', s.resolution !== 'Custom');
    $('inpCustomW').value = s.customWidth || 1280;
    $('inpCustomH').value = s.customHeight || 720;
    $('selBitDepth').value = s.bitDepth;
    $('selFpsMode').value = s.fpsMode;
    $('fpsTargetField').classList.toggle('hidden', s.fpsMode === 'Original');
    $('inpTargetFps').value = s.targetFps;
    $('chkPreventUpscale').checked = !!s.preventUpscale;
    $('chkHdrToSdr').checked = !!s.hdrToSdr;
    $('chkFastStart').checked = !!s.fastStart;

    $('selAudioMode').value = s.audioMode;
    $('audioEncodeFields').classList.toggle('hidden', s.audioMode !== 'Encode');
    $('selAudioCodec').value = s.audioCodec;
    $('selAudioBitrate').value = String(s.audioBitrateKbps);
    $('selAudioChannels').value = s.audioChannels;
    $('chkNormalizeAudio').checked = !!s.normalizeAudio;
    populateAudioTracks();

    $('selRotation').value = s.rotation;
    $('selDenoise').value = s.denoise;
    $('chkFlipH').checked = !!s.flipHorizontal;
    $('chkFlipV').checked = !!s.flipVertical;
    $('chkStripMeta').checked = !!s.stripMetadata;
    $('chkStripSubs').checked = !!s.stripSubtitles;

    // Output & Dedicated Folder
    $('cardSaveCopy').classList.toggle('active', s.outputAction === 'SaveCopy');
    $('cardReplaceOriginal').classList.toggle('active', s.outputAction === 'ReplaceOriginal');
    $('copyOptionsBox').classList.toggle('hidden', s.outputAction !== 'SaveCopy');
    $('inpCopySuffix').value = s.copySuffix || '_compressed';
    $('selOutFolderMode').value = s.outputFolderMode || 'DedicatedFolder';
    $('chkRecycleOriginal').checked = !!s.recycleOriginalOnReplace;
    $('chkAutoCopy').checked = !!s.autoCopyToClipboard;

    const activePath = getActiveCopyFolderPath();
    $('inpActiveFolderPreview').value = activePath;
    $('emptyDefaultDirLabel').textContent = activePath;
    $('settingsDefaultFolderPath').textContent = activePath;
    $('destQuickBar').classList.toggle('hidden', s.outputAction !== 'SaveCopy');
    $('destQuickPath').textContent = activePath;
    $('destQuickPath').title = activePath;
    $('btnQuickOpenFolder').disabled = s.outputFolderMode === 'SameFolder' && !getSelectedItem();
  }

  function populateAudioTracks() {
    const sel = $('selAudioStream');
    const item = getSelectedItem();
    const streams = item?.probe?.audioStreams || [];
    sel.innerHTML = '';
    if (streams.length === 0) {
      const opt = document.createElement('option');
      opt.value = '0';
      opt.textContent = 'Нет аудиодорожек';
      sel.appendChild(opt);
      sel.disabled = true;
      return;
    }
    sel.disabled = false;
    streams.forEach((st) => {
      const opt = document.createElement('option');
      opt.value = String(st.index);
      const lang = st.language ? ` [${st.language}]` : '';
      const title = st.title ? ` — ${st.title}` : '';
      opt.textContent = `#${st.index + 1} ${st.codec.toUpperCase()} ${st.channels}ch${lang}${title}`;
      sel.appendChild(opt);
    });
    sel.value = String(Math.min(state.settings.audioStreamIndex || 0, streams.length - 1));
  }

  function stopPlaybackRaf() {
    if (state.playbackRafId != null) {
      cancelAnimationFrame(state.playbackRafId);
      state.playbackRafId = null;
    }
  }

  function startPlaybackRaf() {
    stopPlaybackRaf();
    const video = $('previewVideo');
    const tick = () => {
      if (!video || video.paused || video.ended || state.useThumbFallback || state.isScrubbing) {
        state.playbackRafId = null;
        return;
      }
      updatePlaybackBar(video.currentTime, getSelectedDuration());
      state.playbackRafId = requestAnimationFrame(tick);
    };
    state.playbackRafId = requestAnimationFrame(tick);
  }

  function updatePlaybackBar(curSec, durSec) {
    const dur = Math.max(0.1, durSec || 10);
    const clampedCur = Math.max(0, Math.min(dur, Number.isFinite(curSec) ? curSec : 0));
    state.currentTimeSec = clampedCur;

    const pctStr = `${((clampedCur / dur) * 100).toFixed(2)}%`;
    if (pctStr !== state.lastPctStr) {
      state.lastPctStr = pctStr;
      $('playbackFill').style.width = pctStr;
      $('playbackThumb').style.left = pctStr;
    }

    const label = `${formatTime(clampedCur)} / ${formatTime(dur)}`;
    if (label !== state.lastTimeLabel) {
      state.lastTimeLabel = label;
      $('timeReadout').textContent = label;
    }
  }

  function updateTrimMarkers() {
    const item = getSelectedItem();
    const dur = getSelectedDuration(item);
    const rawStart = item?.trimStartSeconds ?? state.settings.trimStartSeconds;
    const rawEnd = item?.trimEndSeconds ?? state.settings.trimEndSeconds;
    const start = Math.max(0, Math.min(dur - 0.1, rawStart ?? 0));
    const end = Math.max(start + 0.1, Math.min(dur, rawEnd ?? dur));

    const hasTrimStart = rawStart != null && start > 0.05;
    const hasTrimEnd = rawEnd != null && end < dur - 0.05;
    $('trimCutLeft').classList.toggle('hidden', !hasTrimStart);
    $('trimCutLeft').style.width = `${(start / dur) * 100}%`;
    $('trimCutRight').classList.toggle('hidden', !hasTrimEnd);
    $('trimCutRight').style.width = `${Math.max(0, ((dur - end) / dur) * 100)}%`;

    $('inputTrimStart').value = formatTime(start);
    $('inputTrimEnd').value = formatTime(end);
  }

  function loadSelectedMonitor(force = false) {
    const item = getSelectedItem();
    const video = $('previewVideo');
    const img = $('previewThumb');
    const badges = $('monitorBadges');

    if (!item || !item.probe) {
      stopPlaybackRaf();
      video.pause();
      video.removeAttribute('src');
      video.load();
      video.classList.add('hidden');
      img.classList.add('hidden');
      badges.innerHTML = '';
      state.loadedMonitorItemId = null;
      state.loadedMonitorUrl = null;
      state.lastPctStr = '';
      state.lastTimeLabel = '';
      $('btnPlayToggle').textContent = '▶ Пуск';
      renderGaugePanel();
      return;
    }

    const p = item.probe;
    badges.innerHTML = '';
    [
      `${p.width}×${p.height}`,
      `${Math.round(p.fps)} к/с`,
      p.videoCodec.toUpperCase(),
      formatBytes(p.fileSizeBytes)
    ].forEach((c) => {
      const span = document.createElement('span');
      span.className = 'badge-chip mono';
      span.textContent = c;
      badges.appendChild(span);
    });
    if (p.isHdr) {
      const hdr = document.createElement('span');
      hdr.className = 'badge-chip hdr mono';
      hdr.textContent = 'HDR';
      badges.appendChild(hdr);
    }

    const nextUrl = item.mediaUrl || null;
    const mustReload = force
      || state.loadedMonitorItemId !== item.id
      || state.loadedMonitorUrl !== nextUrl;

    if (mustReload) {
      stopPlaybackRaf();
      video.pause();
      state.loadedMonitorItemId = item.id;
      state.loadedMonitorUrl = nextUrl;
      state.currentTimeSec = 0;
      state.lastPctStr = '';
      state.lastTimeLabel = '';
      state.useThumbFallback = false;
      img.classList.add('hidden');

      if (nextUrl) {
        video.classList.remove('hidden');
        video.src = nextUrl;
        video.currentTime = 0;
        video.load();
      } else {
        video.removeAttribute('src');
        video.classList.add('hidden');
      }
      $('btnPlayToggle').textContent = '▶ Пуск';
      updatePlaybackBar(0, p.durationSeconds || 10);
    }

    updateTrimMarkers();
    populateAudioTracks();
    renderGaugePanel();
  }

  function updateTrimUi() {
    const item = getSelectedItem();
    const dur = getSelectedDuration(item);
    const video = $('previewVideo');
    const cur = (video && Number.isFinite(video.currentTime) && !video.classList.contains('hidden'))
      ? video.currentTime
      : (state.currentTimeSec || 0);
    updateTrimMarkers();
    updatePlaybackBar(cur, dur);
  }

  function renderGaugePanel() {
    const item = getSelectedItem();
    const forecast = $('forecastBlock');
    const enc = $('encodingBlock');
    const res = $('resultBlock');
    const hdr = $('gaugeHeaderLabel');

    if (!item) {
      forecast.classList.add('hidden');
      enc.classList.add('hidden');
      res.classList.add('hidden');
      return;
    }

    if (item.status === 'encoding') {
      hdr.textContent = 'Идёт сжатие';
      forecast.classList.add('hidden');
      res.classList.add('hidden');
      enc.classList.remove('hidden');
      $('advisoryBanner').classList.add('hidden');
      $('noticesBox').classList.add('hidden');
      if (item.liveProgress) renderLiveProgress(item.liveProgress);
      return;
    }

    if (item.status === 'done' || item.status === 'warning') {
      hdr.textContent = item.wasReplaced ? 'Оригинал заменён' : 'Сжатие завершено';
      forecast.classList.add('hidden');
      enc.classList.add('hidden');
      res.classList.remove('hidden');

      const orig = item.probe?.fileSizeBytes || 0;
      const out = item.outputBytes || 0;
      const deltaPct = orig > 0 ? (((out - orig) / orig) * 100).toFixed(1) : '0';
      const deltaEl = $('gaugeDeltaText');
      deltaEl.textContent = `${deltaPct}% (${formatBytes(out)})`;
      deltaEl.className = `gauge-delta mono ${out > orig ? 'warn' : ''}`;

      $('resultSummaryText').textContent =
        `${formatBytes(orig)} → ${formatBytes(out)} · ${item.resultMessage || ''}${item.fallbackUsed ? ' (выполнено на CPU)' : ''}`;
      $('btnReplaceFromCopy').classList.toggle('hidden', !!item.wasReplaced);
      return;
    }

    hdr.textContent = 'Шкала веса кадра';
    forecast.classList.remove('hidden');
    enc.classList.add('hidden');
    res.classList.add('hidden');
    if (state.estimate) renderEstimate(state.estimate);
  }

  function renderLiveProgress(p) {
    $('encodeProgressFill').style.width = `${Math.min(100, p.percent)}%`;
    $('encodePercentLabel').textContent = p.totalPasses > 1
      ? `${p.percent.toFixed(0)}% (проход ${p.passNumber}/${p.totalPasses})`
      : `${p.percent.toFixed(0)}%`;
    $('gaugeDeltaText').textContent = `${p.percent.toFixed(0)}%`;
    $('gaugeDeltaText').className = 'gauge-delta mono';
    const sizeStr = p.currentSizeBytes > 0 ? formatBytes(p.currentSizeBytes) : '—';
    const spdStr = p.speedMultiplier > 0 ? `${p.speedMultiplier.toFixed(1)}×` : '—';
    $('encodeStatsLabel').textContent = `${sizeStr} · ${spdStr} · ${p.fps || 0} к/с`;
    $('encodeEtaLabel').textContent = p.etaSeconds != null ? `~${Math.ceil(p.etaSeconds)} сек` : 'расчёт…';
  }

  function renderEstimate(payload) {
    const item = getSelectedItem();
    if (!item?.probe || item.status === 'encoding' || item.status === 'done' || item.status === 'warning') return;

    const est = payload.estimate;
    const origBytes = item.probe.fileSizeBytes;
    const estBytes = est.estimatedOutputBytes;
    const maxBytes = Math.max(origBytes, estBytes, 1);

    $('barOrig').style.width = `${(origBytes / maxBytes) * 100}%`;
    $('barEst').style.width = `${Math.max(3, (estBytes / maxBytes) * 100)}%`;

    $('lblOrigSize').textContent = formatBytes(origBytes);
    $('lblEstSize').textContent = `~${formatBytes(estBytes)}`;

    const deltaEl = $('gaugeDeltaText');
    const barEst = $('barEst');
    if (est.deltaPercent <= 0) {
      deltaEl.textContent = `${est.deltaPercent}% (−${formatBytes(est.savedBytes)})`;
      deltaEl.className = 'gauge-delta mono';
      barEst.className = 'mass-fill est';
    } else {
      deltaEl.textContent = `+${est.deltaPercent}%`;
      deltaEl.className = 'gauge-delta mono warn';
      barEst.className = 'mass-fill est warn';
    }

    $('gaugeCodecInfo').textContent = `${payload.encoder.displayLabel} · ${est.targetWidth}×${est.targetHeight}`;
    $('gaugeBitrateInfo').textContent = `${est.targetVideoBitrateKbps} + ${est.targetAudioBitrateKbps} кбит/с`;

    const adv = $('advisoryBanner');
    if (est.health === 'Warning' || est.health === 'Critical') {
      adv.classList.remove('hidden');
      adv.classList.toggle('critical', est.health === 'Critical');
      $('advisoryText').textContent = est.healthMessage;
      state.suggestedRes = est.suggestedResolution || null;
      const btnSug = $('btnApplySuggestedRes');
      if (state.suggestedRes && est.suggestedResolutionLabel) {
        btnSug.classList.remove('hidden');
        btnSug.textContent = `Снизить до ${est.suggestedResolutionLabel}`;
      } else {
        btnSug.classList.add('hidden');
      }
    } else {
      adv.classList.add('hidden');
      state.suggestedRes = null;
    }

    const notices = payload.notices || [];
    const nBox = $('noticesBox');
    if (notices.length > 0) {
      nBox.innerHTML = notices.map((n) => `<div>• ${n}</div>`).join('');
      nBox.classList.remove('hidden');
    } else {
      nBox.classList.add('hidden');
    }

    $('cmdDrawer').textContent = payload.displayCommand || '';
  }

  function renderQueue() {
    const list = $('queueList');
    $('queueTitle').textContent = `Очередь файлов (${state.queue.length})`;
    list.innerHTML = '';
    state.queue.forEach((q) => {
      const row = document.createElement('div');
      row.className = `queue-item ${q.id === state.selectedItemId ? 'active' : ''}`;
      row.dataset.itemId = q.id;
      row.onclick = () => {
        if (state.selectedItemId === q.id) return;
        state.selectedItemId = q.id;
        syncSettingsTrimFromItem(q);
        renderQueue();
        loadSelectedMonitor(false);
        syncControlsFromSettings();
        requestEstimate();
      };

      const main = document.createElement('div');
      main.className = 'queue-item-main';
      const name = document.createElement('div');
      name.className = 'queue-item-name';
      name.textContent = q.fileName;
      const sub = document.createElement('div');
      sub.className = 'queue-item-sub mono';
      sub.textContent = q.probe
        ? `${q.probe.width}×${q.probe.height} · ${formatTime(q.probe.durationSeconds)} · ${formatBytes(q.probe.fileSizeBytes)}`
        : (q.errorMessage || 'Чтение параметров…');
      main.appendChild(name);
      main.appendChild(sub);

      const right = document.createElement('div');
      right.style.display = 'flex';
      right.style.alignItems = 'center';
      right.style.gap = '6px';

      const pill = document.createElement('span');
      pill.className = `status-pill ${q.status}`;
      pill.dataset.role = 'status-pill';
      if (q.status === 'encoding') pill.textContent = `${Math.round(q.progressPercent || 0)}%`;
      else if (q.status === 'done') pill.textContent = `✓ ${formatBytes(q.outputBytes)}`;
      else if (q.status === 'warning') pill.textContent = `⚠ ${formatBytes(q.outputBytes)}`;
      else if (q.status === 'error') pill.textContent = 'Ошибка';
      else pill.textContent = 'Готов';
      right.appendChild(pill);

      if (!state.isEncoding) {
        const rm = document.createElement('button');
        rm.type = 'button';
        rm.className = 'btn btn-sm btn-ghost';
        rm.style.padding = '0 6px';
        rm.textContent = '✕';
        rm.title = 'Убрать из очереди';
        rm.onclick = (e) => {
          e.stopPropagation();
          post('files:remove', { id: q.id });
        };
        right.appendChild(rm);
      }

      row.appendChild(main);
      row.appendChild(right);
      list.appendChild(row);
    });
  }

  function renderPrimaryButton() {
    const btn = $('btnPrimaryEncode');
    if (state.isEncoding) {
      btn.textContent = 'Остановить сжатие';
      btn.className = 'btn btn-danger btn-fab m3-ripple-host';
    } else {
      const count = state.queue.length;
      btn.textContent = count > 1 ? `Сжать все (${count})` : 'Сжать видео';
      btn.className = 'btn btn-primary btn-fab m3-ripple-host';
      btn.disabled = count === 0;
    }
  }

  function renderSettingsModal() {
    const activeDir = getActiveCopyFolderPath();
    $('settingsDefaultFolderPath').textContent = activeDir;
    $('emptyDefaultDirLabel').textContent = activeDir;
    const st = state.integration;
    if (st) {
      $('statusModernMenu').textContent = `Главное меню Windows 11 (по ПКМ): ${st.modernWin11MenuInstalled ? '✓ Активно' : '✕ Не установлено'}`;
      $('statusModernMenu').style.color = st.modernWin11MenuInstalled ? 'var(--md-sys-color-saved)' : 'var(--md-sys-color-warn)';
      $('statusClassicMenu').textContent = `Классическое меню (Shift+ПКМ): ${st.classicMenuInstalled ? '✓ Активно' : '✕ Не установлено'}`;
      $('statusClassicMenu').style.color = st.classicMenuInstalled ? 'var(--md-sys-color-saved)' : 'var(--md-sys-color-warn)';
      $('statusInstallDir').textContent = `Папка установки: ${st.installDirectory}`;
    }
    if (state.ffmpeg) {
      $('statusFfmpegPath').textContent = state.ffmpeg.isValid
        ? `FFmpeg: ${state.ffmpeg.ffmpegPath}`
        : 'FFmpeg не найден — укажите путь вручную';
    }
    if (state.capabilities) {
      $('statusGpuName').textContent = `Графика: ${state.capabilities.gpuDisplayName} (NVENC: ${state.capabilities.hasAnyNvenc ? 'Да' : 'Нет'})`;
    }
  }

  let estTimer = null;
  function requestEstimate() {
    clearTimeout(estTimer);
    estTimer = setTimeout(() => {
      const item = getSelectedItem();
      if (!item || !item.probe) return;
      post('estimate:calc', { itemId: item.id, settings: state.settings });
    }, 45);
  }

  function bindUi() {
    window.KadrThemeM3.attachRipples();

    $('titlebarDrag').addEventListener('mousedown', (e) => {
      if (e.button === 0) post('window:drag');
    });
    $('btnMin').onclick = () => post('window:minimize');
    $('btnMax').onclick = () => post('window:maximize');
    $('btnClose').onclick = () => post('window:close');

    // Theme Popover & Light/Dark Toggle
    $('btnThemePicker').onclick = (e) => {
      e.stopPropagation();
      $('themePopover').classList.toggle('open');
    };
    $('presetGrid').addEventListener('wheel', (e) => {
      if (Math.abs(e.deltaY) > Math.abs(e.deltaX)) {
        $('presetGrid').scrollLeft += e.deltaY;
        e.preventDefault();
      }
    }, { passive: false });
    $('btnThemeMode').onclick = () => {
      const nextMode = state.themeMode === 'dark' ? 'light' : 'dark';
      applyAndPersistTheme(state.themeSeed, nextMode, true);
    };
    document.addEventListener('click', (e) => {
      const pop = $('themePopover');
      if (pop.classList.contains('open') && !pop.contains(e.target) && e.target !== $('btnThemePicker')) {
        pop.classList.remove('open');
      }
    });

    $('btnEmptyPick').onclick = () => post('files:pick');
    $('btnAddFiles').onclick = () => post('files:pick');
    $('btnClearQueue').onclick = () => post('files:clear');

    // Drag & Drop
    let dragDepth = 0;
    window.addEventListener('dragenter', (e) => {
      e.preventDefault();
      dragDepth++;
      $('appShell').classList.add('drag-over');
      if (state.queue.length > 0) $('dragOverlay').classList.add('visible');
    });
    window.addEventListener('dragover', (e) => e.preventDefault());
    window.addEventListener('dragleave', (e) => {
      e.preventDefault();
      dragDepth = Math.max(0, dragDepth - 1);
      if (dragDepth === 0) {
        $('appShell').classList.remove('drag-over');
        $('dragOverlay').classList.remove('visible');
      }
    });
    window.addEventListener('drop', (e) => {
      e.preventDefault();
      dragDepth = 0;
      $('appShell').classList.remove('drag-over');
      $('dragOverlay').classList.remove('visible');
      const files = Array.from(e.dataTransfer?.files || []);
      if (files.length > 0 && hasWebView) {
        window.chrome.webview.postMessageWithAdditionalObjects({ type: 'files:dropped' }, files);
      }
    });

    const video = $('previewVideo');
    const img = $('previewThumb');
    video.addEventListener('error', () => {
      stopPlaybackRaf();
      const item = getSelectedItem();
      if (!item || !item.thumbUrl) return;
      state.useThumbFallback = true;
      video.classList.add('hidden');
      img.classList.remove('hidden');
      img.src = item.thumbUrl;
    });
    video.addEventListener('loadedmetadata', () => {
      if (!state.isScrubbing && video.paused) {
        updatePlaybackBar(video.currentTime || 0, getSelectedDuration());
      }
    });
    video.addEventListener('play', () => {
      $('btnPlayToggle').textContent = '❚❚ Пауза';
      startPlaybackRaf();
    });
    video.addEventListener('pause', () => {
      $('btnPlayToggle').textContent = '▶ Пуск';
      stopPlaybackRaf();
      if (!state.isScrubbing) {
        updatePlaybackBar(video.currentTime, getSelectedDuration());
      }
    });
    video.addEventListener('ended', () => {
      $('btnPlayToggle').textContent = '▶ Пуск';
      stopPlaybackRaf();
      const dur = getSelectedDuration();
      updatePlaybackBar(dur, dur);
    });
    video.addEventListener('seeked', () => {
      if (!state.isScrubbing && video.paused) {
        updatePlaybackBar(video.currentTime, getSelectedDuration());
      }
    });

    function togglePlayPause() {
      if (state.useThumbFallback) {
        showToast('Для этого формата доступен покадровый предпросмотр на шкале обрезки', 'info');
        return;
      }
      if (video.paused || video.ended) {
        const dur = getSelectedDuration();
        if (video.ended || video.currentTime >= dur - 0.15) {
          video.currentTime = 0;
        }
        video.play().catch(() => {});
      } else {
        video.pause();
      }
    }
    $('btnPlayToggle').onclick = togglePlayPause;
    video.onclick = togglePlayPause;

    function seekMonitor(sec, fast = false) {
      const item = getSelectedItem();
      if (!item) return;
      const dur = getSelectedDuration(item);
      const clamped = Math.max(0, Math.min(dur, sec));
      updatePlaybackBar(clamped, dur);
      if (!state.useThumbFallback && item.mediaUrl) {
        if (fast && typeof video.fastSeek === 'function') {
          video.fastSeek(clamped);
        } else {
          video.currentTime = clamped;
        }
      } else if (item.thumbBaseUrl) {
        img.src = `${item.thumbBaseUrl}&t=${clamped.toFixed(2)}`;
      }
    }

    $('playbackRail').addEventListener('mousedown', (e) => {
      const item = getSelectedItem();
      if (!item) return;
      const dur = getSelectedDuration(item);
      const rect = $('playbackRail').getBoundingClientRect();
      const wasPlaying = !state.useThumbFallback && !video.paused;
      if (wasPlaying) video.pause();

      state.isScrubbing = true;
      $('playbackThumb').classList.add('dragging');

      let lastSeekMs = 0;
      let thumbTimer = null;

      const computeSec = (clientX) => {
        const frac = Math.max(0, Math.min(1, (clientX - rect.left) / Math.max(1, rect.width)));
        return Math.round(frac * dur * 10) / 10;
      };

      const applyScrub = (clientX, isFinal) => {
        const sec = computeSec(clientX);
        updatePlaybackBar(sec, dur);

        if (!state.useThumbFallback && item.mediaUrl) {
          if (isFinal) {
            seekMonitor(sec, false);
          } else {
            const now = performance.now();
            if (now - lastSeekMs >= 65) {
              lastSeekMs = now;
              seekMonitor(sec, true);
            }
          }
        } else if (item.thumbBaseUrl) {
          clearTimeout(thumbTimer);
          if (isFinal) {
            img.src = `${item.thumbBaseUrl}&t=${sec.toFixed(2)}`;
          } else {
            thumbTimer = setTimeout(() => {
              img.src = `${item.thumbBaseUrl}&t=${sec.toFixed(2)}`;
            }, 150);
          }
        }
      };

      applyScrub(e.clientX, false);

      const onMove = (me) => applyScrub(me.clientX, false);
      const onUp = (ue) => {
        window.removeEventListener('mousemove', onMove);
        window.removeEventListener('mouseup', onUp);
        applyScrub(ue.clientX, true);
        state.isScrubbing = false;
        $('playbackThumb').classList.remove('dragging');
        if (wasPlaying) video.play().catch(() => {});
      };
      window.addEventListener('mousemove', onMove);
      window.addEventListener('mouseup', onUp);
    });

    const setActiveItemTrim = (startSec, endSec) => {
      const item = getSelectedItem();
      if (item) {
        item.trimStartSeconds = startSec;
        item.trimEndSeconds = endSec;
      }
      state.settings.trimStartSeconds = startSec;
      state.settings.trimEndSeconds = endSec;
    };

    $('btnSetTrimStart').onclick = () => {
      const item = getSelectedItem();
      const dur = getSelectedDuration(item);
      const end = (item?.trimEndSeconds ?? state.settings.trimEndSeconds) ?? dur;
      const newStart = Math.min(state.currentTimeSec || 0, Math.max(0, end - 0.5));
      setActiveItemTrim(newStart, item?.trimEndSeconds ?? state.settings.trimEndSeconds ?? null);
      updateTrimMarkers();
      requestEstimate();
    };

    $('btnSetTrimEnd').onclick = () => {
      const item = getSelectedItem();
      const dur = getSelectedDuration(item);
      const start = (item?.trimStartSeconds ?? state.settings.trimStartSeconds) ?? 0;
      const newEnd = Math.max(state.currentTimeSec || dur, Math.min(dur, start + 0.5));
      setActiveItemTrim(item?.trimStartSeconds ?? state.settings.trimStartSeconds ?? null, newEnd);
      updateTrimMarkers();
      requestEstimate();
    };

    $('inputTrimStart').onchange = () => {
      const val = parseTime($('inputTrimStart').value);
      if (val != null) {
        const item = getSelectedItem();
        const dur = getSelectedDuration(item);
        const end = (item?.trimEndSeconds ?? state.settings.trimEndSeconds) ?? dur;
        const clamped = Math.max(0, Math.min(end - 0.5, val));
        setActiveItemTrim(clamped, item?.trimEndSeconds ?? state.settings.trimEndSeconds ?? null);
        updateTrimMarkers();
        seekMonitor(clamped, false);
        requestEstimate();
      }
    };
    $('inputTrimEnd').onchange = () => {
      const val = parseTime($('inputTrimEnd').value);
      if (val != null) {
        const item = getSelectedItem();
        const dur = getSelectedDuration(item);
        const start = (item?.trimStartSeconds ?? state.settings.trimStartSeconds) ?? 0;
        const clamped = Math.min(dur, Math.max(start + 0.5, val));
        setActiveItemTrim(item?.trimStartSeconds ?? state.settings.trimStartSeconds ?? null, clamped);
        updateTrimMarkers();
        seekMonitor(clamped, false);
        requestEstimate();
      }
    };
    $('btnResetTrim').onclick = () => {
      setActiveItemTrim(null, null);
      updateTrimMarkers();
      requestEstimate();
    };

    document.querySelectorAll('[data-mode]').forEach((btn) => {
      btn.onclick = () => {
        state.activePresetId = null;
        state.settings.mode = btn.dataset.mode;
        renderPresets();
        syncControlsFromSettings();
        requestEstimate();
      };
    });

    const updateModeVal = (val) => {
      const n = Number(val);
      if (!Number.isFinite(n)) return;
      state.activePresetId = null;
      if (state.settings.mode === 'TargetSizeMb') state.settings.targetSizeMb = Math.max(0.5, n);
      else if (state.settings.mode === 'QualityCrf') state.settings.qualityLevel = Math.max(0, Math.min(100, Math.round(n)));
      else if (state.settings.mode === 'TargetPercent') state.settings.targetPercent = Math.max(5, Math.min(95, Math.round(n)));
      else state.settings.manualBitrateKbps = Math.max(64, Math.round(n));
      renderPresets();
      updateSliderVisual();
      requestEstimate();
    };

    $('modeRange').oninput = (e) => {
      $('modeNumber').value = e.target.value;
      updateModeVal(e.target.value);
    };
    $('modeNumber').onchange = (e) => {
      updateModeVal(e.target.value);
      syncControlsFromSettings();
    };

    document.querySelectorAll('.tab-btn').forEach((btn) => {
      btn.onclick = () => {
        document.querySelectorAll('.tab-btn').forEach((b) => b.classList.remove('active'));
        document.querySelectorAll('.tab-pane').forEach((p) => p.classList.remove('active'));
        btn.classList.add('active');
        $(`tab-${btn.dataset.tab}`).classList.add('active');
      };
    });

    const bindSelect = (id, key, parse = (v) => v) => {
      $(id).onchange = (e) => {
        state.activePresetId = null;
        state.settings[key] = parse(e.target.value);
        renderPresets();
        syncControlsFromSettings();
        requestEstimate();
      };
    };
    const bindCheck = (id, key) => {
      $(id).onchange = (e) => {
        state.activePresetId = null;
        state.settings[key] = !!e.target.checked;
        renderPresets();
        requestEstimate();
      };
    };

    bindSelect('selAcceleration', 'acceleration');
    bindSelect('selVideoCodec', 'videoCodec');
    bindSelect('selSpeed', 'speed');
    bindSelect('selContainer', 'container');
    bindSelect('selResolution', 'resolution');
    bindSelect('selBitDepth', 'bitDepth');
    bindSelect('selFpsMode', 'fpsMode');
    bindSelect('selAudioMode', 'audioMode');
    bindSelect('selAudioCodec', 'audioCodec');
    bindSelect('selAudioBitrate', 'audioBitrateKbps', Number);
    bindSelect('selAudioChannels', 'audioChannels');
    bindSelect('selAudioStream', 'audioStreamIndex', Number);
    bindSelect('selRotation', 'rotation');
    bindSelect('selDenoise', 'denoise');
    $('selOutFolderMode').onchange = (e) => {
      state.settings.outputFolderMode = e.target.value;
      post('folder:set-mode', { mode: state.settings.outputFolderMode });
      syncControlsFromSettings();
      renderSettingsModal();
      requestEstimate();
    };

    bindCheck('chkPreventUpscale', 'preventUpscale');
    bindCheck('chkHdrToSdr', 'hdrToSdr');
    bindCheck('chkFastStart', 'fastStart');
    bindCheck('chkNormalizeAudio', 'normalizeAudio');
    bindCheck('chkFlipH', 'flipHorizontal');
    bindCheck('chkFlipV', 'flipVertical');
    bindCheck('chkStripMeta', 'stripMetadata');
    bindCheck('chkStripSubs', 'stripSubtitles');
    bindCheck('chkRecycleOriginal', 'recycleOriginalOnReplace');
    bindCheck('chkAutoCopy', 'autoCopyToClipboard');

    $('inpCustomW').onchange = (e) => { state.settings.customWidth = Number(e.target.value) || 1280; requestEstimate(); };
    $('inpCustomH').onchange = (e) => { state.settings.customHeight = Number(e.target.value) || 720; requestEstimate(); };
    $('inpTargetFps').onchange = (e) => { state.settings.targetFps = Number(e.target.value) || 30; requestEstimate(); };
    $('inpCopySuffix').onchange = (e) => { state.settings.copySuffix = e.target.value || '_compressed'; requestEstimate(); };

    $('cardSaveCopy').onclick = () => {
      state.settings.outputAction = 'SaveCopy';
      syncControlsFromSettings();
      requestEstimate();
    };
    $('cardReplaceOriginal').onclick = () => {
      state.settings.outputAction = 'ReplaceOriginal';
      syncControlsFromSettings();
      requestEstimate();
    };

    const pickFolder = () => post('folder:pick', { currentPath: getActiveCopyFolderPath() });
    const openActiveFolder = () => {
      const p = getActiveCopyFolderPath();
      if (p && p !== 'Папка исходного видео') post('system:open-folder', { path: p });
    };
    $('btnPickFolder').onclick = pickFolder;
    $('btnQuickChangeFolder').onclick = pickFolder;
    $('btnEmptyChangeFolder').onclick = pickFolder;
    $('btnSettingsPickFolder').onclick = pickFolder;
    $('btnSettingsResetFolder').onclick = () => post('folder:reset-default');
    $('btnOpenActiveFolder').onclick = openActiveFolder;
    $('btnQuickOpenFolder').onclick = openActiveFolder;
    $('btnSettingsOpenFolder').onclick = openActiveFolder;

    $('btnApplySuggestedRes').onclick = () => {
      if (!state.suggestedRes) return;
      state.settings.resolution = state.suggestedRes;
      syncControlsFromSettings();
      requestEstimate();
    };

    $('btnCopyResult').onclick = () => {
      const item = getSelectedItem();
      if (item?.outputPath) post('system:copy-file', { path: item.outputPath });
    };
    $('btnReplaceFromCopy').onclick = () => {
      const item = getSelectedItem();
      if (item?.id) post('compress:replace-from-copy', { itemId: item.id, recycleOriginal: state.settings.recycleOriginalOnReplace });
    };
    $('btnRevealResult').onclick = () => {
      const item = getSelectedItem();
      if (item?.outputPath) post('system:reveal-file', { path: item.outputPath });
    };
    $('btnOpenResult').onclick = () => {
      const item = getSelectedItem();
      if (item?.outputPath) post('system:open-file', { path: item.outputPath });
    };

    $('btnToggleCmd').onclick = (e) => {
      if (e.target.id === 'btnCopyCmd') return;
      $('cmdDrawer').classList.toggle('open');
    };
    $('btnCopyCmd').onclick = () => {
      post('system:copy-text', { text: $('cmdDrawer').textContent || '' });
    };
    const startQueueEncoding = () => {
      const itemTrims = {};
      state.queue.forEach((q) => {
        itemTrims[q.id] = {
          start: q.trimStartSeconds ?? null,
          end: q.trimEndSeconds ?? null
        };
      });
      post('compress:start', {
        settings: state.settings,
        itemIds: state.queue.map((q) => q.id),
        itemTrims
      });
    };

    $('btnPrimaryEncode').onclick = () => {
      if (state.isEncoding) {
        post('compress:cancel');
      } else {
        startQueueEncoding();
      }
    };

    const openSettings = () => {
      renderSettingsModal();
      $('settingsModal').classList.add('open');
    };
    $('btnOpenSettings').onclick = openSettings;
    $('btnEmptySettings').onclick = openSettings;
    $('btnCloseSettings').onclick = () => $('settingsModal').classList.remove('open');
    $('btnDoneSettings').onclick = () => $('settingsModal').classList.remove('open');
    $('btnReinstallMenu').onclick = () => {
      $('btnReinstallMenu').disabled = true;
      $('btnUninstallMenu').disabled = true;
      $('btnReinstallMenu').textContent = 'Обновление меню…';
      $('integrationLogBox').classList.add('hidden');
      post('system:reinstall-menu');
    };
    $('btnUninstallMenu').onclick = () => {
      $('btnReinstallMenu').disabled = true;
      $('btnUninstallMenu').disabled = true;
      $('btnUninstallMenu').textContent = 'Удаление…';
      $('integrationLogBox').classList.add('hidden');
      post('system:uninstall-menu');
    };
    $('btnPickFfmpeg').onclick = () => post('system:pick-ffmpeg');

    $('btnSavePresetOpen').onclick = () => {
      $('inpPresetName').value = '';
      $('inpPresetDesc').value = '';
      $('presetModal').classList.add('open');
      setTimeout(() => $('inpPresetName').focus(), 40);
    };
    const closePreset = () => $('presetModal').classList.remove('open');
    $('btnClosePresetModal').onclick = closePreset;
    $('btnCancelPresetModal').onclick = closePreset;
    $('btnConfirmSavePreset').onclick = () => {
      const name = $('inpPresetName').value.trim();
      if (!name) {
        showToast('Введите название пресета', 'error');
        return;
      }
      post('presets:save', { name, description: $('inpPresetDesc').value.trim(), settings: state.settings });
      closePreset();
    };

    window.addEventListener('keydown', (e) => {
      if (e.target.tagName === 'INPUT' || e.target.tagName === 'SELECT') return;
      if (e.key === 'Escape') {
        $('settingsModal').classList.remove('open');
        $('presetModal').classList.remove('open');
        $('themePopover').classList.remove('open');
      } else if (e.ctrlKey && e.key === 'Enter' && state.queue.length > 0 && !state.isEncoding) {
        startQueueEncoding();
      } else if (e.code === 'Space' && state.queue.length > 0) {
        e.preventDefault();
        $('btnPlayToggle').click();
      }
    });
  }

  bindUi();

  // Standalone browser preview demo mode (supports ?theme=light&seed=sage&tab=output)
  if (!hasWebView) {
    const qp = new URLSearchParams(window.location.search);
    const demoTheme = qp.get('theme') || 'dark';
    const demoSeed = qp.get('seed') || 'system';
    const demoTab = qp.get('tab');

    handleHostEvent('app:state', {
      capabilities: { hasAnyGpu: true, hasAnyNvenc: true, gpuDisplayName: 'NVIDIA GeForce RTX 4070 Laptop GPU' },
      ffmpeg: { isValid: true, ffmpegPath: 'C:\\ffmpeg\\ffmpeg.exe' },
      integration: { modernWin11MenuInstalled: true, classicMenuInstalled: true, installDirectory: '%LocalAppData%\\Programs\\KadrPress' },
      defaultOutputFolder: 'C:\\Users\\User\\Videos\\КадрПресс',
      windowsAccentHex: '#9A0089',
      themeSeed: demoSeed,
      themeMode: demoTheme,
      presets: [
        { id: 'discord_10mb', name: 'Discord (10 МБ)', isBuiltIn: true, settings: { mode: 'TargetSizeMb', targetSizeMb: 9.6, videoCodec: 'H264' } },
        { id: 'telegram_25mb', name: 'Telegram (25 МБ)', isBuiltIn: true, settings: { mode: 'TargetSizeMb', targetSizeMb: 24.5, videoCodec: 'H264' } },
        { id: 'balance_h265', name: 'Баланс H.265 (GPU)', isBuiltIn: true, settings: { mode: 'QualityCrf', qualityLevel: 72, videoCodec: 'H265' } },
        { id: 'max_av1', name: 'Макс. сжатие AV1 (GPU)', isBuiltIn: true, settings: { mode: 'QualityCrf', qualityLevel: 68, videoCodec: 'Av1' } }
      ],
      queue: [
        {
          id: 'demo1',
          fileName: 'gameplay_recording_4k60.mp4',
          filePath: 'C:\\Users\\User\\Desktop\\gameplay_recording_4k60.mp4',
          status: 'ready',
          probe: {
            width: 1920, height: 1080, fps: 60, videoCodec: 'h264', fileSizeBytes: 184 * 1024 * 1024,
            durationSeconds: 74.2, isHdr: false, audioStreams: [{ index: 0, codec: 'aac', channels: 2, language: 'rus', title: 'Микрофон' }]
          }
        }
      ]
    });
    handleHostEvent('estimate:result', {
      itemId: 'demo1',
      encoder: { displayLabel: 'H.265 · NVENC GPU' },
      notices: [],
      displayCommand: 'ffmpeg -i gameplay_recording_4k60.mp4 -c:v hevc_nvenc -preset p4 -rc vbr -cq 25 -b:v 0 -c:a aac -b:a 128k -movflags +faststart out.mp4',
      estimate: {
        targetWidth: 1920, targetHeight: 1080,
        targetVideoBitrateKbps: 2450, targetAudioBitrateKbps: 128,
        estimatedOutputBytes: 24 * 1024 * 1024,
        deltaPercent: -86.9, savedBytes: 160 * 1024 * 1024,
        health: 'Good', healthMessage: 'Хорошая плотность потока.'
      }
    });
    if (demoTab) {
      const btn = document.querySelector(`.tab-btn[data-tab="${demoTab}"]`);
      if (btn) btn.click();
    }
    const demoPos = Number(qp.get('pos'));
    if (Number.isFinite(demoPos) && demoPos > 0) {
      state.currentTimeSec = demoPos;
      updateTrimUi();
    }
  }
})();
