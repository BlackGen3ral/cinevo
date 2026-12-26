const $ = selector => document.querySelector(selector);
const key = location.hash.slice(1) || sessionStorage.getItem('cinevo-local');
if (location.hash && key) {
  sessionStorage.setItem('cinevo-local', key);
  history.replaceState(null, '', '/');
}
const headers = { Authorization: 'Bearer ' + key };
const state = { section: 'library', search: '', site: '', type: '', page: 1, movies: [], revision: null, busy: false };
const sectionNames = { library: 'Minha biblioteca', imports: 'Filmes importados', favorites: 'Favoritos', downloads: 'Downloads', history:'Meu perfil' };
const images = new Map();
const queuedCovers = new Set();
let activeCoverLoads = 0;
const imageObserver = new IntersectionObserver(entries => {
  for (const { target, isIntersecting } of entries) {
    if (isIntersecting) queuedCovers.add(target);
    else queuedCovers.delete(target);
  }
  runCoverQueue();
}, { rootMargin: '100px' });

function runCoverQueue() {
  if (activeCoverLoads >= 6 || !queuedCovers.size) return;
  const ranked = [...queuedCovers].map(target => {
    const rect = target.getBoundingClientRect();
    const visible = rect.top < innerHeight && rect.bottom > 0 && rect.left < innerWidth && rect.right > 0;
    return {target, priority:(visible ? 0 : 100000) + Math.abs(rect.y + rect.height/2 - innerHeight/2)};
  }).sort((a,b)=>a.priority-b.priority);
  for (const {target} of ranked) {
    if (activeCoverLoads >= 6) break;
    queuedCovers.delete(target);
    imageObserver.unobserve(target);
    if (!target.isConnected || target.src) continue;
    activeCoverLoads++;
    loadImage(target).finally(() => {
      activeCoverLoads--;
      runCoverQueue();
    });
  }
}

function node(tag, className, text) {
  const element = document.createElement(tag);
  if (className) element.className = className;
  if (text) element.textContent = text;
  return element;
}

function surfaceHeading(title, iconName) {
  const heading = node('div', 'surface-heading');
  const emblem = node('span', 'surface-emblem');
  emblem.dataset.icon = iconName;
  emblem.setAttribute('aria-hidden', 'true');
  const copy = node('div', 'surface-title-copy');
  copy.append(title);
  heading.append(emblem, copy);
  return heading;
}

function button(text, style, run) {
  const element = node('button', style ? 'button ' + style : '', text);
  element.type = 'button';
  element.onclick = run;
  return element;
}

function command(text, style, name, id) {
  return button(text, style, event => send(name, id, event.currentTarget));
}

async function request(path, options = {}) {
  let response;
  try { response = await fetch(path, { ...options, headers: { ...headers, ...options.headers } }); }
  catch (error) {
    if (error.name === 'AbortError') throw error;
    throw new Error('A conexão com o Cinevo foi interrompida. Confira se o aplicativo continua aberto.');
  }
  if (!response.ok) {
    const info = await response.json().catch(() => ({}));
    const message = response.status === 401 || response.status === 403
      ? 'A sessão da interface expirou. Feche esta janela e abra a interface pelo Cinevo.'
      : response.status === 429 ? 'Muitas consultas em sequência. Aguarde um pouco e tente novamente.'
      : response.status >= 500 ? 'O serviço não conseguiu concluir a operação. Tente novamente em alguns minutos.'
      : 'A operação não foi concluída (HTTP ' + response.status + '). Confira os dados e tente novamente.';
    throw new Error(typeof info.error === 'string' ? info.error : message);
  }
  return response;
}

async function send(name, id, trigger) {
  if (name === 'settings' || name === 'tmdb-settings') return openSettings(name === 'tmdb-settings' ? 'tmdb' : 'general');
  if (name === 'details') return openMovieEditor(id, trigger);
  const promotion = name === 'add-to-library' ? captureLibraryAddition(id, trigger) : null;
  if (trigger) trigger.disabled = true;
  try {
    if (name === 'play') {
      await transferAction('play', id);
      return;
    }
    await request('/api/action', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ name, id })
    });
    if (['favorite', 'watched', 'add-to-library'].includes(name)) {
      if (promotion) {
        if ($('#details').open) $('#details').close();
        showLibraryAddition(promotion);
      }
      await refresh(false, true);
    }
  } catch (error) {
    $('#status').textContent = error.message;
  } finally {
    if (trigger && trigger.isConnected) trigger.disabled = false;
  }
}

let libraryNoticeTimer;
function captureLibraryAddition(id, trigger) {
  const detail = $('#details').open && detailId === id;
  const card = trigger?.closest('.card') || document.querySelector('[data-movie="' + CSS.escape(id || '') + '"]');
  const artwork = detail ? $('.detail-artwork') : card?.querySelector('.poster');
  const image = artwork?.querySelector('img');
  return {
    title: (detail ? $('#detail-title')?.textContent : card?.querySelector('.poster-button')?.dataset.title) || '',
    rect: artwork?.getBoundingClientRect(),
    image: image?.complete && image.naturalWidth > 0 ? image.cloneNode(false) : null
  };
}

function showLibraryAddition({ title, rect, image }) {
  const notice = $('#library-add-notice');
  notice.replaceChildren();
  const copy = node('span', 'library-add-copy');
  copy.append(node('strong', '', 'Adicionado à biblioteca'));
  if (title) copy.append(node('small', '', title));
  const icon = node('span', 'surface-emblem');
  icon.dataset.icon = 'library';
  icon.setAttribute('aria-hidden', 'true');
  notice.append(icon, copy);
  clearTimeout(libraryNoticeTimer);
  notice.classList.add('visible');
  libraryNoticeTimer = setTimeout(() => {
    notice.classList.remove('visible');
    notice.replaceChildren();
  }, 3400);

  if (matchMedia('(prefers-reduced-motion: reduce)').matches) return;
  const target = $('.sidebar nav [data-section="library"]');
  if (!target) return;
  const end = target.getBoundingClientRect();
  if (!rect?.width || !end.width || end.bottom < 0 || end.top > innerHeight ||
      rect.bottom < 0 || rect.top > innerHeight) return;
  $('.library-add-flight')?.remove();
  const flying = node('span', 'library-add-flight');
  flying.setAttribute('aria-hidden', 'true');
  if (image) { image.alt = ''; flying.append(image); }
  else flying.dataset.icon = 'library';
  const x = rect.left + rect.width / 2;
  const y = rect.top + rect.height / 2;
  const dx = end.left + end.width / 2 - x;
  const dy = end.top + end.height / 2 - y;
  flying.style.left = x + 'px';
  flying.style.top = y + 'px';
  document.body.append(flying);
  const motion = flying.animate([
    { transform: 'translate(-50%, -50%) scale(.84)', opacity: .75 },
    { transform: 'translate(-50%, -50%) translate(' + dx * .28 + 'px,' + (dy * .2 - 24) + 'px) scale(1)', opacity: 1, offset: .27 },
    { transform: 'translate(-50%, -50%) translate(' + dx + 'px,' + dy + 'px) scale(.2)', opacity: 0 }
  ], { duration: 620, easing: 'cubic-bezier(.25,.65,.26,1)' });
  motion.finished.then(() => flying.remove(), () => flying.remove());
  target.animate([{ boxShadow: '0 0 0 0 transparent' },
    { boxShadow: '0 0 0 3px var(--accent)', offset: .3 },
    { boxShadow: '0 0 0 7px transparent' }], { duration: 460, delay: 480, easing: 'ease-out' });
}

function poster(movie, className) {
  const lookup = state.section === 'library' || !!movie.canFindCover;
  if (!movie.hasCover && !lookup) return null;
  const image = node('img', className);
  image.alt = '';
  image.decoding = 'async';
  image.dataset.cover = coverRequest(movie, lookup);
  return image;
}

function coverRequest(movie, lookup) {
  return movie.id + '?v=' + movie.coverVersion + (lookup ? '&lookup=true' : '');
}

