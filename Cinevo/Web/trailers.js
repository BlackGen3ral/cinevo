(function () {
  let apiPromise;
  let stopActivePlayer;
  let stopHover;
  let connectedForPreview = false;
  const trailerActions = new WeakMap();
  const hoverTrailers = new Map();
  const previewSegments = new Map();
  const hoverDelay = 130;

  function videoIds(values) {
    if (!Array.isArray(values)) return [];
    return [...new Set(values.filter(id => typeof id === 'string' && /^[A-Za-z0-9_-]{11}$/.test(id)))].slice(0, 6);
  }

  function trailerFrame(movie, id, preview = false, start = 0) {
    const frame = node('iframe');
    frame.title = (preview ? 'Prévia de ' : 'Trailer de ') + movie.title;
    frame.allow = preview ? 'autoplay; encrypted-media' : 'autoplay; encrypted-media; fullscreen; picture-in-picture';
    frame.allowFullscreen = !preview;
    frame.referrerPolicy = 'strict-origin-when-cross-origin';
    if (preview) frame.tabIndex = -1;
    const url = new URL('https://www.youtube-nocookie.com/embed/' + id);
    url.search = new URLSearchParams({
      enablejsapi: '1', origin: location.origin, playsinline: '1', rel: '0', autoplay: '0', mute: '1',
      ...(preview ? { controls: '0', disablekb: '1', fs: '0' } : {}),
      ...(start ? { start: String(Math.floor(start)) } : {})
    });
    frame.src = url.href;
    return frame;
  }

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
    stopHover?.();
    const view = smartDialog('Trailer · ' + movie.title);
    const { dialog, body, status } = view;
    dialog.classList.add('trailer-dialog');
    const title = dialog.querySelector('h2');
    title.id = 'trailer-player-title';
    dialog.setAttribute('aria-labelledby', title.id);
    mountPlayer(body, status, movie, ids);
  }

  function mountPlayer(body, status, movie, ids) {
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

    let player, frame, timer;
    let audioOn = false;
    let index = 0;
    const tried = new Set();
    const play = button('Reproduzir', 'primary', () => {
      if (player.getPlayerState() === 1) player.pauseVideo();
      else player.playVideo();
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
    status.classList.add('trailer-state');
    status.hidden = false;
    body.append(stage, controls);
    window.updateAmbience?.();
    choices.onchange = () => {
      tried.clear();
      load(Number(choices.value), true);
    };

    function clearVideo() {
      clearTimeout(timer);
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
      window.updateAmbience?.();
      controls.remove();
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
      status.textContent = 'Carregando o trailer…';

      const currentFrame = trailerFrame(movie, ids[index]);
      frame = currentFrame;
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
            status.textContent = 'Trailer pronto para assistir.';
            if (start && !document.hidden) event.target.playVideo();
          },
          onError(event) {
            if (!current()) return;
            clearTimeout(timer);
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
            if (current()) status.textContent = 'Use Reproduzir para iniciar o trailer.';
          },
          onStateChange(event) {
            if (!current()) return;
            if (event.data === 1) {
              play.textContent = 'Pausar';
              status.textContent = 'Reproduzindo no Cinevo';
            } else if (event.data !== 3) {
              play.textContent = 'Reproduzir';
              if (event.data === 2) status.textContent = 'Trailer pausado';
            }
          }
        } });
      } catch (error) {
        if (!current()) return;
        clearTimeout(timer);
        status.textContent = error.message;
      }
    }

    load(0, true);
  }

  function render(section, actions, movie, video, alternatives) {
    const ids = videoIds([video, ...(Array.isArray(alternatives) ? alternatives : [])]);
    if (ids.length) storeHoverTrailers(movie, Promise.resolve(ids));

    const existing = trailerActions.get(section);
    const key = JSON.stringify([movie.id, ids]);
    if (existing?.key === key) {
      if (!actions.contains(existing.control)) actions.append(existing.control);
      return;
    }
    actions.querySelector('[data-trailer-action]')?.remove();
    section.replaceChildren();

    const action = { key };
    const status = node('p', 'trailer-state', movie.tmdbConfigured === false
      ? 'Conecte o TMDB em Configurações ou vincule uma prévia em Editar detalhes.'
      : 'Nenhuma prévia encontrada. Você pode buscar novamente ou conferir a identificação do título.');
    status.setAttribute('role', 'status');
    const control = button(ids.length ? 'Assistir trailer' : 'Buscar trailer', 'secondary', async () => {
      if (ids.length) {
        openPlayer(movie, ids);
        return;
      }

      control.disabled = true;
      status.textContent = 'Buscando uma prévia…';
      try {
        await window.refreshMovieTrailer(movie, section, actions);
        if (trailerActions.get(section) === action) status.textContent = 'Nenhum trailer encontrado para este título.';
        if (section.isConnected) actions.querySelector('[data-trailer-action]')?.focus({ preventScroll: true });
      } catch (error) {
        status.textContent = error.message;
      } finally {
        control.disabled = false;
      }
    });
    if (ids.length) control.dataset.icon = 'play';
    control.dataset.trailerAction = 'true';
    action.control = control;
    trailerActions.set(section, action);
    actions.append(control);
    if (!ids.length) section.append(node('h3', '', 'Trailer'), status);
  }

  function storeHoverTrailers(movie, lookup) {
    const key = movieDetailKey(movie);
    if (hoverTrailers.size >= 100 && !hoverTrailers.has(key)) hoverTrailers.delete(hoverTrailers.keys().next().value);
    hoverTrailers.set(key, { expires: Date.now() + 5 * 60_000, lookup });
    return lookup;
  }

  function lookupHoverTrailers(movie) {
    if (movie.customTrailer) return Promise.resolve(videoIds([movie.customTrailer]));
    const key = movieDetailKey(movie);
    const cached = hoverTrailers.get(key);
    if (cached?.expires > Date.now()) return cached.lookup;
    if (movie.tmdbConfigured === false) return Promise.resolve([]);
    const lookup = transferAction('movie-trailer-preview', movie.id).then(videoIds).catch(() => {
      if (hoverTrailers.get(key)?.lookup === lookup) hoverTrailers.delete(key);
      return [];
    });
    return storeHoverTrailers(movie, lookup);
  }

  function trailerSegments(duration, startHint = 0) {
    if (duration < 28) {
      const start = Math.min(3, Math.max(0, duration - 15));
      return [[start, Math.min(duration, start + 15)]];
    }
    const first = startHint ? Math.min(startHint, Math.floor(duration) - 18) : Math.round(duration * .28);
    const second = Math.max(first + 9, Math.round(duration * .55));
    return [[first, first + 8], [second, Math.min(second + 7, duration - 2)]];
  }

  function bindPreview(art, movie) {
    let stop;
    art.addEventListener('pointerenter', event => {
      if (event.pointerType !== 'mouse' || art.clientWidth < 110 || document.hidden || document.querySelector('dialog[open]')) return;
      if (movie.tmdbConfigured === false && !movie.customTrailer && !hoverTrailers.has(movieDetailKey(movie))) return;
      stopHover?.();
      if (!connectedForPreview) {
        connectedForPreview = true;
        for (const origin of ['https://www.youtube.com', 'https://www.youtube-nocookie.com']) {
          const link = node('link');
          link.rel = 'preconnect';
          link.href = origin;
          document.head.append(link);
        }
        youtubeApi().catch(() => {});
      }
      stop = beginHover(art, movie);
    });
    art.addEventListener('pointerleave', () => stop?.());
    art.addEventListener('pointerdown', () => stop?.());
  }

  function beginHover(art, movie) {
    let stage, screen, progress, indicator, film, frame, startupTimer, playbackTimer, tick;
    const posterButton = art.closest('.poster-button');
    let posterTooltip;
    let stopped = false;
    const active = () => art.isConnected && art.matches(':hover') && !document.hidden && !document.querySelector('dialog[open]');
    const observer = new MutationObserver(() => { if (!active()) stop(); });
    observer.observe(document.body, { childList: true, subtree: true, attributeFilter: ['open'] });
    const visible = new IntersectionObserver(([entry]) => { if (!entry.isIntersecting) stop(); });
    visible.observe(art);
    window.addEventListener('blur', stop);
    window.addEventListener('scroll', stop, true);
    window.addEventListener('resize', stop);
    document.addEventListener('visibilitychange', visibility);
    const dwell = setTimeout(start, hoverDelay);
    stopHover = stop;

    function visibility() {
      if (document.hidden) stop();
    }

    function clearFilm() {
      clearTimeout(playbackTimer);
      clearInterval(tick);
      tick = undefined;
      const previous = film;
      film = frame = null;
      try { previous?.destroy(); } catch {}
      screen?.replaceChildren();
      stage?.classList.remove('is-playing');
    }

    function stop() {
      if (stopped) return;
      stopped = true;
      clearTimeout(dwell);
      clearTimeout(startupTimer);
      clearFilm();
      stage?.remove();
      indicator?.remove();
      if (posterTooltip && posterButton && !posterButton.title) posterButton.title = posterTooltip;
      observer.disconnect();
      visible.disconnect();
      window.removeEventListener('blur', stop);
      window.removeEventListener('scroll', stop, true);
      window.removeEventListener('resize', stop);
      document.removeEventListener('visibilitychange', visibility);
      if (stopHover === stop) stopHover = null;
    }

    async function start() {
      if (!active()) return stop();
      indicator = node('span', 'hover-trailer-indicator', 'Preparando prévia…');
      indicator.setAttribute('aria-hidden', 'true');
      art.append(indicator);
      startupTimer = setTimeout(stop, 8000);
      if (posterButton?.title) {
        posterTooltip = posterButton.title;
        posterButton.title = '';
      }
      const bounds = art.getBoundingClientRect();
      const width = Math.min(Math.max(bounds.width * 1.75, 360), 540, window.innerWidth - 28);
      const height = Math.max(200, Math.round(width * 9 / 16));
      const left = Math.max(10, Math.min(bounds.left + (bounds.width - width - 8) / 2, window.innerWidth - width - 18));
      const top = Math.max(10, Math.min(bounds.top + (bounds.height - height) / 2, window.innerHeight - height - 46));
      stage = node('span', 'hover-trailer');
      stage.setAttribute('aria-hidden', 'true');
      stage.style.left = left + 'px';
      stage.style.top = top + 'px';
      stage.style.setProperty('--preview-width', width + 'px');
      stage.style.setProperty('--preview-height', height + 'px');
      const panel = node('span', 'hover-trailer-panel');
      screen = node('span', 'hover-trailer-screen');
      const status = node('span', 'hover-trailer-label', 'Prévia sem som');
      progress = node('span', 'hover-trailer-progress');
      panel.append(screen, status, progress);
      stage.append(panel);
      document.body.append(stage);
      const api = youtubeApi().catch(() => null);
      try {
        const ids = await lookupHoverTrailers(movie);
        if (stopped || !active() || !ids.length) return stop();
        await load(api, ids.slice(0, 3), 0);
      } catch {
        stop();
      }
    }

    async function load(api, ids, index) {
      clearFilm();
      const id = ids[index];
      let segments = previewSegments.get(id);
      let startHint = segments?.[0][0] ?? 16;
      const currentFrame = frame = trailerFrame(movie, id, true, startHint);
      screen.append(frame);
      const current = () => !stopped && frame === currentFrame && active();
      let segment = 0;
      let playing = false;
      progress.style.setProperty('--preview-progress', '0%');
      const YT = await api;
      if (!current()) return;
      if (!YT?.Player) return stop();
      try {
        film = new YT.Player(currentFrame, { events: {
          onReady({ target }) {
            if (!current()) return;
            target.mute();
            target.playVideo();
          },
          onError({ data }) {
            if (!current()) return;
            if (!stage.classList.contains('is-playing') && [100, 101, 150].includes(data) && index + 1 < ids.length) load(api, ids, index + 1);
            else stop();
          },
          onAutoplayBlocked() {
            if (current()) stop();
          },
          onStateChange({ data, target }) {
            if (!current()) return;
            playing = data === 1;
            if (data === 0) {
              if (segments || !startHint) return stop();
              startHint = 0;
              target.loadVideoById({ videoId: id, startSeconds: 0 });
              return;
            }
            if (data !== 1 || tick) return;
            function update() {
              if (!current()) return stop();
              if (!playing) return;
              const position = target.getCurrentTime();
              if (!Number.isFinite(position)) return;
              if (!segments) {
                const duration = target.getDuration();
                if (!Number.isFinite(duration) || duration <= 0) return;
                segments = trailerSegments(duration, startHint);
                if (previewSegments.size >= 100) previewSegments.delete(previewSegments.keys().next().value);
                previewSegments.set(id, segments);
                if (segments[0][0] !== startHint) {
                  target.seekTo(segments[0][0], true);
                  return;
                }
              }
              const [start, end] = segments[segment];
              if (position < start - .35) return;
              if (position >= end) {
                segment++;
                if (segment === segments.length) stop();
                else target.seekTo(segments[segment][0], true);
              } else {
                if (!stage.classList.contains('is-playing')) {
                  clearTimeout(startupTimer);
                  playbackTimer = setTimeout(stop, 20000);
                  indicator?.remove();
                  stage.classList.add('is-playing');
                }
                const total = segments.reduce((length, [from, to]) => length + to - from, 0);
                const elapsed = (segment ? segments[0][1] - segments[0][0] : 0) + Math.max(0, position - start);
                progress.style.setProperty('--preview-progress', (100 * elapsed / total) + '%');
              }
            }
            tick = setInterval(update, 120);
            update();
          }
        } });
      } catch {
        stop();
      }
    }

    return stop;
  }

  window.CinevoTrailers = { render, bindPreview };
})();
