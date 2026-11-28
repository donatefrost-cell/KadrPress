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
    estimate: null,
    lastResultItem: null,
    useThumbFallback: false,
    suggestedRes: null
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
      outputFolderMode: 'SameFolder',
      customOutputFolder: '',
      recycleOriginalOnReplace: true,
      autoCopyToClipboard: false
    };
  }

  const $ = (id) => document.getElementById(id);

  function post(type, payload = {}) {
    if (hasWebView) {
      window.chrome.webview.postMessage({ type, ...payload });
    }
  }

  // Formatters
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

  // Host messages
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
        if (payload.lastSettings) {
          state.settings = { ...defaultSettings(), ...payload.lastSettings };
        }
        state.queue = payload.queue || [];
        if (payload.quickPreset) {
          const found = state.presets.find((p) => p.id === payload.quickPreset);
          if (found) {
            state.activePresetId = found.id;
            state.settings = { ...defaultSettings(), ...found.settings, outputAction: 'SaveCopy' };
          }
        }
        if (state.queue.length > 0) {
          state.selectedItemId = state.queue[0].id;
        }
        renderAll();
        requestEstimate();
        break;

      case 'app:apply-preset':
        applyPresetById(payload.presetId);
        break;

      case 'queue:updated':
        state.queue = payload.queue || [];
        if (payload.selectId) {
          state.selectedItemId = payload.selectId;
        } else if (!state.queue.some((q) => q.id === state.selectedItemId)) {
          state.selectedItemId = state.queue.length > 0 ? state.queue[0].id : null;
        }
        renderWorkspaceVisibility();
        renderQueue();
        loadSelectedMonitor();
        syncControlsFromSettings();
        requestEstimate();
        break;

      case 'queue:item-updated': {
        const idx = state.queue.findIndex((q) => q.id === payload.id);
        if (idx >= 0) {
          state.queue[idx] = payload;
        }
        if (payload.id === state.selectedItemId) {
          renderGaugePanel();
        }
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
        }
        if (payload.itemId === state.selectedItemId && payload.progress) {
          renderLiveProgress(payload.progress);
        }
        renderQueue();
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
          state.settings.outputFolderMode = 'CustomFolder';
          state.settings.customOutputFolder = payload.path;
          syncControlsFromSettings();
          requestEstimate();
        }
        break;

      case 'integration:updated':
        state.integration = payload.status;
        renderSettingsModal();
        showToast(
          payload.ok ? 'Меню Проводника обновлено.' : `Ошибка установки меню: ${payload.output || 'проверьте права'}`,
          payload.ok ? 'success' : 'error'
        );
        break;

      case 'ffmpeg:updated':
        state.ffmpeg = payload.ffmpeg;
        state.capabilities = payload.capabilities;
        renderHeaderStatus();
        renderSettingsModal();
        requestEstimate();
        showToast('Путь к FFmpeg обновлён', 'success');
        break;

      case 'window:state':
        $('btnMax').textContent = payload.maximized ? '❐' : '□';
        break;

      case 'toast':
        showToast(payload.message || '', payload.kind || 'info');
        break;
    }
  }

  function getSelectedItem() {
    return state.queue.find((q) => q.id === state.selectedItemId) || null;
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
      ? `В работе: ${n} ${n === 1 ? 'видео' : n < 5 ? 'видео' : 'видеофайлов'}`
      : 'Локальная студия сжатия видео';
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
      btn.className = `preset-pill ${state.activePresetId === p.id ? 'active' : ''}`;
      btn.title = p.description || p.name;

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
    state.settings = { ...defaultSettings(), ...preset.settings, ...preserveOutput };
    renderPresets();
    syncControlsFromSettings();
    requestEstimate();
  }

  function syncControlsFromSettings() {
    const s = state.settings;

    // Mode segmented buttons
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

    // Video tab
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

    // Audio tab
    $('selAudioMode').value = s.audioMode;
    $('audioEncodeFields').classList.toggle('hidden', s.audioMode !== 'Encode');
    $('selAudioCodec').value = s.audioCodec;
    $('selAudioBitrate').value = String(s.audioBitrateKbps);
    $('selAudioChannels').value = s.audioChannels;
    $('chkNormalizeAudio').checked = !!s.normalizeAudio;
    populateAudioTracks();

    // Filters tab
    $('selRotation').value = s.rotation;
    $('selDenoise').value = s.denoise;
    $('chkFlipH').checked = !!s.flipHorizontal;
    $('chkFlipV').checked = !!s.flipVertical;
    $('chkStripMeta').checked = !!s.stripMetadata;
    $('chkStripSubs').checked = !!s.stripSubtitles;

    // Output tab
    $('cardSaveCopy').classList.toggle('active', s.outputAction === 'SaveCopy');
    $('cardReplaceOriginal').classList.toggle('active', s.outputAction === 'ReplaceOriginal');
    $('copyOptionsBox').classList.toggle('hidden', s.outputAction !== 'SaveCopy');
    $('inpCopySuffix').value = s.copySuffix || '_compressed';
    $('selOutFolderMode').value = s.outputFolderMode;
    $('customFolderRow').classList.toggle('hidden', s.outputAction !== 'SaveCopy' || s.outputFolderMode !== 'CustomFolder');
    $('inpCustomFolder').value = s.customOutputFolder || '';
    $('chkRecycleOriginal').checked = !!s.recycleOriginalOnReplace;
    $('chkAutoCopy').checked = !!s.autoCopyToClipboard;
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

  // Monitor & Trim
  function loadSelectedMonitor() {
    const item = getSelectedItem();
    const video = $('previewVideo');
    const img = $('previewThumb');
    const badges = $('monitorBadges');

    if (!item || !item.probe) {
      video.removeAttribute('src');
      video.classList.add('hidden');
      img.classList.add('hidden');
      badges.innerHTML = '';
      renderGaugePanel();
      return;
    }

    const p = item.probe;
    badges.innerHTML = '';
    const chips = [
      `${p.width}×${p.height}`,
      `${Math.round(p.fps)} к/с`,
      p.videoCodec.toUpperCase(),
      formatBytes(p.fileSizeBytes)
    ];
    chips.forEach((c) => {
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

    state.useThumbFallback = false;
    img.classList.add('hidden');
    if (item.mediaUrl) {
      video.classList.remove('hidden');
      video.src = item.mediaUrl;
      video.load();
    } else {
      video.removeAttribute('src');
      video.classList.add('hidden');
    }
    $('btnPlayToggle').textContent = '▶ Пуск';

    updateTrimUi();
    populateAudioTracks();
    renderGaugePanel();
  }

  function updateTrimUi() {
    const item = getSelectedItem();
    const dur = Math.max(0.1, item?.probe?.durationSeconds || 10);
    const start = Math.max(0, Math.min(dur - 0.1, state.settings.trimStartSeconds ?? 0));
    const end = Math.max(start + 0.1, Math.min(dur, state.settings.trimEndSeconds ?? dur));

    const startPct = (start / dur) * 100;
    const endPct = (end / dur) * 100;
    $('handleStart').style.left = `${startPct}%`;
    $('handleEnd').style.left = `${endPct}%`;
    $('trimSelection').style.left = `${startPct}%`;
    $('trimSelection').style.width = `${Math.max(0.5, endPct - startPct)}%`;

    $('inputTrimStart').value = formatTime(start);
    $('inputTrimEnd').value = formatTime(end);
    const cur = $('previewVideo').currentTime || start;
    $('trimPlayhead').style.left = `${Math.max(0, Math.min(100, (cur / dur) * 100))}%`;
    $('timeReadout').textContent = `${formatTime(cur)} / ${formatTime(dur)}`;
  }

  // Gauge / Progress / Result panel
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
    $('barEst').style.width = `${Math.max(2, (estBytes / maxBytes) * 100)}%`;

    $('lblOrigSize').textContent = formatBytes(origBytes);
    $('lblEstSize').textContent = `~${formatBytes(estBytes)}`;

    const deltaEl = $('gaugeDeltaText');
    const barEst = $('barEst');
    if (est.deltaPercent <= 0) {
      deltaEl.textContent = `${est.deltaPercent}% (−${formatBytes(est.savedBytes)})`;
      deltaEl.className = 'gauge-delta mono';
      barEst.className = 'mass-fill est';
    } else {
      deltaEl.textContent = `+${est.deltaPercent}% (больше исходника)`;
      deltaEl.className = 'gauge-delta mono warn';
      barEst.className = 'mass-fill est warn';
    }

    $('gaugeCodecInfo').textContent = `${payload.encoder.displayLabel} · ${est.targetWidth}×${est.targetHeight}`;
    $('gaugeBitrateInfo').textContent = `${est.targetVideoBitrateKbps} + ${est.targetAudioBitrateKbps} кбит/с`;

    // Advisory banner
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

    // Notices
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
      row.onclick = () => {
        state.selectedItemId = q.id;
        renderQueue();
        loadSelectedMonitor();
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
      btn.className = 'btn btn-danger btn-cta';
    } else {
      const count = state.queue.length;
      btn.textContent = count > 1 ? `Сжать все (${count})` : 'Сжать видео';
      btn.className = 'btn btn-primary btn-cta';
      btn.disabled = count === 0;
    }
  }

  function renderSettingsModal() {
    const st = state.integration;
    if (st) {
      $('statusModernMenu').textContent = `Главное меню Windows 11 (по ПКМ): ${st.modernWin11MenuInstalled ? '✓ Активно' : '✕ Не установлено'}`;
      $('statusModernMenu').style.color = st.modernWin11MenuInstalled ? 'var(--accent-saved)' : 'var(--accent-gpu)';
      $('statusClassicMenu').textContent = `Классическое меню (Shift+ПКМ): ${st.classicMenuInstalled ? '✓ Активно' : '✕ Не установлено'}`;
      $('statusClassicMenu').style.color = st.classicMenuInstalled ? 'var(--accent-saved)' : 'var(--accent-gpu)';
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
    // Window controls
    $('titlebarDrag').addEventListener('mousedown', (e) => {
      if (e.button === 0) post('window:drag');
    });
    $('btnMin').onclick = () => post('window:minimize');
    $('btnMax').onclick = () => post('window:maximize');
    $('btnClose').onclick = () => post('window:close');

    // File pickers
    $('btnEmptyPick').onclick = () => post('files:pick');
    $('btnAddFiles').onclick = () => post('files:pick');
    $('btnClearQueue').onclick = () => post('files:clear');

    // Drag & Drop via WebView2 AdditionalObjects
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

    // Video preview & trim handles
    const video = $('previewVideo');
    const img = $('previewThumb');
    video.addEventListener('error', () => {
      const item = getSelectedItem();
      if (!item || !item.thumbUrl) return;
      state.useThumbFallback = true;
      video.classList.add('hidden');
      img.classList.remove('hidden');
      img.src = item.thumbUrl;
    });
    video.addEventListener('timeupdate', () => {
      const item = getSelectedItem();
      const dur = Math.max(0.1, item?.probe?.durationSeconds || video.duration || 10);
      const end = state.settings.trimEndSeconds ?? dur;
      if (video.currentTime > end) {
        video.pause();
        video.currentTime = state.settings.trimStartSeconds ?? 0;
        $('btnPlayToggle').textContent = '▶ Пуск';
      }
      updateTrimUi();
    });
    $('btnPlayToggle').onclick = () => {
      if (state.useThumbFallback) {
        showToast('Для этого формата доступен покадровый предпросмотр на шкале обрезки', 'info');
        return;
      }
      if (video.paused) {
        const start = state.settings.trimStartSeconds ?? 0;
        if (video.currentTime < start) video.currentTime = start;
        video.play().catch(() => {});
        $('btnPlayToggle').textContent = '❚❚ Пауза';
      } else {
        video.pause();
        $('btnPlayToggle').textContent = '▶ Пуск';
      }
    };

    function seekMonitor(sec) {
      const item = getSelectedItem();
      if (!item) return;
      if (!state.useThumbFallback) {
        video.currentTime = sec;
      } else if (item.thumbBaseUrl) {
        img.src = `${item.thumbBaseUrl}&t=${sec.toFixed(2)}`;
      }
    }

    function wireTrimHandle(el, isStart) {
      el.addEventListener('mousedown', (e) => {
        e.stopPropagation();
        const rail = $('trimRail');
        const onMove = (me) => {
          const item = getSelectedItem();
          const dur = Math.max(0.1, item?.probe?.durationSeconds || 10);
          const rect = rail.getBoundingClientRect();
          const frac = Math.max(0, Math.min(1, (me.clientX - rect.left) / rect.width));
          const sec = Math.round(frac * dur * 10) / 10;
          if (isStart) {
            const end = state.settings.trimEndSeconds ?? dur;
            state.settings.trimStartSeconds = Math.min(sec, Math.max(0, end - 0.5));
          } else {
            const start = state.settings.trimStartSeconds ?? 0;
            state.settings.trimEndSeconds = Math.max(sec, Math.min(dur, start + 0.5));
          }
          updateTrimUi();
          seekMonitor(sec);
          requestEstimate();
        };
        const onUp = () => {
          window.removeEventListener('mousemove', onMove);
          window.removeEventListener('mouseup', onUp);
        };
        window.addEventListener('mousemove', onMove);
        window.addEventListener('mouseup', onUp);
      });
    }
    wireTrimHandle($('handleStart'), true);
    wireTrimHandle($('handleEnd'), false);

    $('trimRail').addEventListener('mousedown', (e) => {
      if (e.target.classList.contains('trim-handle')) return;
      const item = getSelectedItem();
      const dur = Math.max(0.1, item?.probe?.durationSeconds || 10);
      const rect = $('trimRail').getBoundingClientRect();
      const sec = Math.max(0, Math.min(dur, ((e.clientX - rect.left) / rect.width) * dur));
      seekMonitor(sec);
      updateTrimUi();
    });

    $('inputTrimStart').onchange = () => {
      const val = parseTime($('inputTrimStart').value);
      if (val != null) {
        state.settings.trimStartSeconds = val;
        updateTrimUi();
        seekMonitor(val);
        requestEstimate();
      }
    };
    $('inputTrimEnd').onchange = () => {
      const val = parseTime($('inputTrimEnd').value);
      if (val != null) {
        state.settings.trimEndSeconds = val;
        updateTrimUi();
        seekMonitor(val);
        requestEstimate();
      }
    };
    $('btnResetTrim').onclick = () => {
      state.settings.trimStartSeconds = null;
      state.settings.trimEndSeconds = null;
      updateTrimUi();
      requestEstimate();
    };

    // Mode switch & slider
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

    // Tabs
    document.querySelectorAll('.tab-btn').forEach((btn) => {
      btn.onclick = () => {
        document.querySelectorAll('.tab-btn').forEach((b) => b.classList.remove('active'));
        document.querySelectorAll('.tab-pane').forEach((p) => p.classList.remove('active'));
        btn.classList.add('active');
        $(`tab-${btn.dataset.tab}`).classList.add('active');
      };
    });

    // Settings bindings helper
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
    bindSelect('selOutFolderMode', 'outputFolderMode');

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
    $('btnPickFolder').onclick = () => post('folder:pick');

    // Suggested resolution button
    $('btnApplySuggestedRes').onclick = () => {
      if (!state.suggestedRes) return;
      state.settings.resolution = state.suggestedRes;
      syncControlsFromSettings();
      requestEstimate();
    };

    // Result action dock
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

    // Command drawer & primary CTA
    $('btnToggleCmd').onclick = (e) => {
      if (e.target.id === 'btnCopyCmd') return;
      $('cmdDrawer').classList.toggle('open');
    };
    $('btnCopyCmd').onclick = () => {
      post('system:copy-text', { text: $('cmdDrawer').textContent || '' });
    };
    $('btnPrimaryEncode').onclick = () => {
      if (state.isEncoding) {
        post('compress:cancel');
      } else {
        post('compress:start', { settings: state.settings, itemIds: state.queue.map((q) => q.id) });
      }
    };

    // Modals
    const openSettings = () => {
      renderSettingsModal();
      $('settingsModal').classList.add('open');
    };
    $('btnOpenSettings').onclick = openSettings;
    $('btnEmptySettings').onclick = openSettings;
    $('btnCloseSettings').onclick = () => $('settingsModal').classList.remove('open');
    $('btnDoneSettings').onclick = () => $('settingsModal').classList.remove('open');
    $('btnReinstallMenu').onclick = () => post('system:reinstall-menu');
    $('btnUninstallMenu').onclick = () => post('system:uninstall-menu');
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

    // Keyboard shortcuts
    window.addEventListener('keydown', (e) => {
      if (e.target.tagName === 'INPUT' || e.target.tagName === 'SELECT') return;
      if (e.key === 'Escape') {
        $('settingsModal').classList.remove('open');
        $('presetModal').classList.remove('open');
      } else if (e.ctrlKey && e.key === 'Enter' && state.queue.length > 0 && !state.isEncoding) {
        post('compress:start', { settings: state.settings, itemIds: state.queue.map((q) => q.id) });
      } else if (e.code === 'Space' && state.queue.length > 0) {
        e.preventDefault();
        $('btnPlayToggle').click();
      }
    });
  }

  bindUi();

  // Standalone browser preview demo mode (only when opened outside WebView2)
  if (!hasWebView) {
    handleHostEvent('app:state', {
      capabilities: { hasAnyGpu: true, hasAnyNvenc: true, gpuDisplayName: 'NVIDIA GeForce RTX 4070 Laptop GPU' },
      ffmpeg: { isValid: true, ffmpegPath: 'C:\\ffmpeg\\ffmpeg.exe' },
      integration: { modernWin11MenuInstalled: true, classicMenuInstalled: true, installDirectory: 'C:\\Users\\frost\\AppData\\Local\\Programs\\KadrPress' },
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
  }
})();