async function loadImage(image) {
  const identity = image.dataset.cover;
  try {
    if (!images.has(identity)) {
      const pending = request('/api/cover/' + identity).then(response => response.blob());
      images.set(identity, pending);
      if (images.size > 90) images.delete(images.keys().next().value);
    }
    const data = await images.get(identity);
    if (!image.isConnected || image.src) return;
    const url = URL.createObjectURL(data);
    image.onload = image.onerror = () => URL.revokeObjectURL(url);
    image.src = url;
  } catch {
    images.delete(identity);
    if (image.isConnected && !image.dataset.coverRetried) {
      image.dataset.coverRetried = 'true';
      setTimeout(() => { if (image.isConnected) imageObserver.observe(image); }, 3500);
    } else image.remove();
  }
}

function playActions(movie) {
  const actions = node('div', 'actions');
  if (movie.isOnline && !movie.canPlay) {
    actions.append(node('p', 'playback-availability', movie.hasDownloadOptions
      ? 'Para assistir no Cinevo, baixe o vídeo pelas opções do título.'
      : 'Este título ainda não tem um vídeo disponível para reprodução.'));
    return actions;
  }
  const play = command(movie.playLabel.replace(/^[↗▶]\s*/, ''), 'primary', 'play', movie.id);
  play.dataset.icon = 'play';
  actions.append(play);
  return actions;
}

let backdropRequest;
async function showHeroBackdrop(movie, target) {
  const controller = backdropRequest = new AbortController();
  let url;
  try {
    const response = await request('/api/backdrop/' + movie.id, { signal: controller.signal });
    const art = node('img', 'hero-panorama');
    art.alt = '';
    url = URL.createObjectURL(await response.blob());
    art.src = url;
    await art.decode();
    if (controller.signal.aborted) return;
    target.prepend(art);
    target.classList.add('has-panorama');
    colorHero(art);
  } catch { /* The poster remains available offline. */ }
  finally { if (url) URL.revokeObjectURL(url); }
}

function renderHero(movie, home) {
  const target = $('#hero');
  backdropRequest?.abort();
  target.hidden = !home;
  if (!home) return;
  document.documentElement.style.removeProperty('--scene');
  target.classList.remove('has-panorama');
  target.classList.toggle('hero-empty', !movie?.hasCover);
  target.dataset.art = 'poster';
  const shade = node('div', 'hero-shade');
  const content = node('div', 'hero-content');
  const footer = node('div', 'hero-footer');
  const previousArt = window.CinevoStage?.keepArt(target, movie?.id);
  target.replaceChildren(shade, content, footer);
  if (movie) {
    if (movie.hasBackdrop) showHeroBackdrop(movie, target);
    const art = poster(movie, 'hero-art');
    if (art) {
      target.prepend(art);
      art.addEventListener('load', () => {
        if (art.isConnected && !target.classList.contains('has-panorama')) colorHero(art);
        if (art.isConnected) target.dataset.art = art.naturalWidth > art.naturalHeight * 1.25 ? 'wide' : 'poster';
      }, { once: true });
      loadImage(art);
    }
    window.CinevoStage?.dissolve(target, previousArt, movie.hasBackdrop);
    content.append(node('p', 'eyebrow', movie.progress > 0 && !movie.watched ? 'Continue assistindo' : 'Em destaque'),
      node('h1', movie.title.length > 26 ? 'long' : '', movie.title));
    const duration = Math.round(movie.durationMilliseconds / 60000);
    const runtime = duration >= 60 ? Math.floor(duration / 60) + ' h ' + (duration % 60 ? duration % 60 + ' min' : '')
      : duration ? duration + ' min' : '';
    const metadata = [movie.year, mediaLabel(movie), runtime, movie.genre, movie.resolution,
      movie.hasLocalFile ? 'No PC' : movie.site].filter(Boolean);
    if (metadata.length) {
      const tags = node('div', 'metadata');
      tags.append(...metadata.map(value => node('span', '', value)));
      content.append(tags);
    }
    if (movie.description) content.append(node('p', 'description', movie.description));
    if (movie.progress > 0 && !movie.watched && movie.resumeMilliseconds >= 1000) {
      const progress = node('div', 'hero-position');
      const track = node('progress');
      track.max = 100;
      track.value = movie.progress;
      track.setAttribute('aria-label', 'Progresso assistido');
      progress.append(track, node('span', '', resumeTime(movie)));
      content.append(progress);
    }
    const actions = playActions(movie);
    const details = button('Mais informações', 'secondary', () => showDetails(movie));
    details.dataset.icon = 'info';
    actions.append(details);
    content.append(actions);
    if (heroTotal > 1) {
      const controls = node('div', 'hero-controls');
      const previous = button('', 'secondary', () => stepHero(-1));
      const next = button('', 'secondary', () => stepHero(1));
      previous.dataset.icon = 'previous';
      next.dataset.icon = 'next';
      previous.setAttribute('aria-label', 'Destaque anterior');
      next.setAttribute('aria-label', 'Próximo destaque');
      const pause = button('', 'secondary', () => {
        heroPaused = !heroPaused;
        updatePause();
      });
      function updatePause() {
        const label = heroPaused ? 'Retomar destaques' : 'Pausar destaques';
        pause.title = label;
        pause.setAttribute('aria-label', label);
        pause.dataset.icon = heroPaused ? 'play' : 'pause';
      }
      updatePause();
      controls.append(previous, node('span', '', (heroIndex + 1) + ' / ' + heroTotal), next, pause);
      footer.append(controls);
    }
  } else {
    content.append(node('h1', '', 'Monte sua biblioteca'),
      node('p', 'description', 'Adicione uma pasta de filmes do seu PC ou importe um catálogo online.'));
    const actions = node('div', 'actions');
    actions.append(command('Adicionar pasta', 'primary', 'add-folder'),
      button('Importar endereço', 'secondary', () => { changeSection('imports'); openImport(); }));
    content.append(actions);
  }
}

const coverMenu = node('div', 'cover-menu');
coverMenu.setAttribute('popover', 'auto');
coverMenu.setAttribute('role', 'group');
coverMenu.setAttribute('aria-label', 'Opções da capa');
document.body.append(coverMenu);

function openCoverMenu(event, movie, posterButton, recentDownload) {
  event.preventDefault();
  if (coverMenu.matches(':popover-open')) coverMenu.hidePopover();
  coverMenu.replaceChildren(node('strong', 'cover-menu-title', movie.title));
  const addAction = (label, icon, action) => {
    const control = button(label, 'secondary', () => {
      coverMenu.hidePopover();
      posterButton.focus({preventScroll:true});
      action();
    });
    control.dataset.icon = icon;
    coverMenu.append(control);
  };
  if (movie.importedOnly) addAction('Adicionar à biblioteca', 'add', () => send('add-to-library', movie.id, posterButton));
  addAction(movie.inWatchlist ? 'Remover de Quero assistir' : 'Quero assistir', 'list', () => toggleWatchlist(movie));
  addAction(movie.favorite ? 'Remover dos favoritos' : 'Favoritar', 'favorite', () => send('favorite', movie.id));
  addAction(movie.watched ? 'Marcar como não assistido' : 'Marcar como assistido', 'info', () => send('watched', movie.id));
  addAction('Editar detalhes e capa', 'info', () => send('details', movie.id));
  addAction('Mais informações', 'info', () => showDetails(movie, true));
  if (movie.hasLocalFile) addAction('Abrir pasta do vídeo', 'folder', () => send('open-video-folder', movie.id));
  if (!movie.importedOnly) addAction('Remover da biblioteca', 'close', () => confirmLibraryRemoval(movie));
  if (recentDownload && movie.hasLocalFile) {
    addAction('Mover para outra pasta', 'library', () => manageDownloadedFile(movie, true));
    addAction('Enviar à Lixeira', 'close', () => manageDownloadedFile(movie, false));
  }
  coverMenu.showPopover();
  const rect = posterButton.getBoundingClientRect();
  const x = event.clientX || rect.left + 12;
  const y = event.clientY || rect.top + 12;
  coverMenu.style.left = Math.max(8, Math.min(x, innerWidth - coverMenu.offsetWidth - 8)) + 'px';
  coverMenu.style.top = Math.max(8, Math.min(y, innerHeight - coverMenu.offsetHeight - 8)) + 'px';
  coverMenu.querySelector('button')?.focus({preventScroll:true});
  coverMenu.onkeydown = key => {
    if (key.key !== 'Escape') return;
    key.preventDefault();
    coverMenu.hidePopover();
    posterButton.focus({preventScroll:true});
  };
}

