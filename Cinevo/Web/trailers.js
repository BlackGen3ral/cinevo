(function () {
  let apiPromise;
  let stopActivePlayer;
  const previews = new WeakMap();
  const previewSeconds = 15;

  function youtubeApi() {
    if (window.YT?.Player) return Promise.resolve(window.YT);
    if (apiPromise) return apiPromise;

    apiPromise = new Promise((resolve, reject) => {
      const script = document.createElement('script');
      const previous = window.onYouTubeIframeAPIReady;
      let done = false;
      function finish(error) {
        if (done) return;
        done = true;
        clearTimeout(timer);
        if (window.onYouTubeIframeAPIReady === ready) window.onYouTubeIframeAPIReady = previous;
        if (error) {
          apiPromise = null;
          script.remove();
          reject(error);
        } else {
          resolve(window.YT);
        }
      }
      function ready() {
        try { previous?.(); }
        finally { finish(); }
      }
      window.onYouTubeIframeAPIReady = ready;
      script.src = 'https://www.youtube.com/iframe_api';
      script.referrerPolicy = 'strict-origin-when-cross-origin';
      script.onerror = () => finish(new Error('O YouTube não respondeu. Confira sua conexão e tente novamente.'));
      const timer = setTimeout(() => finish(new Error('O YouTube demorou para responder. Tente novamente.')), 15000);
      document.head.append(script);
    });
    return apiPromise;
  }

  function openPlayer(movie, ids) {
    const view = smartDialog('Trailer · ' + movie.title);
    const { dialog, body, status } = view;
    dialog.classList.add('trailer-dialog');
    const title = dialog.querySelector('h2');
    title.id = 'trailer-player-title';
    dialog.setAttribute('aria-labelledby', title.id);
    mountPlayer(body, status, movie, ids);
  }

  function mountPlayer(body, status, movie, ids, clip = 0, trigger = null) {
    stopActivePlayer?.();
    const dialog = body.closest('dialog');
    const stage = node('div', 'trailer-stage');
    const controls = node('div', 'trailer-tools');
    const choices = node('select');
    choices.setAttribute('aria-label', 'Escolher trailer do título');
    choices.hidden = ids.length < 2;
    ids.forEach((_, index) => {
      const option = node('option', '', 'Trailer ' + (index + 1) + ' de ' + ids.length);
      option.value = index;
      choices.append(option);
    });

    let player, frame, timer, clipTimer;
    let clipEnded = false;
    let audioOn = false;
    let index = 0;
    const tried = new Set();
    const play = button('Reproduzir', 'primary', () => {
      if (player.getPlayerState() === 1) player.pauseVideo();
      else {
        if (clipEnded) player.seekTo(0, true);
        clipEnded = false;
        player.playVideo();
      }
    });
    const audio = button('Ativar áudio', 'secondary', () => {
      audioOn = !audioOn;
      if (audioOn) {
        player.setVolume(25);
        player.unMute();
      } else {
        player.mute();
      }
      syncAudio();
    });
    function syncAudio() {
      audio.textContent = audioOn ? 'Silenciar áudio' : 'Ativar áudio';
    }
    play.disabled = true;
    audio.disabled = true;
    const reload = button('Recarregar vídeo', 'secondary', () => {
      tried.clear();
      load(index, true);
    });
    controls.append(play, audio, choices, reload);
    if (clip) controls.append(
      button('Trailer completo', 'secondary', () => openPlayer(movie, ids)),
      button('Fechar prévia', 'secondary', () => {
        stop();
        trigger?.focus();
      })
    );
    status.classList.add('trailer-state');
    status.hidden = false;
    body.append(stage, controls);
    choices.onchange = () => {
      tried.clear();
      load(Number(choices.value), true);
    };

    function clearVideo() {
      clearTimeout(timer);
      clearInterval(clipTimer);
      const previous = player;
      player = null;
      frame = null;
      try { previous?.destroy(); } catch {}
      stage.replaceChildren();
    }

    function pauseWhenHidden() {
      if (document.hidden) player?.pauseVideo?.();
    }
    document.addEventListener('visibilitychange', pauseWhenHidden);
    function stop() {
      observer.disconnect();
      dialog?.removeEventListener('close', stop);
      document.removeEventListener('visibilitychange', pauseWhenHidden);
      clearVideo();
      stage.remove();
      controls.remove();
      if (clip) status.textContent = clip + ' s · Começa sem som';
      if (stopActivePlayer === stop) stopActivePlayer = null;
    }
    const observer = new MutationObserver(() => {
      if (!stage.isConnected || dialog && !dialog.open) stop();
    });
    observer.observe(dialog || document.body, { childList: true, subtree: true, attributeFilter: ['open'] });
    dialog?.addEventListener('close', stop, { once: true });
    stopActivePlayer = stop;

    async function load(nextIndex, start = false) {
      clearVideo();
      index = nextIndex;
      tried.add(index);
      choices.value = String(index);
      play.textContent = 'Reproduzir';
      play.disabled = true;
      audio.disabled = true;
      audioOn = false;
      syncAudio();
      clipEnded = false;
      status.textContent = 'Carregando o trailer…';

      const currentFrame = node('iframe');
      frame = currentFrame;
      frame.title = (clip ? 'Prévia de ' : 'Trailer de ') + movie.title;
      frame.allow = 'autoplay; encrypted-media; fullscreen; picture-in-picture';
      frame.allowFullscreen = true;
      frame.referrerPolicy = 'strict-origin-when-cross-origin';
      const url = new URL('https://www.youtube-nocookie.com/embed/' + ids[index]);
      url.search = new URLSearchParams({
        enablejsapi: '1', origin: location.origin, playsinline: '1', rel: '0', autoplay: '0', mute: '1',
        ...(clip ? { end: String(clip), controls: '0', disablekb: '1' } : {})
      });
      frame.src = url.href;
      stage.append(frame);

      const current = () => stage.isConnected && (!dialog || dialog.open) && frame === currentFrame;
      timer = setTimeout(() => {
        if (current()) status.textContent = 'O player demorou para carregar. Use Recarregar vídeo.';
      }, 20000);

      try {
        const YT = await youtubeApi();
        if (!current()) return;
        player = new YT.Player(currentFrame, { events: {
          onReady(event) {
            if (!current()) return;
            clearTimeout(timer);
            event.target.mute();
            play.disabled = false;
            audio.disabled = false;
            status.textContent = clip ? clip + ' s · Começa sem som' : 'Trailer pronto para assistir.';
            if (trigger && document.activeElement === trigger) play.focus({ preventScroll: true });
            if (start && !document.hidden) event.target.playVideo();
          },
          onError(event) {
            if (!current()) return;
            clearTimeout(timer);
            clearInterval(clipTimer);
            play.disabled = true;
            audio.disabled = true;
            const unavailable = [100, 101, 150].includes(event.data);
            const alternative = ids.findIndex((_, candidate) => !tried.has(candidate));
            if (unavailable && alternative >= 0) {
              load(alternative, start);
              return;
            }
            status.textContent = unavailable
              ? 'As prévias encontradas estão indisponíveis para reprodução incorporada.'
              : 'O YouTube não conseguiu reproduzir esta prévia. Tente recarregar o vídeo.';
          },
          onAutoplayBlocked() {
            if (current()) status.textContent = 'Use Reproduzir para iniciar a prévia.';
          },
          onStateChange(event) {
            if (!current()) return;
            clearInterval(clipTimer);
            if (event.data === 0 && clip) finishClip();
            if (event.data === 1) {
              play.textContent = 'Pausar';
              status.textContent = clip ? 'Prévia · ' + clip + ' s' : 'Reproduzindo no Cinevo';
              if (clip) clipTimer = setInterval(() => {
                if (event.target.getCurrentTime() >= clip) {
                  finishClip();
                  event.target.pauseVideo();
                }
              }, 250);
            } else if (event.data !== 3 && !clipEnded) {
              play.textContent = 'Reproduzir';
              if (event.data === 2) status.textContent = clip ? 'Prévia pausada' : 'Trailer pausado';
            }
          }
        } });
      } catch (error) {
        if (!current()) return;
        clearTimeout(timer);
        status.textContent = error.message;
      }
    }

    function finishClip() {
      clearInterval(clipTimer);
      clipEnded = true;
      play.textContent = 'Rever prévia';
      status.textContent = 'Prévia concluída';
    }

    load(0, true);
    return stop;
  }

  function render(section, actions, movie, video, alternatives) {
    const ids = [...new Set([video, ...(Array.isArray(alternatives) ? alternatives : [])]
      .filter(id => typeof id === 'string' && /^[A-Za-z0-9_-]{11}$/.test(id)))].slice(0, 6);

    const existing = previews.get(section);
    const key = JSON.stringify([movie.id, ids]);
    if (existing?.key === key) {
      if (!actions.contains(existing.control)) actions.append(existing.control);
      return;
    }
    existing?.stop?.();
    actions.querySelector('[data-trailer-action]')?.remove();
    section.replaceChildren();

    const preview = { key };
    const status = node('p', 'trailer-state', ids.length ? previewSeconds + ' s · Começa sem som' : movie.tmdbConfigured === false
      ? 'Conecte o TMDB em Configurações ou vincule uma prévia em Editar detalhes.'
      : 'Nenhuma prévia encontrada. Você pode buscar novamente ou conferir a identificação do título.');
    status.setAttribute('role', 'status');
    const control = button(ids.length ? 'Ver prévia sem som' : 'Buscar trailer', 'secondary', async () => {
      if (ids.length) {
        preview.stop = mountPlayer(section, status, movie, ids, previewSeconds, control);
        section.scrollIntoView({ block: 'nearest', behavior: matchMedia('(prefers-reduced-motion: reduce)').matches ? 'instant' : 'smooth' });
        return;
      }

      control.disabled = true;
      status.textContent = 'Buscando uma prévia…';
      try {
        await window.refreshMovieTrailer(movie, section, actions);
        if (previews.get(section) === preview) status.textContent = 'Nenhuma prévia encontrada para este título.';
        if (section.isConnected) actions.querySelector('[data-trailer-action]')?.focus({ preventScroll: true });
      } catch (error) {
        status.textContent = error.message;
      } finally {
        control.disabled = false;
      }
    });
    if (ids.length) control.dataset.icon = 'play';
    control.dataset.trailerAction = 'true';
    preview.control = control;
    previews.set(section, preview);
    actions.append(control);
    section.append(node('h3', '', 'Trailer'), status);
  }

  window.CinevoTrailers = { render };
})();
