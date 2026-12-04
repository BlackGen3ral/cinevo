(function () {
  let apiPromise;
  let activePlayer;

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
    if (activePlayer?.open) return;

    const view = smartDialog('Trailer · ' + movie.title);
    const { dialog, body, status } = view;
    dialog.classList.add('trailer-dialog');
    const title = dialog.querySelector('h2');
    title.id = 'trailer-player-title';
    dialog.setAttribute('aria-labelledby', title.id);
    activePlayer = dialog;

    const stage = node('div', 'trailer-stage');
    const controls = node('div', 'trailer-tools');
    const choices = node('select');
    choices.setAttribute('aria-label', 'Escolher prévia do título');
    choices.hidden = ids.length < 2;
    ids.forEach((_, index) => {
      const option = node('option', '', 'Prévia ' + (index + 1) + ' de ' + ids.length);
      option.value = index;
      choices.append(option);
    });

    let player, frame, timer;
    let index = 0;
    const tried = new Set();
    const play = button('Reproduzir', 'primary', () => {
      if (player.getPlayerState() === 1) player.pauseVideo();
      else player.playVideo();
    });
    play.disabled = true;
    controls.append(play, choices, button('Recarregar vídeo', 'secondary', () => {
      tried.clear();
      load(index);
    }));
    status.classList.add('trailer-state');
    body.append(stage, controls);
    choices.onchange = () => {
      tried.clear();
      load(Number(choices.value));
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
    dialog.addEventListener('close', () => {
      document.removeEventListener('visibilitychange', pauseWhenHidden);
      clearVideo();
      if (activePlayer === dialog) activePlayer = null;
    }, { once: true });

    async function load(nextIndex, start = false) {
      clearVideo();
      index = nextIndex;
      tried.add(index);
      choices.value = String(index);
      play.textContent = 'Reproduzir';
      play.disabled = true;
      status.textContent = 'Carregando a prévia…';

      const currentFrame = node('iframe');
      frame = currentFrame;
      frame.id = 'cinevo-trailer-video';
      frame.title = 'Prévia de ' + movie.title;
      frame.allow = 'autoplay; encrypted-media; fullscreen; picture-in-picture';
      frame.allowFullscreen = true;
      frame.referrerPolicy = 'strict-origin-when-cross-origin';
      const url = new URL('https://www.youtube-nocookie.com/embed/' + ids[index]);
      url.search = new URLSearchParams({
        enablejsapi: '1', origin: location.origin, playsinline: '1', rel: '0', autoplay: '0'
      });
      frame.src = url.href;
      stage.append(frame);

      const current = () => dialog.open && frame === currentFrame;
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
            play.disabled = false;
            status.textContent = 'Prévia pronta para assistir.';
            if (start && !document.hidden) event.target.playVideo();
          },
          onError(event) {
            if (!current()) return;
            clearTimeout(timer);
            play.disabled = true;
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
            play.textContent = event.data === 1 ? 'Pausar' : 'Reproduzir';
            if (event.data === 1) status.textContent = 'Reproduzindo no Cinevo';
            if (event.data === 2) status.textContent = 'Prévia pausada';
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
    const ids = [...new Set([video, ...(Array.isArray(alternatives) ? alternatives : [])]
      .filter(id => typeof id === 'string' && /^[A-Za-z0-9_-]{11}$/.test(id)))].slice(0, 6);

    actions.querySelector('[data-trailer-action]')?.remove();
    section.replaceChildren();

    const control = button(ids.length ? 'Assistir trailer' : 'Buscar trailer', 'secondary', async () => {
      if (ids.length) {
        openPlayer(movie, ids);
        return;
      }

      control.disabled = true;
      const status = section.querySelector('.trailer-state');
      status.textContent = 'Buscando uma prévia…';
      try {
        await window.refreshMovieTrailer(movie, section, actions);
        if (section.isConnected) actions.querySelector('[data-trailer-action]')?.focus({ preventScroll: true });
      } catch (error) {
        status.textContent = error.message;
      } finally {
        control.disabled = false;
      }
    });
    control.dataset.trailerAction = 'true';
    actions.append(control);

    if (!ids.length) {
      const status = node('p', 'trailer-state', movie.tmdbConfigured === false
        ? 'Conecte o TMDB em Configurações ou vincule uma prévia em Editar detalhes.'
        : 'Nenhuma prévia encontrada. Você pode buscar novamente ou conferir a identificação do título.');
      status.setAttribute('role', 'status');
      section.append(node('h3', '', 'Trailer'), status);
    }
  }

  window.CinevoTrailers = { render };
})();