function manageDownloadedFile(movie, move) {
  const shared = 'Se o vídeo estiver na fila do Cinevo, a transferência concluída será retirada da fila.';
  const description = move ? movie.title + ' vai para a pasta que você escolher. ' :
    'O arquivo de ' + movie.title + ' vai para a Lixeira do Windows. ';
  confirmRemoval(move ? 'Mover vídeo?' : 'Enviar vídeo à Lixeira?', description + shared, async () => {
    const result = await transferAction(move ? 'move-downloaded-file' : 'recycle-downloaded-file', movie.id);
    if (!result?.changed) return;
    await refresh(false, true);
    $('#status').textContent = move ? 'Vídeo movido. A biblioteca já usa a nova pasta.' : 'Vídeo enviado à Lixeira.';
  }, move ? 'Escolher pasta' : 'Enviar à Lixeira');
}

function resumeTime(movie) {
  const duration = movie.durationMilliseconds || 0;
  const position = movie.resumeMilliseconds || 0;
  const remaining = duration > position;
  const milliseconds = remaining ? duration - position : position;
  if (milliseconds < 60000) return remaining ? 'Menos de 1 min restante' : 'Você parou em ' + Math.floor(milliseconds / 1000) + ' s';
  const minutes = remaining ? Math.ceil(milliseconds / 60000) : Math.floor(milliseconds / 60000);
  const hours = Math.floor(minutes / 60);
  const format = [hours ? hours + ' h' : '', minutes % 60 ? minutes % 60 + ' min' : ''].filter(Boolean).join(' ');
  if (!remaining) return 'Você parou em ' + format;
  return format + (minutes <= 1 ? ' restante' : ' restantes');
}

const resumeEpisodeNames = new Map();
function resumeOverlay(movie, control, title) {
  const overlay = node('span', 'resume-overlay');
  const metadata = movie.mediaType === 'series' ? mediaLabel(movie) : '';
  const episode = node('span', 'resume-episode', movie.episodeName);
  episode.hidden = !movie.episodeName;
  const time = resumeTime(movie);
  const play = node('span', 'resume-play');
  play.dataset.icon = movie.canPlay ? 'play' : 'info';
  play.setAttribute('aria-hidden', 'true');
  function label() {
    control.setAttribute('aria-label', [movie.canPlay ? 'Continuar ' + title : 'Ver detalhes de ' + title,
      metadata, episode.textContent, time].filter(Boolean).join(', '));
  }
  if (metadata) overlay.append(node('span', 'resume-location', metadata));
  overlay.append(episode, node('span', 'resume-time', time), play);
  label();
  if (!movie.episodeName && movie.mediaType === 'series' && movie.season != null && movie.episode != null && movie.tmdbConfigured) {
    const key = movie.id + '|' + movie.season + '|' + movie.episode + '|' + movie.tmdbRevision;
    if (!resumeEpisodeNames.has(key)) {
      if (resumeEpisodeNames.size >= 72) resumeEpisodeNames.clear();
      resumeEpisodeNames.set(key, transferAction('resume-episode-name', movie.id).catch(() => null));
    }
    resumeEpisodeNames.get(key).then(result => {
      if (!result?.name || !episode.isConnected) return;
      episode.textContent = result.name;
      episode.hidden = false;
      label();
    });
  }
  return overlay;
}

function movieCard(movie, resume = false, recentDownload = false) {
  const hasProgress = !movie.watched && movie.resumeMilliseconds >= 1000;
  resume = resume && hasProgress;
  const imported = state.section === 'imports';
  const card = node('article', resume ? 'card resume-card' : imported ? 'card import-card' : 'card');
  card.dataset.movie = movie.id;
  card.dataset.imported = String(!!movie.importedOnly);
  const open = node('button', 'poster-button');
  open.type = 'button';
  open.title = movie.title;
  open.dataset.title = movie.title;
  open.onclick = resume && movie.canPlay ? () => send('play', movie.id, open) :
    () => openFromShelf(movie,open);
  open.oncontextmenu = event => openCoverMenu(event, movie, open, recentDownload);
  const art = node('span', 'poster', movie.title[0]?.toUpperCase() || 'C');
  const image = poster(movie);
  if (image) { art.append(image); imageObserver.observe(image); }
  const displayTitle = movie.mediaType === 'series' && !imported ? movie.seriesTitle || movie.title : movie.title;
  if (resume) art.append(resumeOverlay(movie, open, displayTitle));
  else {
    const detail = node('span', 'poster-action');
    detail.dataset.icon = 'info';
    detail.setAttribute('aria-hidden', 'true');
    art.append(detail);
    const info = selectionInfo(movie, imported);
    if (info) art.append(info);
  }
  if (hasProgress && movie.progress > 0) {
    const progress = node('progress');
    progress.max = 100;
    progress.value = movie.progress;
    progress.setAttribute('aria-label', 'Progresso assistido');
    art.append(progress);
  }
  const text = node('div', 'card-text');
  text.append(node('strong', '', displayTitle));
  const meta = (resume ? [movie.year] : [movie.year, mediaLabel(movie), imported ? (movie.importedOnly ? '' : 'Na biblioteca') : movie.genre])
    .filter(Boolean).join(' · ');
  if (meta) text.append(node('small', '', meta));
  open.append(art, text);
  card.append(open);
  if (!resume) window.CinevoTrailers?.bindPreview(art, movie);
  if (!resume && state.section === 'library' && movie.mediaType !== 'series' && movie.canPlay) {
    const play = command(movie.resumeMilliseconds > 1000 && !movie.watched ? 'Continuar' : 'Assistir',
      'secondary', 'play', movie.id);
    play.dataset.icon = 'play';
    play.setAttribute('aria-label', 'Assistir ' + movie.title);
    card.append(play);
  }
  return card;
}

function mediaLabel(movie) {
  if (movie.mediaType !== 'series') return '';
  return [movie.season == null ? '' : 'Temporada ' + movie.season,
    movie.episode == null ? '' : 'Episódio ' + movie.episode].filter(Boolean).join(' · ') || 'Série';
}

function importFilters() {
  const bar = node('div', 'import-filters');
  const active = node('div', 'import-active');
  active.setAttribute('role', 'group');
  active.setAttribute('aria-label', 'Filtros ativos');
  active.hidden = true;
  for (const [field, label] of [['site', 'Site'], ['type', 'Categoria']]) {
    const group = node('label', '', label);
    const select = node('select');
    select.id = 'import-' + field;
    const clear = button('', 'import-filter-chip', () => {
      select.value = '';
      select.focus({ preventScroll: true });
      select.onchange();
    });
    clear.id = 'import-clear-' + field;
    clear.hidden = true;
    const value = node('span');
    const mark = node('span', 'import-filter-remove', '×');
    mark.setAttribute('aria-hidden', 'true');
    clear.append(value, mark);
    select.onchange = () => {
      state[field] = select.value;
      updateImportChips();
      window.scrollTo({ top: 0, behavior: 'instant' });
      refresh();
    };
    group.append(select);
    bar.append(group);
    active.append(clear);
  }
  const size = node('label', 'import-size', 'Tamanho das capas');
  const range = node('input');
  range.type = 'range';
  range.id = 'import-cover-size';
  range.min = 124;
  range.max = 280;
  range.step = 2;
  range.value = 204;
  range.setAttribute('aria-label', 'Tamanho das capas importadas');
  range.oninput = () => window.saveImportCoverWidth(range.value);
  const value = node('output', '', '100%');
  value.id = 'import-cover-label';
  value.setAttribute('for', range.id);
  size.append(range, value);
  bar.append(size, active);
  return bar;
}

