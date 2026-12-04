(function () {
  let active;
  function timeLabel(milliseconds) {
    const seconds = Math.floor(Math.max(0, milliseconds) / 1000);
    const minutes = Math.floor(seconds / 60);
    const label = String(minutes % 60).padStart(2, '0') + ':' + String(seconds % 60).padStart(2, '0');
    return minutes >= 60 ? Math.floor(minutes / 60) + ':' + label : label;
  }

  function present(info) {
    if (!info?.session) return;
    active?.dialog.close();

    const dialog = node('dialog', 'desktop-player');
    dialog.id = 'player-panel';
    dialog.setAttribute('aria-labelledby', 'desktop-player-title');
    const canvas = node('canvas', 'desktop-video');
    canvas.setAttribute('aria-label', 'Imagem do vídeo');
    canvas.tabIndex = 0;
    const screen = node('div', 'desktop-screen');
    screen.append(canvas);
    const title = node('h2', '', info.title);
    title.id = 'desktop-player-title';
    const header = node('header', 'desktop-player-head');
    const back = button('‹ Voltar', 'secondary', () => dialog.close());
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
    settings.append(node('summary', 'button secondary', 'Áudio e legendas'));
    const settingsBody = node('div', 'desktop-track-settings');
    function trackControl(label, action) {
      const wrap = node('label', '');
      const select = node('select');
      wrap.append(node('span', '', label), select);
      select.onchange = () => run(action, select.value);
      settingsBody.append(wrap);
      return select;
    }
    const audio = trackControl('Faixa de áudio', 'player-audio');
    const subtitle = trackControl('Faixa de legenda', 'player-subtitle');
    const delay = node('input');
    delay.type = 'number';
    delay.min = '-600';
    delay.max = '600';
    delay.step = '.1';
    delay.value = String(info.delay || 0);
    const delayLabel = node('label');
    delayLabel.append(node('span', '', 'Ajuste de legenda em segundos'), delay);
    settingsBody.append(delayLabel, button('Aplicar ajuste', 'secondary', () => run('player-delay', delay.value)),
      button('Adicionar legenda', 'secondary', () => run('player-add-subtitle')));
    settings.append(settingsBody);

    const transport = node('div', 'desktop-transport');
    const rewind = button('−10 s', 'secondary', () => seek(-10000));
    const play = button('Pausar', 'primary', () => run('player-toggle'));
    const forward = button('+10 s', 'secondary', () => seek(10000));
    const volume = node('input');
    volume.type = 'range';
    volume.min = '0';
    volume.max = '100';
    volume.value = String(info.volume);
    volume.setAttribute('aria-label', 'Volume');
    volume.onchange = () => run('player-volume', volume.value);
    const volumeLabel = node('label', 'desktop-volume');
    volumeLabel.append(node('span', '', 'Volume'), volume);
    const next = button('Próximo episódio', 'secondary', () => playNext());
    next.hidden = true;
    const full = button('Tela cheia', 'secondary', async () => {
      try {
        if (document.fullscreenElement === dialog) await document.exitFullscreen();
        else await dialog.requestFullscreen();
      } catch { showMessage('A tela cheia não pôde ser ativada.'); }
    });
    transport.append(rewind, play, forward, settings, next, volumeLabel, full);

    const upNext = node('div', 'desktop-up-next');
    const nextText = node('p');
    upNext.append(nextText, button('Cancelar', 'secondary', () => cancelNext()));
    upNext.hidden = true;
    screen.append(upNext);
    footer.append(message, timeRow, transport);
    dialog.append(header, screen, footer);
    document.body.append(dialog);

    const session = info.session;
    const video = new AbortController();
    let statusTimer, hideTimer, nextTimer, previewTimer, previewRequest, previewUrl;
    let scrubbing = false, pending = false, stopped = false, cancelledNext = false;
    let hasPicture = false, sequence = 0;
    active = { dialog, session, reveal, toggle: () => run('player-toggle') };

    function showMessage(text) { message.textContent = text; }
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

    function update(data) {
      if (stopped || data.session !== session) return;
      const oldState = info.state;
      info = data;
      const playing = data.state === 3, ended = data.state === 6;
      play.textContent = playing ? 'Pausar' : ended ? 'Rever' : 'Continuar';
      play.disabled = ![3, 4, 6].includes(data.state);
      next.hidden = !data.nextId;
      elapsed.textContent = timeLabel(scrubbing ? Number(timeline.value) : data.position);
      duration.textContent = timeLabel(data.duration);
      timeline.max = String(Math.max(1, data.duration));
      timeline.disabled = !data.duration;
      if (!scrubbing) timeline.value = String(data.position);
      if (oldState !== data.state || message.textContent === 'Carregando o vídeo…') {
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
          nextText.textContent = (data.nextTitle || 'Próximo episódio') + ' em ' + left + ' s';
          if (left === 0) playNext();
        };
        tick();
        nextTimer = setInterval(tick, 250);
      }
    }

    async function poll() {
      const version = sequence;
      try {
        const result = await transferAction('player-status', session);
        if (version === sequence) update(result);
      } catch (error) {
        if (!stopped) showMessage(error.message);
      } finally {
        if (!stopped) statusTimer = setTimeout(poll, 650);
      }
    }

    async function run(action, value) {
      if (stopped || pending) return;
      pending = true;
      sequence++;
      try {
        if (action === 'player-toggle' && info.state === 6) cancelledNext = false;
        update(await transferAction(action, session, value));
        if (action === 'player-delay') showMessage('Ajuste de legenda salvo.');
      } catch (error) { showMessage(error.message); }
      finally { pending = false; reveal(); }
    }

    function seek(offset) {
      if (info.duration) run('player-seek', String(Math.round(Math.max(0, Math.min(info.duration, info.position + offset)))));
    }
    timeline.oninput = () => { scrubbing = true; elapsed.textContent = timeLabel(Number(timeline.value)); };
    timeline.onchange = () => { scrubbing = false; run('player-seek', timeline.value); };
    settings.ontoggle = () => {
      if (settings.open) update(info);
      reveal();
    };

    function clearPreview() {
      clearTimeout(previewTimer);
      previewRequest?.abort();
      if (previewUrl) URL.revokeObjectURL(previewUrl);
      previewUrl = null;
      previewImage.removeAttribute('src');
      preview.hidden = true;
    }
    timeline.onpointermove = event => {
      if (!info.previews || !info.duration || event.pointerType !== 'mouse') return;
      const rect = timeline.getBoundingClientRect();
      const fraction = Math.max(0, Math.min(1, (event.clientX - rect.left) / rect.width));
      const position = Math.floor(fraction * info.duration / 10000) * 10000;
      if (!preview.hidden && preview.dataset.position === String(position)) return;
      clearPreview();
      previewTimer = setTimeout(async () => {
        const controller = previewRequest = new AbortController();
        try {
          const response = await request('/api/player/preview/' + session + '?position=' + position, { signal: controller.signal });
          const image = await response.blob();
          if (controller.signal.aborted || stopped) return;
          previewUrl = URL.createObjectURL(image);
          previewImage.src = previewUrl;
          previewTime.textContent = timeLabel(position);
          preview.dataset.position = position;
          preview.style.left = Math.max(82, Math.min(rect.width - 82, fraction * rect.width)) + 'px';
          preview.hidden = false;
        } catch {}
      }, 180);
    };
    timeline.onpointerleave = clearPreview;

    function reveal() {
      const wasHidden = dialog.classList.contains('controls-hidden');
      dialog.classList.remove('controls-hidden');
      clearTimeout(hideTimer);
      if (info.state === 3) hideTimer = setTimeout(() => {
        if (!settings.open && !footer.matches(':hover, :focus-within') && !header.matches(':hover, :focus-within'))
          dialog.classList.add('controls-hidden');
      }, 3200);
      return wasHidden;
    }
    function fullscreenChanged() { full.textContent = document.fullscreenElement === dialog ? 'Sair da tela cheia' : 'Tela cheia'; }
    dialog.addEventListener('pointermove', reveal);
    dialog.addEventListener('focusin', reveal);
    screen.onclick = event => { if (event.target === canvas || event.target === screen) run('player-toggle'); };
    dialog.addEventListener('cancel', event => {
      event.preventDefault();
      if (settings.open) settings.open = false;
      else if (document.fullscreenElement === dialog) document.exitFullscreen().catch(() => {});
      else dialog.close();
    });
    dialog.addEventListener('keydown', event => {
      reveal();
      if (event.target.matches('input, select, button, summary')) return;
      if (event.code === 'Space') { event.preventDefault(); run('player-toggle'); }
      if (event.key === 'ArrowLeft' || event.key === 'ArrowRight') { event.preventDefault(); seek(event.key === 'ArrowLeft' ? -10000 : 10000); }
      if (event.key.toLowerCase() === 'f') full.click();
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
      if (active?.session === session) active = null;
      transferAction('player-stop', session).then(() => refresh(false, true)).catch(() => {});
    }, { once: true });
    dialog.showModal();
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
        if (info.state === 3) showMessage('');
        reveal();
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
