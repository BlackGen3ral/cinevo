(function () {
  let active;
  let rememberedVolume = 80;
  function timeLabel(milliseconds) {
    const seconds = Math.floor(Math.max(0, milliseconds) / 1000);
    const minutes = Math.floor(seconds / 60);
    const label = String(minutes % 60).padStart(2, '0') + ':' + String(seconds % 60).padStart(2, '0');
    return minutes >= 60 ? Math.floor(minutes / 60) + ':' + label : label;
  }

  function sliderFill(control) {
    const maximum = Number(control.max);
    control.style.setProperty('--fill', (maximum > 0 ? 100 * Number(control.value) / maximum : 0) + '%');
  }

  function present(info) {
    if (!info?.session) return;
    active?.dialog.close();

    const dialog = node('dialog', 'desktop-player');
    dialog.id = 'player-panel';
    dialog.setAttribute('aria-labelledby', 'desktop-player-title');
    const shell = node('div', 'desktop-player-shell');
    const canvas = node('canvas', 'desktop-video');
    canvas.setAttribute('aria-label', 'Imagem do vídeo. Clique ou pressione Enter para mostrar ou ocultar os controles.');
    canvas.tabIndex = 0;
    const screen = node('div', 'desktop-screen');
    screen.append(canvas);
    const title = node('h2', '', info.title);
    title.id = 'desktop-player-title';
    const header = node('header', 'desktop-player-head');
    const back = button('Voltar', 'secondary', () => dialog.close());
    back.dataset.icon = 'previous';
    header.append(back, title);

    const message = node('p', 'desktop-player-message', 'Carregando o vídeo…');
    message.setAttribute('role', 'status');
    const footer = node('footer', 'desktop-player-controls');
    const elapsed = node('span', '', '00:00'), duration = node('span', '', '00:00');
    const timeline = node('input', 'desktop-timeline');
    timeline.type = 'range';
    timeline.min = '0';
    timeline.max = '1';
    timeline.value = '0';
    timeline.step = '10';
    timeline.setAttribute('aria-label', 'Posição de reprodução');
    const preview = node('div', 'desktop-preview');
    preview.hidden = true;
    const previewImage = node('img');
    previewImage.alt = '';
    const previewTime = node('span');
    preview.append(previewImage, previewTime);
    const timelineTrack = node('div', 'desktop-timeline-track');
    timelineTrack.append(timeline, preview);
    const timeRow = node('div', 'desktop-time-row');
    timeRow.append(elapsed, timelineTrack, duration);

    const settings = node('details', 'desktop-player-settings');
    const settingsToggle = node('summary', 'button secondary', 'Áudio e legendas');
    settingsToggle.dataset.icon = 'settings';
    settings.append(settingsToggle);
    const settingsBody = node('div', 'desktop-track-settings');
    const trackTabs = node('div', 'desktop-track-tabs');
    trackTabs.setAttribute('role', 'group');
    trackTabs.setAttribute('aria-label', 'Configurações de reprodução');
    const audioPanel = node('div', 'desktop-track-panel');
    const subtitlePanel = node('div', 'desktop-track-panel');
    const audioTab = button('Áudio', 'secondary', () => selectTrackPanel(false));
    const subtitleTab = button('Legendas', 'secondary', () => selectTrackPanel(true));

    const optionsPanel = node('div', 'desktop-track-panel');
    const optionsTab = button('Ajustes','secondary', () => selectTrackPanel('options'));
    const preferenceNote = node('small','series-preference');
    const introLabel = node('small');
    const clearIntro = button('Limpar marca','secondary', () => run('player-intro','clear'));
    const skipIntro = button('Pular abertura','secondary skip-intro', () => {
      canvas.focus({preventScroll:true});
      run('player-seek',String(info.introEnd));
    });
    skipIntro.hidden = true;
    screen.append(skipIntro);
    if (info.series) {
      optionsPanel.append(node('strong','','Abertura da temporada'),introLabel,
        button('Marcar fim da abertura aqui','secondary',() => run('player-intro','set')), clearIntro,
        node('strong','','Idiomas desta série'), preferenceNote,
        button('Esquecer idiomas','secondary', () => run('player-reset-languages')));
    }
    const keyNames = {Space:'Espaço',ArrowLeft:'←',ArrowRight:'→',ArrowUp:'↑',ArrowDown:'↓'};
    const keyLabel = key => keyNames[key] || key.replace(/^(Key|Digit)/,'');
    const keyButtons = new Map();
    let recording;
    function resetRecording() {
      if (recording) keyButtons.get(recording).textContent = keyLabel(info.keys[recording]);
      recording = null;
    }
    optionsPanel.append(node('strong','','Atalhos do perfil'),node('small','','Clique na tecla e pressione uma letra, número, seta ou espaço.'));
    for (const [name,label] of Object.entries({toggle:'Reproduzir ou pausar',back:'Voltar 10 s',forward:'Avançar 10 s',
        fullscreen:'Tela cheia',mute:'Silenciar',intro:'Pular abertura'})) {
      const row = node('div','shortcut-row');
      const key = button(keyLabel(info.keys[name]), 'secondary', () => {
        resetRecording();
        recording = name;
        key.textContent = 'Tecla…';
      });
      key.onblur = resetRecording;
      key.setAttribute('aria-label','Alterar atalho de ' + label);
      keyButtons.set(name,key);
      row.append(node('span','',label),key);
      optionsPanel.append(row);
    }
    optionsPanel.append(button('Restaurar atalhos','secondary',() => run('player-keys',JSON.stringify(info.defaultKeys))));
    function selectTrackPanel(panel) {
      audioPanel.hidden = panel !== false;
      subtitlePanel.hidden = panel !== true;
      optionsPanel.hidden = panel !== 'options';
      audioTab.setAttribute('aria-pressed', String(!audioPanel.hidden));
      subtitleTab.setAttribute('aria-pressed', String(!subtitlePanel.hidden));
      optionsTab.setAttribute('aria-pressed', String(!optionsPanel.hidden));
    }
    trackTabs.append(audioTab, subtitleTab, optionsTab);
    settingsBody.append(trackTabs, audioPanel, subtitlePanel, optionsPanel);
    selectTrackPanel(false);
    function trackControl(panel, label, action) {
      const wrap = node('label');
      const select = node('select');
      select.setAttribute('aria-label', label);
      wrap.append(node('span', '', label), select);
      select.onchange = () => run(action, select.value);
      panel.append(wrap);
      return select;
    }
    const audio = trackControl(audioPanel, 'Faixa de áudio', 'player-audio');
    const subtitle = trackControl(subtitlePanel, 'Faixa de legenda', 'player-subtitle');
    const delay = node('input');
    delay.type = 'number';
    delay.min = '-600';
    delay.max = '600';
    delay.step = '.1';
    delay.setAttribute('aria-label', 'Ajuste da legenda em segundos');
    delay.value = String(info.delay || 0);
    const delayLabel = node('label');
    delayLabel.append(node('span', '', 'Ajuste em segundos'), delay);
    const subtitleTools = node('div', 'desktop-subtitle-tools');
    subtitleTools.append(delayLabel, button('Aplicar', 'secondary', () => {
      if (delay.reportValidity()) run('player-delay', delay.value);
    }));
    subtitlePanel.append(subtitleTools, button('Carregar arquivo de legenda', 'secondary', () => run('player-add-subtitle')));
    if (info.series) {
      for (const [panel,select,action] of [[audioPanel,audio,'player-audio'],[subtitlePanel,subtitle,'player-subtitle']]) {
        panel.append(node('small','','Ao trocar a faixa, o Cinevo lembra o idioma identificado para os próximos episódios.'),
          button('Usar na série','secondary',() => { if (!select.disabled) run(action,select.value); }));
      }
    }
    settings.append(settingsBody);

    const transport = node('div', 'desktop-transport');
    const rewind = button('−10 s', 'secondary', () => seek(-10000));
    const play = button('Pausar', 'primary', () => run('player-toggle'));
    const forward = button('+10 s', 'secondary', () => seek(10000));
    rewind.setAttribute('aria-label', 'Voltar 10 segundos');
    forward.setAttribute('aria-label', 'Avançar 10 segundos');
    const centerPlay = button('Continuar', 'primary desktop-center-play', () => run('player-toggle', undefined, true));
    centerPlay.hidden = true;
    centerPlay.dataset.icon = 'play';
    screen.append(centerPlay);
    const playback = node('div', 'desktop-playback-buttons');
    playback.append(rewind, play, forward);
    const volume = node('input');
    volume.type = 'range';
    volume.min = '0';
    volume.max = '100';
    volume.value = String(info.volume);
    volume.setAttribute('aria-label', 'Volume');
    volume.oninput = () => sliderFill(volume);
    volume.onchange = () => run('player-volume', volume.value);
    if (info.volume > 0) rememberedVolume = info.volume;
    const mute = button('Silenciar', 'secondary desktop-icon-button', toggleMute);
    mute.dataset.icon = 'volume';
    const volumeLabel = node('div', 'desktop-volume');
    volumeLabel.append(mute, volume);
    const next = button('Próximo episódio', 'secondary', () => playNext());
    next.hidden = true;
    const full = button('Tela cheia', 'secondary', async () => {
      try {
        if (document.fullscreenElement === shell) await document.exitFullscreen();
        else await shell.requestFullscreen();
      } catch { showMessage('A tela cheia não pôde ser ativada.'); }
    });
    full.classList.add('desktop-icon-button');
    full.dataset.icon = 'expand';
    const actions = node('div', 'desktop-player-actions');
    actions.append(next, settings, full);
    transport.append(volumeLabel, playback, actions);

    const upNext = node('div', 'desktop-up-next');
    const nextText = node('p');
    const nextActions = node('div', 'desktop-next-actions');
    const countdown = node('p', 'desktop-next-countdown');
    nextActions.append(button('Assistir agora', 'primary', () => playNext()), button('Cancelar', 'secondary', () => cancelNext()));
    upNext.append(countdown, nextText, nextActions);
    upNext.hidden = true;
    screen.append(upNext);
    footer.append(message, timeRow, transport);
    shell.append(header, screen, footer);
    dialog.append(shell);
    document.body.append(dialog);

    const session = info.session;
    const video = new AbortController();
    let statusTimer, hideTimer, nextTimer, previewTimer, previewRequest, previewUrl;
    let scrubbing = false, pending = false, stopped = false, cancelledNext = false;
    let hasPicture = false, sequence = 0, polling = false;
    let transportChange = null;
    active = { dialog, session, reveal, toggle: () => run('player-toggle') };

    function showMessage(text) { message.textContent = text; }
    function toggleMute() {
      if (info.volume > 0) rememberedVolume = info.volume;
      run('player-volume', String(info.volume > 0 ? 0 : rememberedVolume));
    }
    function cancelNext() {
      cancelledNext = true;
      clearInterval(nextTimer);
      nextTimer = null;
      upNext.hidden = true;
    }
    async function playNext() {
      if (!info.nextId || pending) return;
      const id = info.nextId;
      cancelNext();
      pending = true;
      try { await transferAction('play', id); }
      catch (error) { showMessage(error.message); }
      finally { pending = false; }
    }

    function updateTracks(select, values, selected, empty) {
      if (document.activeElement === select) return;
      const descriptor = JSON.stringify(values);
      if (select.dataset.tracks !== descriptor) {
        select.dataset.tracks = descriptor;
        select.replaceChildren(...values.map(track => {
          const option = node('option', '', track.name);
          option.value = String(track.id);
          return option;
        }));
        if (!values.length) select.append(node('option', '', empty));
      }
      select.disabled = !values.length;
      if (values.some(track => track.id === selected)) select.value = String(selected);
    }

    function renderTransport(state) {
      const playing = state === 3, ended = state === 6;
      play.textContent = playing ? 'Pausar' : ended ? 'Rever' : 'Continuar';
      play.title = play.textContent;
      play.dataset.icon = playing ? 'pause' : 'play';
      play.disabled = ![3, 4, 6].includes(state);
      const showCenterPlay = hasPicture && [4, 6].includes(state);
      if (!showCenterPlay && document.activeElement === centerPlay) canvas.focus({ preventScroll: true });
      centerPlay.hidden = !showCenterPlay;
      centerPlay.textContent = ended ? 'Rever' : 'Continuar';
    }

    function update(data) {
      if (stopped || data.session !== session) return;
      const oldState = info.state, oldVolume = info.volume;
      const previousChange = transportChange;
      info = data;
      const playing = data.state === 3, ended = data.state === 6;
      if (transportChange && (data.state === transportChange.target || [5, 6, 7].includes(data.state) ||
        performance.now() >= transportChange.deadline)) transportChange = null;
      renderTransport(transportChange?.target ?? data.state);
      if (oldVolume !== data.volume) volume.value = String(data.volume);
      if (data.volume > 0) rememberedVolume = data.volume;
      sliderFill(volume);
      mute.dataset.icon = data.volume ? 'volume' : 'muted';
      mute.textContent = mute.title = data.volume ? 'Silenciar' : 'Restaurar volume';
      next.hidden = !data.nextId;
      skipIntro.hidden = !data.series || ![3,4].includes(data.state) || !data.introEnd ||
        data.introEnd >= data.duration || data.position >= data.introEnd || settings.open;
      if (settings.open) {
        for (const [name,key] of keyButtons)
          if (recording !== name) setText(key,keyLabel(data.keys[name]));
        clearIntro.hidden = !data.introEnd;
        setText(introLabel,data.introEnd ? 'Pular até ' + timeLabel(data.introEnd) + ' nesta temporada.' : 'Pause no fim da abertura para salvar o ponto.');
        const language = code => ({off:'Desativado',por:'Português',eng:'Inglês',spa:'Espanhol',fra:'Francês',deu:'Alemão',jpn:'Japonês',ita:'Italiano',kor:'Coreano'})[code] || code || 'Padrão';
        setText(preferenceNote,'Áudio · ' + language(data.seriesAudio) + ' / Legendas · ' + language(data.seriesSubtitle));
      }
      elapsed.textContent = timeLabel(scrubbing ? Number(timeline.value) : data.position);
      duration.textContent = timeLabel(data.duration);
      timeline.max = String(Math.max(1, data.duration));
      timeline.disabled = !data.duration;
      if (!scrubbing) timeline.value = String(data.position);
      updateTimeline();
      if (transportChange) {
        showMessage(transportChange.target === 4 ? 'Pausando…' : 'Retomando…');
      } else if (oldState !== data.state || previousChange || message.textContent === 'Carregando o vídeo…') {
        if (data.state === 7) showMessage('O Cinevo não conseguiu reproduzir este vídeo.');
        else if (ended) showMessage('Reprodução concluída');
        else if (data.state === 4) showMessage('Em pausa');
        else if (playing && hasPicture) showMessage('');
        if (!playing) reveal();
      }
      if (settings.open) {
        updateTracks(audio, data.audio, data.audioTrack, 'Sem faixas disponíveis');
        updateTracks(subtitle, data.subtitle, data.subtitleTrack, 'Sem legendas');
      }
      if (ended && data.nextId && !cancelledNext && !nextTimer) {
        const deadline = Date.now() + 10000;
        upNext.hidden = false;
        const tick = () => {
          const left = Math.max(0, Math.ceil((deadline - Date.now()) / 1000));
          countdown.textContent = 'Próximo episódio em ' + left + ' s';
          nextText.textContent = data.nextTitle || 'Próximo episódio';
          if (left === 0) playNext();
        };
        tick();
        nextTimer = setInterval(tick, 250);
      }
    }

    function scheduleStatus(delay = transportChange ? 80 : 650) {
      clearTimeout(statusTimer);
      if (!stopped && !polling) statusTimer = setTimeout(poll, delay);
    }

    async function poll() {
      polling = true;
      const version = sequence;
      try {
        const result = await transferAction('player-status', session);
        if (version === sequence) update(result);
      } catch (error) {
        if (!stopped) showMessage(error.message);
      } finally {
        polling = false;
        scheduleStatus();
      }
    }

    async function run(action, value, hideOnSuccess = false) {
      if (stopped || pending) return;
      pending = true;
      sequence++;
      const toggling = action === 'player-toggle';
      let success = false;
      try {
        if (toggling && info.state === 6) cancelledNext = false;
        if (toggling && [3, 4].includes(transportChange?.target ?? info.state)) {
          const pause = (transportChange?.target ?? info.state) === 3;
          transportChange = { target: pause ? 4 : 3, deadline: performance.now() + 2200 };
          renderTransport(transportChange.target);
          showMessage(pause ? 'Pausando…' : 'Retomando…');
          action = 'player-set-paused';
          value = String(pause);
        }
        update(await transferAction(action, session, value));
        success = true;
        if (action === 'player-keys') showMessage('Atalhos salvos para este perfil.');
        if (info.series && (action === 'player-audio' || action === 'player-subtitle'))
          showMessage(info.languageSaved ? 'Preferência salva para esta série.' : 'Idioma não identificado. Faixa salva apenas neste arquivo.');
        if (action === 'player-delay') showMessage('Ajuste de legenda salvo.');
      } catch (error) {
        if (toggling) {
          transportChange = null;
          renderTransport(info.state);
        }
        showMessage(error.message);
      } finally {
        pending = false;
        if (toggling) scheduleStatus(0);
        if (hideOnSuccess && success) hideControls();
        else reveal();
      }
    }

    function seek(offset) {
      if (info.duration) run('player-seek', String(Math.round(Math.max(0, Math.min(info.duration, info.position + offset)))));
    }
    function updateTimeline() {
      sliderFill(timeline);
      timeline.setAttribute('aria-valuetext', timeLabel(Number(timeline.value)) + ' de ' + timeLabel(info.duration));
    }
    timeline.oninput = () => {
      scrubbing = true;
      elapsed.textContent = timeLabel(Number(timeline.value));
      updateTimeline();
    };
    timeline.onchange = () => { scrubbing = false; run('player-seek', timeline.value); };
    settings.ontoggle = () => {
      resetRecording();
      update(info);
      if (settings.open || !dialog.classList.contains('controls-hidden')) reveal();
    };

    function clearPreview() {
      clearTimeout(previewTimer);
      previewRequest?.abort();
      if (previewUrl) URL.revokeObjectURL(previewUrl);
      previewUrl = null;
      previewImage.removeAttribute('src');
      delete preview.dataset.position;
      preview.hidden = true;
    }
    timeline.onpointermove = event => {
      if (!info.previews || !info.duration || event.pointerType !== 'mouse') return;
      const rect = timeline.getBoundingClientRect();
      const fraction = Math.max(0, Math.min(1, (event.clientX - rect.left) / rect.width));
      const position = Math.floor(fraction * info.duration / 10000) * 10000;
      if (preview.dataset.position === String(position)) {
        preview.style.left = Math.max(82, Math.min(rect.width - 82, fraction * rect.width)) + 'px';
        return;
      }
      clearPreview();
      preview.dataset.position = position;
      previewTimer = setTimeout(async () => {
        const controller = previewRequest = new AbortController();
        try {
          const response = await request('/api/player/preview/' + session + '?position=' + position, { signal: controller.signal });
          const image = await response.blob();
          if (controller.signal.aborted || stopped) return;
          previewUrl = URL.createObjectURL(image);
          previewImage.src = previewUrl;
          previewTime.textContent = timeLabel(position);
          preview.style.left = Math.max(82, Math.min(rect.width - 82, fraction * rect.width)) + 'px';
          preview.hidden = false;
        } catch { if (!controller.signal.aborted) delete preview.dataset.position; }
      }, 180);
    };
    timeline.onpointerleave = clearPreview;

    function reveal() {
      const wasHidden = dialog.classList.contains('controls-hidden');
      if (wasHidden) dialog.classList.remove('controls-hidden');
      clearTimeout(hideTimer);
      if (info.state === 3) hideTimer = setTimeout(() => {
        const expanded = document.fullscreenElement === shell;
        const interaction = expanded ? ':active, :has(:focus-visible)' : ':hover, :focus-within';
        if (!settings.open && !scrubbing && !footer.matches(interaction) && !header.matches(interaction))
          hideControls();
      }, 3200);
      return wasHidden;
    }
    function hideControls() {
      clearTimeout(hideTimer);
      if (settings.open) settings.open = false;
      clearPreview();
      canvas.focus({ preventScroll: true });
      clearTimeout(hideTimer);
      dialog.classList.add('controls-hidden');
    }
    function toggleControls() {
      if (dialog.classList.contains('controls-hidden')) reveal();
      else hideControls();
    }
    function fullscreenChanged() {
      const expanded = document.fullscreenElement === shell;
      full.textContent = full.title = expanded ? 'Sair da tela cheia' : 'Tela cheia';
      full.dataset.icon = expanded ? 'collapse' : 'expand';
      if (expanded && info.state === 3) hideControls();
      else reveal();
    }
    dialog.addEventListener('pointermove', reveal);
    dialog.addEventListener('focusin', reveal);
    screen.onclick = event => { if (event.target === canvas || event.target === screen) toggleControls(); };
    dialog.addEventListener('cancel', event => {
      event.preventDefault();
      if (settings.open) { settings.open = false; settingsToggle.focus({ preventScroll: true }); }
      else if (document.fullscreenElement === shell) document.exitFullscreen().catch(() => {});
      else dialog.close();
    });
    dialog.addEventListener('keydown', event => {
      if (recording && event.key !== 'Tab') {
        event.preventDefault();
        event.stopPropagation();
        if (event.key === 'Escape') { resetRecording(); return; }
        if (event.ctrlKey || event.altKey || event.metaKey || !/^(Space|Arrow(Left|Right|Up|Down)|Key[A-Z]|Digit[0-9])$/.test(event.code)) {
          showMessage('Use uma letra, número, seta ou espaço.'); return;
        }
        const keys = {...info.keys, [recording]:event.code};
        const other = Object.keys(info.keys).find(k => info.keys[k] === event.code);
        if (other) keys[other] = info.keys[recording];
        resetRecording();
        run('player-keys',JSON.stringify(keys));
        return;
      }
      if (event.key === 'Enter' && event.target === canvas) {
        event.preventDefault();
        if (!event.repeat) toggleControls();
        return;
      }
      reveal();
      if (event.target.matches('input, select') ||
          (event.target.matches('button, summary') && (event.code === 'Space' || event.key === 'Enter' || event.key.startsWith('Arrow')))) return;
      if (event.ctrlKey || event.altKey || event.metaKey) return;
      const action = Object.keys(info.keys).find(k => info.keys[k] === event.code);
      if (!action) return;
      event.preventDefault();
      if (event.repeat && !['back','forward'].includes(action)) return;
      if (action === 'toggle') run('player-toggle');
      if (action === 'back' || action === 'forward') seek(action === 'back' ? -10000 : 10000);
      if (action === 'fullscreen') full.click();
      if (action === 'mute') toggleMute();
      if (action === 'intro' && !skipIntro.hidden) skipIntro.click();
    });
    document.addEventListener('fullscreenchange', fullscreenChanged);
    dialog.addEventListener('close', () => {
      stopped = true;
      video.abort();
      clearPreview();
      clearTimeout(statusTimer);
      clearTimeout(hideTimer);
      clearInterval(nextTimer);
      document.removeEventListener('fullscreenchange', fullscreenChanged);
      dialog.remove();
      window.updateAmbience?.();
      if (active?.session === session) active = null;
      transferAction('player-stop', session).then(() => refresh(false, true)).catch(error => { $('#status').textContent = error.message; });
    }, { once: true });
    dialog.showModal();
    window.updateAmbience?.();
    fullscreenChanged();
    canvas.focus({ preventScroll: true });
    update(info);
    canvas.addEventListener('webglcontextlost', event => {
      event.preventDefault();
      showMessage('A imagem do player foi interrompida.');
    });
    let draw;
    try { draw = CinevoFrames.makeRenderer(canvas); }
    catch (error) {
      transferAction('player-stop', session).catch(() => {});
      showMessage(error.message);
      return;
    }
    canvas.addEventListener('webglcontextrestored', () => { draw = CinevoFrames.makeRenderer(canvas); });
    CinevoFrames.stream(session, (pixels, frame) => {
      draw(pixels, frame);
      if (!hasPicture) {
        hasPicture = true;
        update(info);
        if (!dialog.classList.contains('controls-hidden')) reveal();
      }
    }, video.signal).catch(error => { if (!stopped) showMessage(error.message); });
    poll();
  }

  window.addEventListener('pagehide', () => {
    if (!active) return;
    fetch('/api/action', {
      method: 'POST', keepalive: true,
      headers: { ...headers, 'Content-Type': 'application/json' },
      body: JSON.stringify({ name: 'player-stop', id: active.session })
    }).catch(() => {});
  });
  window.cinevoRevealControls = () => active?.reveal() || false;
  window.cinevoTogglePlayback = () => active?.toggle();
  window.CinevoDesktopPlayer = { present };
})();