function updateImportChips() {
  for (const [field, label] of [['site', 'Site'], ['type', 'Categoria']]) {
    const chip = $('#import-clear-' + field);
    const select = $('#import-' + field);
    const value = field === 'site' ? state.site : select.selectedOptions[0]?.textContent || '';
    chip.hidden = !state[field];
    chip.firstElementChild.textContent = value;
    chip.setAttribute('aria-label', 'Limpar filtro de ' + label.toLowerCase() + ': ' + value);
  }
  $('#import-tools .import-active').hidden = !state.site && !state.type;
}

const importTools = $('#import-tools');
importTools.append(importFilters());
const topbar = $('.topbar');
new ResizeObserver(() => {
  if (state.section !== 'imports') return;
  document.documentElement.style.setProperty('--import-scroll-top', Math.ceil(topbar.getBoundingClientRect().height + Math.max(0, parseFloat(getComputedStyle(topbar).top) || 0) + 8) + 'px');
}).observe(topbar);

function updateImportFilters(sites) {
  const site = $('#import-site');
  const type = $('#import-type');
  const options = (select, values, selected) => {
    const signature = JSON.stringify(values);
    if (select.dataset.options !== signature) {
      select.replaceChildren(...values.map(([value, label]) => {
        const item = node('option', '', label);
        item.value = value;
        return item;
      }));
      select.dataset.options = signature;
    }
    select.value = selected;
  };
  options(site, [['', 'Todos os sites'], ...sites.map(item => [item.name, item.name + ' (' + item.count.toLocaleString('pt-BR') + ')'])], state.site);
  options(type, [['', 'Filmes e séries'], ['movie', 'Só filmes'], ['series', 'Só séries']], state.type);
  updateImportChips();
}

function updateShelfControls(cards) {
  const controls = cards.previousElementSibling?.querySelector('.shelf-controls');
  if (controls) controls.hidden = cards.scrollWidth <= cards.clientWidth + 1;
}

const shelfSize = new ResizeObserver(entries => entries.forEach(({ target }) => updateShelfControls(target)));

function shelf(title, rail = false) {
  const section = node('section', 'shelf');
  const cards = node('div', rail ? 'rail' : 'grid');
  const header = node('div', 'shelf-heading');
  if (title) header.append(node('h2', '', title));
  if (rail) {
    const controls = node('div', 'shelf-controls');
    controls.hidden = true;
    for (const [direction, label] of [[-1, 'Voltar na fileira'], [1, 'Avançar na fileira']]) {
      const arrow = button('', '', () => cards.scrollBy({
        left: direction * cards.clientWidth * .85,
        behavior: matchMedia('(prefers-reduced-motion: reduce)').matches ? 'instant' : 'smooth'
      }));
      arrow.dataset.icon = direction < 0 ? 'previous' : 'next';
      arrow.setAttribute('aria-label', label);
      controls.append(arrow);
    }
    header.append(controls);
    shelfSize.observe(cards);
  }
  if (header.childElementCount) section.append(header);
  section.append(cards);
  return section;
}

// Reuse the nodes already on screen, including decoded images and scroll positions.
const shelves = new Map();
let heroKey, headingKey, detailKey;
let heroIndex = 0, heroTotal = 0, heroSlide, heroLoading = false;
let heroPaused = matchMedia('(prefers-reduced-motion: reduce)').matches;
async function stepHero(direction) {
  if (heroLoading || heroTotal < 2 || $('#hero').hidden) return;
  heroLoading = true;
  const index = (heroIndex + direction + heroTotal) % heroTotal;
  try {
    const movie = await transferAction('hero-slide', null, String(index));
    if (movie && !$('#hero').hidden) {
      heroSlide = movie;
      heroIndex = index;
      // Keep the current picture visible while loading the next one.
      if (movie.hasCover) {
        const cover = coverRequest(movie, movie.canFindCover);
        if (!images.has(cover)) images.set(cover, request('/api/cover/' + cover).then(r => r.blob()));
        await images.get(cover).catch(() => images.delete(cover));
        if (images.size > 90) images.delete(images.keys().next().value);
      }
      if (!$('#hero').hidden) {
        renderHero(movie, true);
        heroKey = JSON.stringify([true, movie, heroTotal]);
      }
    }
  } catch { /* Preserve the current highlight if the local service is busy. */ }
  finally { heroLoading = false; }
}
setInterval(() => {
  const hero = $('#hero');
  if (!heroPaused && !document.hidden && document.hasFocus() && !document.querySelector('dialog[open]') &&
      !hero.matches(':hover, :focus-within') && hero.getBoundingClientRect().bottom > 120) stepHero(1);
}, 7200);
function renderShelf(id, title, movies, rail, index) {
  let section = shelves.get(id);
  if (!section) {
    section = shelf(title, rail);
    if (id === 'returning') section.classList.add('continue-shelf');
    shelves.set(id, section);
  }
  const rows = $('#rows');
  if (rows.children[index] !== section) rows.insertBefore(section, rows.children[index] || null);
  const cards = section.lastElementChild;
  reconcileMovieCards(cards, movies, id === 'returning', id === 'recent-downloads');
  if (rail) requestAnimationFrame(() => updateShelfControls(cards));
}

function reconcileMovieCards(cards, movies, resume = false, recentDownload = false) {
  const previous = new Map(Array.from(cards.children, card => [card.dataset.movie, card]));
  movies.forEach((movie, position) => {
    const key = JSON.stringify(movie);
    const old = previous.get(movie.id);
    let card = old;
    if (old?.dataset.signature !== key) {
      card = movieCard(movie, resume, recentDownload);
      card.dataset.signature = key;
      const oldImage = old?.querySelector('img');
      const newImage = card.querySelector('img');
      if (oldImage?.src && oldImage.dataset.cover === newImage?.dataset.cover) {
        imageObserver.unobserve(newImage);
        newImage.replaceWith(oldImage);
      if (oldImage.naturalWidth) colorHero(oldImage);
      }
      if (oldImage) imageObserver.unobserve(oldImage);
      const focused = old?.contains(document.activeElement);
      old?.replaceWith(card);
      if (focused) card.querySelector('.poster-button')?.focus({ preventScroll: true });
    }
    if (cards.children[position] !== card) cards.insertBefore(card, cards.children[position] || null);
    previous.delete(movie.id);
  });
  for (const old of previous.values()) {
    const image = old.querySelector('img');
    if (image) imageObserver.unobserve(image);
    old.remove();
  }
}

function render(data) {
  const filtered = Object.keys(smartFilters).length > 0;
  const home = !filtered && state.section === 'library' && !state.search && !state.type && state.site !== 'imported';
  document.documentElement.dataset.currentSection=state.section;
  window.updateLibraryHome?.(data);
  updateBatchContext(data,filtered);
  if (heroTotal !== data.total || !home) { heroIndex = 0; heroSlide = null; }
  heroTotal = data.total;
  if (heroIndex === 0) heroSlide = null;
  const spotlight = heroSlide ? state.movies.find(movie => movie.id === heroSlide.id) || heroSlide : data.spotlight;
  const nextHero = JSON.stringify([home, spotlight, heroTotal]);
  if (nextHero !== heroKey || (home && $('#hero').hidden)) {
    const oldImage = $('#hero .hero-art');
    if (oldImage) imageObserver.unobserve(oldImage);
    renderHero(spotlight, home);
    const newImage = $('#hero .hero-art');
    if (home && oldImage?.src && oldImage.dataset.cover === newImage?.dataset.cover) {
      imageObserver.unobserve(newImage);
      newImage.replaceWith(oldImage);
      if (oldImage.naturalWidth) colorHero(oldImage);
      $('#hero').dataset.art = oldImage.naturalWidth > oldImage.naturalHeight * 1.25 ? 'wide' : 'poster';
    }
    heroKey = nextHero;
  }
  const heading = $('#page-head');
  heading.hidden = state.section === 'library';
  if (!heading.hidden && headingKey !== state.section) {
    headingKey = state.section;
    heading.replaceChildren();
    const info = node('div');
    info.append(node('h1', '', sectionNames[state.section]));
    const count = node('p', 'page-count');
    count.id = 'results-count';
    info.append(count);
    if (state.section === 'imports') {
      const actions = node('div', 'actions');
      const add = button('Importar endereço', 'accent', openImport);
      const reimport = button('Buscar novamente', 'secondary', openImport);
      add.dataset.icon = 'add';
      reimport.dataset.icon = 'refresh';
      actions.append(add, reimport, command('Sincronizar portal', 'secondary', 'sync'));
      heading.append(info, actions);
    } else {
      heading.append(info);
    }
  }
  if (!home && $('#results-count')) {
    const count = data.resultCount ?? data.movies.length;
    $('#results-count').textContent = count.toLocaleString('pt-BR') + (count === 1 ? ' título' : ' títulos');
  }
  if (state.section === 'imports') updateImportFilters(data.sites || []);
  const rows = $('#rows');
  const visibleShelves = new Set();
  function showShelf(id, title, movies, rail = false) {
    renderShelf(id, title, movies, rail, visibleShelves.size);
    visibleShelves.add(id);
  }
  $('#profile-home').hidden=true;$('#profile-home').textContent=home?'Sua sessão, '+(data.viewerName||'Principal')+'.':'';
  if (home) renderPersonalRows(data, showShelf);
  if (state.movies.length) {
    if (state.section === 'imports') {
      const bySite = Map.groupBy(state.movies, movie => movie.site || 'Origem desconhecida');
      for (const [site, movies] of bySite) {
        const films = movies.filter(movie => movie.mediaType !== 'series');
        if (films.length) showShelf('films-' + site, site + ' · Filmes', films);
        const series = Map.groupBy(movies.filter(movie => movie.mediaType === 'series'), movie => movie.seriesTitle);
        for (const [title, entries] of series)
          showShelf(JSON.stringify([site, title]), site + ' · Série · ' + title, entries, true);
      }
    } else if (state.section === 'library') {
      const films = state.movies.filter(movie => movie.mediaType !== 'series');
      const series = state.movies.filter(movie => movie.mediaType === 'series');
      if (films.length) showShelf('library-films', 'Filmes', films);
      if (series.length) showShelf('library-series', 'Séries', series);
    } else {
      showShelf(state.section + (home ? '-home' : '-grid'), home ? 'Sua coleção' : '', state.movies);
    }
    rows.querySelector('.empty')?.remove();
  } else if (!home || state.search) {
    const text = state.search || state.site || state.type ? 'Nenhum título corresponde aos filtros.' :
      state.section === 'imports' ? 'Cole o endereço de um filme ou catálogo para começar.' : 'Você ainda não marcou nenhum filme como favorito.';
    let empty = rows.querySelector('.empty');
    if (!empty) { empty = node('p', 'empty'); rows.append(empty); }
    empty.textContent = text;
  } else {
    rows.querySelector('.empty')?.remove();
  }
  for (const [id, section] of shelves) {
    if (visibleShelves.has(id)) continue;
    const rail = section.querySelector('.rail');
    if (rail) shelfSize.unobserve(rail);
    for (const image of section.querySelectorAll('img')) imageObserver.unobserve(image);
    section.remove();
    shelves.delete(id);
  }
  if (batchOwner) highlightSelection();
  $('#more').hidden = !data.more;
  $('#imports-count').hidden = !data.imported;
  $('#imports-count').textContent = data.imported.toLocaleString('pt-BR');
  $('#version').textContent = 'Cinevo ' + data.version + ' · Beta';
  $('#clear-library').disabled = !data.total && !data.folderCount;
}

const movieDetails = new Map();
function movieDetailKey(movie){return JSON.stringify([movie.id,movie.title,movie.year,movie.description,movie.customTrailer,movie.tmdbRevision,movie.tmdbLink,movie.tmdbConfigured]);}
function showDetails(movie, episode = false) {
  if(movie.mediaType==='series'&&!episode)return openSeriesHub(movie);
  const signature = JSON.stringify(movie);
  if ($('#details').open && detailKey === signature) return;
  const dialog = $('#details');
  dialog.dataset.episode = String(episode);
  const isSameMovie = dialog.open && detailId === movie.id;
  detailKey = signature;
  detailId = movie.id;
  const panel = $('#detail-content');
  const title = node('h2', '', movie.title);
  title.id = 'detail-title';
  const introduction = node('div', 'detail-intro');
  introduction.append(surfaceHeading(title, 'catalog'));
  const tags = [mediaLabel(movie), movie.year, movie.genre, movie.watched ? 'Assistido' : '', movie.rating ? '★ ' + movie.rating + '/5' : ''].filter(Boolean);
  if (tags.length) {
    const metadata = node('div', 'metadata detail-tags');
    metadata.append(...tags.map(tag => node('span', '', tag)));
    introduction.append(metadata);
  }
  const mainActions = playActions(movie);
  if (movie.isOnline && !movie.hasLocalFile) {
    const link = button('Vincular vídeo do PC', 'secondary', async () => {
      link.disabled = true;
      try {
        const updated = await transferAction('link-local-video', movie.id);
        if (updated) {
          showDetails(updated, episode);
          await refresh(false, true);
        }
      } catch (error) {
        const status = mainActions.querySelector('.playback-availability') || node('p', 'playback-availability');
        status.textContent = error.message;
        mainActions.append(status);
      } finally { link.disabled = false; }
    });
    link.dataset.icon = 'library';
    mainActions.append(link);
  }
  if (movie.hasDownloadOptions) {
    const download = button('Opções de download', movie.canPlay ? 'secondary' : 'primary',
      event => showSourceDownloads(movie, event.currentTarget));
    download.dataset.icon = 'download';
    mainActions.querySelector('.playback-availability')?.after(download);
    if (!download.parentElement) mainActions.append(download);
  }
  if (movie.importedOnly) {
    const add = command('Adicionar à biblioteca', 'secondary', 'add-to-library', movie.id);
    add.dataset.icon = 'add';
    mainActions.append(add);
  }
  introduction.append(mainActions);
  if (movie.hasLocalFile && movie.mediaType !== 'series' && !movie.importedOnly)
    showEditions(movie,introduction);
  const downloads = isSameMovie && panel.querySelector('.source-downloads');
  if (downloads) introduction.append(downloads);
  const artwork = node('div', 'detail-artwork');
  artwork.append(node('span', '', movie.title[0]?.toUpperCase() || 'C'));
  const image = poster(movie, 'detail-poster');
  if (image) {
    image.alt = 'Capa de ' + movie.title;
    artwork.append(image);
  }
  const header = node('div', 'detail-header');
  header.append(artwork, introduction);
  addCinematicArt(movie,header,false);
  const information = node('div', 'detail-information');
  const story = node('div', 'detail-story');
  const synopsis = node('section', 'detail-synopsis');
  synopsis.append(node('h3', '', 'Sinopse'));
  const summary = node('p', '', movie.description || 'Buscando sinopse…');
  synopsis.append(summary);
  const management = node('details', 'detail-tools');
  management.append(node('summary', '', 'Gerenciar título'));
  const tools = node('div', 'actions detail-tool-actions');
  management.append(tools);
  if(window.openWatchStatus)tools.append(button('Acompanhamento','secondary',()=>openWatchStatus(movie)));
  tools.append(button('Corrigir identificação / coleções', 'secondary', () => openIdentification(movie)));
  const favorite = command(movie.favorite ? 'Remover favorito' : 'Favoritar', 'secondary', 'favorite', movie.id);
  favorite.dataset.icon = 'favorite';
  const edit = command('Editar detalhes', 'secondary', 'details', movie.id);
  edit.dataset.icon = 'edit';
  tools.append(favorite, command(movie.watched ? 'Marcar como não assistido' : 'Marcar como assistido', 'secondary', 'watched', movie.id), edit);
  if (!movie.importedOnly) tools.append(button('Remover da biblioteca', 'secondary', () => {
    $('#details').close();
    confirmLibraryRemoval(movie);
  }));
  const trailer = isSameMovie && panel.querySelector('.detail-trailer') || node('section', 'detail-trailer');
  const credits = node('section', 'tmdb-credits');
  if (movie.tmdbConfigured === false) renderTmdbStatus(credits, movie, 'disconnected');
  story.append(synopsis, trailer);
  information.append(story, credits, management);
  if (movie.mediaType === 'series') {
    const episodes = node('section', 'detail-seasons');
    episodes.append(node('h3', '', 'Temporadas e episódios'));
    const seasons = node('div', 'detail-season-grid');
    episodes.append(seasons);
    synopsis.after(episodes);
    transferAction('series-hub', movie.id).then(data => {
      if (!episodes.isConnected) return;
      for (const season of data.seasons) {
        const title = season.number == null ? 'Outros títulos' : 'Temporada ' + season.number;
        const count = season.episodes.length;
        const local = season.episodes.filter(entry => entry.hasLocalFile).length;
        const sources = season.sources.length;
        const control = button('', 'secondary detail-season-link', () => {
          dialog.close();
          openSeriesHub(movie, season.number);
        });
        control.append(node('strong', '', title), node('small', '', [
          count ? count + (count === 1 ? ' episódio' : ' episódios') : '',
          local ? local + ' no PC' : '',
          sources ? sources + (sources === 1 ? ' fonte' : ' fontes') : ''
        ].filter(Boolean).join(' · ') || 'Ver itens'));
        seasons.append(control);
      }
    }).catch(error => episodes.append(node('p', '', error.message)));
  }
  panel.replaceChildren(header, information);
  if (!dialog.open) {
    dialog.showModal();
    dialog.scrollTop = 0;
  }
  if (image) loadImage(image);

  const key = movieDetailKey(movie);
  if (!movieDetails.has(key)) {
    movieDetails.set(key, transferAction('movie-details', movie.id).catch(() => ({ retry: true })).then(details => {
      if (details?.retry) movieDetails.delete(key);
      return details;
    }));
    if (movieDetails.size > 150) movieDetails.delete(movieDetails.keys().next().value);
  }
  movieDetails.get(key).then(details => {
    if (!summary.isConnected || !dialog.open) return;
    summary.textContent = details?.synopsis || movie.description || 'Sinopse indisponível para este título.';
    if (details?.synopsisSource) {
      const citation = node('a', 'detail-source', 'Fonte da sinopse · Wikipédia');
      citation.href = details.synopsisSource;
      citation.target = '_blank';
      citation.rel = 'noopener noreferrer';
      synopsis.append(citation);
    }
    if(details?.tmdb?.backdrop)addCinematicArt(movie,header,true);
    if (details?.tmdb) renderTmdb(credits, introduction, synopsis, details.tmdb, details.tmdbSynopsis, movie);
    else if (details?.tmdbState && details.tmdbState !== 'disconnected')
      renderTmdbStatus(credits, movie, details.tmdbState, details.tmdbError);
    renderMovieTrailer(trailer, mainActions, movie, details?.trailerId, details?.trailerIds);
  });
}

function renderTmdbStatus(section, movie, status, error) {
  const messages = {
    disconnected: 'Conecte o TMDB para carregar a sinopse, a nota, o elenco e os trailers cadastrados.',
    unmatched: 'O TMDB não encontrou uma correspondência para este título. Você pode vincular a ficha pelo endereço.',
    error: error || 'O TMDB não conseguiu carregar esta ficha.'
  };
  const actions = node('div', 'actions');
  if (status === 'unmatched') {
    const search = node('a', 'detail-source', 'Buscar título no TMDB ↗');
    search.href = 'https://www.themoviedb.org/search?language=pt-BR&query=' + encodeURIComponent(movie.title.replace(/\s*\(\d{4}\)\s*$/, ''));
    search.target = '_blank';
    search.rel = 'noopener noreferrer';
    actions.append(search, command('Vincular ficha em Editar detalhes', 'secondary', 'details', movie.id));
  } else {
    actions.append(command('Conectar TMDB', 'secondary', 'tmdb-settings'));
  }
  section.replaceChildren(node('h3', '', 'The Movie Database'), node('p', '', messages[status]), actions);
}

function renderTmdb(section, introduction, synopsis, tmdb, usesSynopsis, movie) {
  section.replaceChildren();
  const link = node('a', 'detail-source', 'Ver ficha no TMDB ↗');
  link.href = tmdb.url;
  link.target = '_blank';
  link.rel = 'noopener noreferrer';
  const attribution = node('div', 'tmdb-attribution');
  const logo = node('img');
  logo.src = '/tmdb.svg';
  logo.alt = 'The Movie Database';
  const home = node('a');
  home.href = 'https://www.themoviedb.org/?language=pt-BR';
  home.target = '_blank';
  home.rel = 'noopener noreferrer';
  home.append(logo);
  attribution.append(home, link);
  if (tmdb.votes > 0) {
    const score = node('p', 'tmdb-score');
    score.append(node('strong', '', '★ ' + tmdb.score.toLocaleString('pt-BR', { maximumFractionDigits: 1 }) + ' / 10'),
      node('span', '', 'TMDB · ' + tmdb.votes.toLocaleString('pt-BR') + ' avaliações'));
    introduction.querySelector('.actions').before(score);
  }
  if (usesSynopsis) {
    const source = link.cloneNode(true);
    source.textContent = 'Fonte da sinopse · TMDB ↗';
    synopsis.append(source);
  }
  section.append(node('h3', '', 'Ficha técnica'));
  const facts = node('dl', 'tmdb-facts');
  function fact(label, value) {
    if (value) facts.append(node('dt', '', label), node('dd', '', value));
  }
  if (tmdb.originalTitle !== movie.title) fact('Título original', tmdb.originalTitle);
  fact('Gêneros', tmdb.genres.join(' · '));
  fact('Duração', tmdb.minutes > 0 ? tmdb.minutes + ' min' : '');
  fact('Direção', tmdb.directors.join(', '));
  fact('Roteiro', tmdb.writers.join(', '));
  fact('Criação', tmdb.creators.join(', '));
  section.append(facts);
  if (tmdb.cast.length) {
    section.append(node('h3', '', 'Elenco'));
    const cast = node('ul', 'tmdb-cast');
    for (const person of tmdb.cast) {
      const item = node('li');
      item.append(node('strong', '', person.name));
      if (person.role) item.append(node('span', '', person.role));
      cast.append(item);
    }
    section.append(cast);
  }
  section.append(attribution);
}

function renderMovieTrailer(section,actions,movie,id,alternatives){window.CinevoTrailers?.render(section,actions,movie,id,alternatives);}
window.refreshMovieTrailer=async(movie,section,actions)=>{const details=await transferAction('movie-details-refresh',movie.id);if(!section.isConnected)return;movieDetails.delete(movieDetailKey(movie));renderMovieTrailer(section,actions,movie,details?.trailerId,details?.trailerIds);};

async function catalog(page, limit, signal) {
  const smartSearch = typeof smartFilters !== 'undefined' && Object.keys(smartFilters).length ? '@smart:' + JSON.stringify({search:state.search,filter:smartFilters}) : state.search;
  const query = new URLSearchParams({ section: state.section, search: smartSearch, page, limit, site: state.site, type: state.type });
  return (await request('/api/catalog?' + query, { signal })).json();
}

let fetchCatalog;
let firstPage;
async function refresh(append = false, keepPages = false) {
  if (state.section === 'downloads') return true;
  if (state.section === 'history') return window.refreshWatchHistory?.();
  if (state.search && window.organizedSearch && !Object.keys(smartFilters).length && !(state.section === 'library' && (state.site === 'imported' || state.type)))
    return window.organizedSearch(state.search);
  window.hideOrganizedSearch?.();
  fetchCatalog?.abort();
  const current = fetchCatalog = new AbortController();
  const indicator = setTimeout(() => {
    if (!current.signal.aborted) $('#main').setAttribute('aria-busy', 'true');
  }, 140);
  const requestedPage = append ? state.page + 1 : 1;
  const pages = keepPages ? state.page : 1;
  const focused = document.activeElement.closest('[data-movie]')?.dataset.movie;
  state.busy = true;
  try {
    const results = await Promise.all(Array.from({ length: pages }, (_, index) =>
      catalog(requestedPage + index, 30, current.signal)));
    const data = results[0];
    const movies = results.flatMap(result => result.movies);
    data.more = results.at(-1).more;
    if (current.signal.aborted) return;
    state.page = requestedPage + pages - 1;
    state.movies = append ? state.movies.concat(movies) : movies;
    if (!append) firstPage = data;
    render(append ? { ...firstPage, more: data.more, resultCount: data.resultCount } : data);
    if (focused && document.activeElement === document.body) $('[data-movie="' + focused + '"] button')?.focus({ preventScroll: true });
    if ($('#details').open && detailId) {
      const updated = state.movies.find(movie => movie.id === detailId);
      if (updated) showDetails(updated, $('#details').dataset.episode === 'true');
    }
    return true;
  } catch (error) {
    if (!current.signal.aborted) $('#status').textContent = error.message;
  } finally {
    clearTimeout(indicator);
    if (fetchCatalog === current && !current.signal.aborted) {
      state.busy = false;
      $('#main').setAttribute('aria-busy', 'false');
    }
  }
}

function changeSection(section) {
  finishBatch();
  smartFilters = {};
  fetchCatalog?.abort();
  clearTimeout(searchTimer);
  $('#main').setAttribute('aria-busy', 'false');
  state.busy = false;
  state.page = 1;
  window.hideOrganizedSearch?.();
  state.section = section;document.documentElement.dataset.currentSection=section;
  if (section !== 'library') {
    $('#hero').hidden = true;
    backdropRequest?.abort();
  }
  if($('#library-dashboard')) $('#library-dashboard').hidden=section!=='library';
  $('#current-section').textContent = sectionNames[section];
  state.search = '';
  state.site = state.type = '';
  $('#search').value = '';
  const imports = section === 'imports';
  importTools.hidden = !imports;
  $('#search').placeholder = imports ? 'Buscar nos importados' : 'Buscar na coleção';
  if (imports) {
    $('#import-site').value = '';
    $('#import-type').value = '';
    updateImportChips();
  }
  for (const tab of document.querySelectorAll('nav button')) {
    if (tab.dataset.section === section) tab.setAttribute('aria-current', 'page');
    else tab.removeAttribute('aria-current');
  }
  window.scrollTo(0, 0);
  const downloads = section === 'downloads';
  const history = section === 'history';
  if($('#watch-history')) $('#watch-history').hidden=!history;
  $('#downloads').hidden = downloads === false;
  $('#collection').hidden = downloads||history;
  $('.search').hidden = downloads||history;
  $('#view-controls').hidden = downloads||history;
  if(history){$('#hero').hidden=true;$('#profile-home').hidden=true;refreshWatchHistory();return;}
  if (downloads) {
    $('#hero').hidden = true;
    heroKey = undefined;
    $('#main').setAttribute('aria-busy', 'false');
    refreshTransfers(true);
  } else {
    refresh();
  }
}

let removeAction;
function confirmLibraryRemoval(movie) {
  confirmRemoval('Remover da biblioteca?', movie.title + (movie.isOnline
    ? ' volta para Filmes importados. Os arquivos do PC são preservados.'
    : ' sai da biblioteca, e o arquivo continua no PC.'), async () => {
    await transferAction('remove-movie', movie.id);
    await refresh(false, true);
  });
}

function confirmRemoval(title, description, action, label = 'Remover') {
  $('#remove-title').textContent = title;
  $('#remove-description').textContent = description;
  $('#remove-status').textContent = '';
  $('#confirm-remove').textContent = label;
  removeAction = action;
  $('#remove-dialog').showModal();
}
$('#cancel-remove').onclick = () => $('#remove-dialog').close();
$('#confirm-remove').onclick = async () => {
  const confirm = $('#confirm-remove');
  confirm.disabled = $('#cancel-remove').disabled = true;
  try {
    await removeAction();
    $('#remove-dialog').close();
  } catch (error) {
    $('#remove-status').textContent = error.message;
  } finally { confirm.disabled = $('#cancel-remove').disabled = false; }
};
$('#remove-dialog').addEventListener('cancel', event => {
  if ($('#confirm-remove').disabled) event.preventDefault();
});

function updateSize(bytes) {
  const size = Math.max(0, Number(bytes) || 0);
  const megabytes = size >= 1024 * 1024;
  const value = size / (megabytes ? 1024 * 1024 : 1024);
  return value.toLocaleString('pt-BR', { maximumFractionDigits: 1 }) + (megabytes ? ' MB' : ' KB');
}

function renderUpdate(data) {
  const info = data.update || { stage: 'idle' };
  const active = ['check', 'download', 'verify'].includes(info.stage);
  const button = $('#update');
  const transfer = $('#update-transfer');
  const progress = $('#update-progress');
  const updateText = info.stage === 'ready' ? 'Instalar e reiniciar' : info.stage === 'error' ? 'Tentar atualizar' : 'Atualizar Cinevo';
  const label = button.querySelector('.sidebar-label') || button;
  if (label.textContent !== updateText) label.textContent = updateText;
  button.dataset.sidebarLabel = updateText;
  button.setAttribute('aria-label', updateText);
  button.hidden = !data.canUpdate;
  button.disabled = active && !!data.updateRequested;
  transfer.hidden = !data.canUpdate || info.stage === 'idle';
  transfer.dataset.stage = info.stage;
  $('#update-versions').textContent = [data.version, info.version].filter(Boolean).join(' → ');
  const stage = {check:'Buscando versão',download:'Baixando atualização',verify:'Conferindo integridade',
    ready:'Pronta para instalar',current:'Você está em dia',error:'Não foi possível atualizar'}[info.stage] || '';
  const stageLabel = $('#update-stage');
  if (stageLabel.textContent !== stage) stageLabel.textContent = stage;
  progress.hidden = !active;
  const known = info.stage === 'download' && info.total > 0;
  if (known) progress.value = Math.min(100, 100 * info.received / info.total);
  else progress.removeAttribute('value');
  $('#update-label').textContent = info.stage === 'download' ?
    updateSize(info.received) + (known ? ' / ' + updateSize(info.total) : '') : '';
  transfer.title = [stage, stageLabel.previousElementSibling.textContent, $('#update-label').textContent].filter(Boolean).join(' · ');
}

const importCards = new Map();
const importNumber = new Intl.NumberFormat('pt-BR');
const importTime = new Intl.DateTimeFormat('pt-BR', { timeStyle: 'short' });
let importPoll;
let importRequest = 0;

async function importAction(name, address) {
  const sequence = ++importRequest;
  const response = await request('/api/action', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ name, address })
  });
  const jobs = await response.json();
  if (sequence === importRequest) renderImportJobs(jobs);
}

function renderImportJobs(jobs) {
  const list = $('#pending-imports');
  const keep = new Set();
  for (const job of jobs) {
    keep.add(job.root);
    let card = importCards.get(job.root);
    if (!card) {
      const view = node('section', 'settings-card import-job');
      const heading = node('div', 'import-job-heading');
      const title = node('strong', '', new URL(job.root).hostname);
      title.title = job.root;
      const status = node('span', 'meta');
      status.setAttribute('aria-live', 'polite');
      const pages = node('span');
      const titles = node('span');
      const counts = node('div', 'import-job-counts');
      const progress = node('progress');
      progress.max = 100;
      progress.setAttribute('aria-label', 'Progresso da importação');
      const message = node('p', 'meta');
      const action = button('', 'secondary', async () => {
        action.disabled = true;
        try { await importAction(action.dataset.command, job.root); }
        catch (error) { $('#import-status').textContent = error.message; }
        finally { action.disabled = false; }
      });
      heading.append(title, status);
      counts.append(pages, titles);
      view.append(heading, counts, progress, message, action);
      list.append(view);
      card = { view, status, pages, titles, progress, message, action };
      importCards.set(job.root, card);
    }
    const { status, pages, titles, progress, message, action } = card;
    const labels = {
      running: 'Importando', queued: 'Na fila', waiting: 'Aguardando nova tentativa', paused: 'Pausada',
      failed: 'Interrompida', syncing: 'Sincronizando', complete: 'Concluída'
    };
    const label = labels[job.state] || '';
    if (status.textContent !== label) status.textContent = label;
    const formatCount = (count, total, noun) => importNumber.format(count) +
      (total > 0 ? ' de ' + importNumber.format(total) : '') + ' ' + noun;
    const pageText = formatCount(job.pages, job.totalPages, job.pages === 1 && !job.totalPages ? 'página' : 'páginas');
    const titleText = formatCount(job.count, job.total, job.count === 1 && !job.total ? 'título processado' : 'títulos processados');
    if (pages.textContent !== pageText) pages.textContent = pageText;
    if (titles.textContent !== titleText) titles.textContent = titleText;
    const ratio = job.totalPages ? job.pages / job.totalPages : job.total ? job.count / job.total : 0;
    if (job.state === 'complete') progress.value = 100;
    else if (ratio > 0) progress.value = Math.min(100, ratio * 100);
    else if (job.state === 'running') progress.removeAttribute('value');
    else progress.value = 0;
    progress.hidden = job.state === 'queued' || !ratio && !['running', 'complete'].includes(job.state);
    const messageText = job.state === 'waiting'
      ? (job.message + ' Próxima tentativa às ' + importTime.format(new Date(job.retryAfterUtc)) + '.').trim()
      : ['failed', 'complete'].includes(job.state) ? job.message : '';
    if (message.textContent !== messageText) message.textContent = messageText;
    message.hidden = !messageText;
    const canResume = ['paused', 'failed', 'waiting'].includes(job.state);
    action.hidden = !job.next && job.state !== 'waiting';
    action.dataset.command = canResume ? 'import-resume' : 'import-pause';
    const actionText = job.state === 'waiting' ? 'Tentar agora' : canResume ? 'Retomar' : 'Pausar';
    if (action.textContent !== actionText) action.textContent = actionText;
  }
  for (const [root, card] of importCards) {
    if (keep.has(root)) continue;
    card.view.remove();
    importCards.delete(root);
  }
}

async function openImport() {
  if (!$('#import-dialog').open) $('#import-dialog').showModal();
  if (!importPoll) importPoll = setInterval(() => importAction('import-checkpoints').catch(() => {}), 1500);
  try {
    await importAction('import-checkpoints');
    const response = await request('/api/action', {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ name: 'catalog-sources' })
    });
    const sources = await response.json();
    const select = $('#saved-source');
    const previous = select.value;
    select.replaceChildren(...sources.map(address => {
      const option = node('option', '', address);
      option.value = address;
      return option;
    }));
    const selected = sources.find(address => state.site && new URL(address).hostname.replace(/^www\./, '') === state.site)
      || sources.find(address => address === previous) || sources[0];
    if (selected) select.value = selected;
    $('#saved-sources').hidden = !sources.length;
  } catch (error) { $('#import-status').textContent = error.message; }
}

$('#import-form').onsubmit = async event => {
  event.preventDefault();
  const start = $('#start-import');
  if (start.disabled) return;
  start.disabled = true;
  $('#import-status').textContent = '';
  try {
    await importAction('import-start', $('#import-url').value.trim());
  } catch (error) { $('#import-status').textContent = error.message; }
  finally { start.disabled = false; }
};
$('#reimport-source').onclick = () => {
  if (!$('#saved-source').value) return;
  $('#import-url').value = $('#saved-source').value;
  $('#import-form').requestSubmit();
};
$('#close-import').onclick = () => $('#import-dialog').close();
$('#import-dialog').addEventListener('close', () => {
  clearInterval(importPoll);
  importPoll = null;
  importRequest++;
});
let detailId;
document.addEventListener('click', event => {
  const section = event.target.closest('[data-section]');
  if (section) changeSection(section.dataset.section);
  const action = event.target.closest('[data-command]');
  if (action) {
    $('details.menu').open = false;
    send(action.dataset.command, null, action);
  }
});
$('.dialog-close').onclick = () => $('#details').close();
$('#details').addEventListener('close', () => {
  if ($('#details').open) return;
  detailId = null;
  $('#detail-content').replaceChildren();
});
$('#clear-library').onclick = () => {
  $('details.menu').open = false;
  $('#clear-status').textContent = '';
  $('#clear-dialog').showModal();
};
$('#cancel-clear').onclick = () => $('#clear-dialog').close();
$('#confirm-clear').onclick = async () => {
  $('#confirm-clear').disabled = $('#cancel-clear').disabled = true;
  try {
    await request('/api/action', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ name: 'clear-library' })
    });
    $('#clear-dialog').close();
    changeSection('library');
  } catch (error) { $('#clear-status').textContent = error.message; }
  finally { $('#confirm-clear').disabled = $('#cancel-clear').disabled = false; }
};
$('#clear-dialog').addEventListener('cancel', event => {
  if ($('#confirm-clear').disabled) event.preventDefault();
});
$('#more').onclick = () => { if (!state.busy) refresh(true); };
let searchTimer;
function setCatalogView(view) {
  $('#rows').dataset.view = view;
  $('#view-controls').querySelectorAll('button').forEach(control =>
    control.setAttribute('aria-pressed', String(control.dataset.view === view)));
}
setCatalogView('grid');
$('#view-controls').addEventListener('click', event => {
  const control = event.target.closest('button[data-view]');
  if (!control) return;
  setCatalogView(control.dataset.view);
});
document.addEventListener('keydown', event => {
  if (!event.ctrlKey || event.altKey || event.key.toLowerCase() !== 'k' ||
    $('.search').hidden || document.querySelector('dialog[open]')) return;
  event.preventDefault();
  $('#search').focus();
  $('#search').select();
});
$('#search').oninput = event => {
  finishBatch();
  state.search = event.target.value.trim();
  clearTimeout(searchTimer);
  searchTimer = setTimeout(() => {
    if (state.section === 'imports') window.scrollTo({ top: 0, behavior: 'instant' });
    refresh();
  }, 150);
};

async function checkRevision(initial = false) {
  if (state.busy || (!initial && (document.hidden || $('#player-panel[open]')))) return;
  try {
    const data = await (await request('/api/status')).json();
    if (state.busy) return;
    $('#status').textContent = data.status;
    renderUpdate(data);
    $('#scan').textContent = data.scanning ? 'Cancelar busca de arquivos' : 'Atualizar arquivos';
    $('#scan').dataset.command = data.scanning ? 'cancel-scan' : 'scan';
    if (state.revision === data.revision) return;
    if (await refresh(false, true)) state.revision = data.revision;
  } catch { /* A janela pode estar fechando. */ }
}
async function poll(initial = false) {
  await checkRevision(initial);
  setTimeout(poll, $('#update-progress').hidden ? 1800 : 550);
}
if (/^[0-9A-F]{64}$/.test(key || '')) {
  if (document.readyState==='complete') poll(true);
  else window.addEventListener('DOMContentLoaded',()=>poll(true),{once:true});
} else {
  $('#status').textContent = 'Abra a interface pelo aplicativo Cinevo.';
}
