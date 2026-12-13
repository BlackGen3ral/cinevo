// Preferences are stored by the local app, independently for each viewer.
let visualStyle = {covers:'medium',glow:65,clickVolume:30,density:'comfortable',accent:'indigo'};
const importCoverSizes = { small: 148, medium: 204, large: 246 };
const buttonColors = [['indigo','Azul-violeta'],['blue','Azul'],['violet','Violeta'],['teal','Petróleo'],['amber','Âmbar'],['rose','Rosa']];
function applyVisualStyle(value) {
  visualStyle=value;
  const root=document.documentElement;
  root.dataset.covers=value.covers;root.dataset.density=value.density;
  root.dataset.light=String(!!value.lightMode);
  root.dataset.accent=value.accent || 'indigo';
  root.style.setProperty('--focus-glow',String(value.glow/100));
  root.dataset.glow=value.glow===0?'off':'on';
  applyImportCoverWidth(window.getImportCoverWidth());
  window.CinevoControls?.setVolume(value.clickVolume);
  window.CinevoMusic?.configure(value);
}
window.refreshVisualPrefs=async()=>applyVisualStyle(await transferAction('visual-read'));
async function openAppearance(){
  const view=smartDialog('Aparência e sons', 'settings');view.dialog.id='appearance-dialog';
  const original=await transferAction('visual-read');const form=node('form','smart-grid');view.body.append(form);
  const select=(label,name,options)=>{const wrap=node('label','smart-field',label),input=node('select');input.name=name;for(const [value,text] of options){const option=node('option','',text);option.value=value;input.append(option);}input.value=original[name];wrap.append(input);form.append(wrap);return input;};
  const covers=select('Tamanho das capas','covers',[['small','Pequenas'],['medium','Médias'],['large','Grandes']]);
  const density=select('Densidade da interface','density',[['compact','Compacta'],['comfortable','Confortável'],['spacious','Espaçosa']]);
  const motion=select('Efeitos visuais','lightMode',[['false','Cinematográfico'],['true','Modo leve']]);
  const range=(label,name)=>{const wrap=node('label','smart-field'),title=node('span'),input=node('input');input.name=name;input.type='range';input.min=0;input.max=100;input.step=1;input.value=original[name];const update=()=>title.textContent=label+' · '+input.value+'%';input.addEventListener('input',update);update();wrap.append(title,input);form.append(wrap);return input;};
  const glow=range('Intensidade do brilho','glow'),volume=range('Volume dos cliques','clickVolume');
  const music = range('Música de fundo no PC', 'musicVolume');
  const soundtrack = select('Trilha ambiente', 'musicMuted', [['false','Tocar ao navegar'],['true','Silenciada']]);
  music.addEventListener('input', () => { if (+music.value) soundtrack.value = 'false'; });
  const colorField=node('fieldset','accent-field');
  colorField.append(node('legend','','Cor dos botões'));
  const swatches=node('div','accent-swatches');
  for (const [value,label] of buttonColors) {
    const choice=node('label','accent-option');
    choice.dataset.accent=value;
    const radio=node('input');radio.type='radio';radio.name='accent';radio.value=value;
    radio.checked=value===(original.accent||'indigo');
    choice.append(radio,node('span','accent-chip'),node('span','',label));
    swatches.append(choice);
  }
  colorField.append(swatches);form.append(colorField);
  const read=()=>({...original,lightMode:motion.value==='true',covers:covers.value,density:density.value,glow:+glow.value,clickVolume:+volume.value,
    musicVolume:+music.value, musicMuted:soundtrack.value==='true', accent:new FormData(form).get('accent') || 'indigo'});
  form.addEventListener('input',()=>applyVisualStyle(read()));
  view.body.append(node('p','meta','A música pausa durante filmes e trailers e quando você sai da janela. As preferências ficam salvas por perfil neste PC.'));
  const sample=button('Ouvir clique','secondary',()=>window.CinevoControls?.previewSound?.());view.body.append(sample);
  let saved=false;view.dialog.addEventListener('close',()=>{if(!saved)applyVisualStyle(original);});
  smartSubmit(form,'Salvar aparência',async()=>{applyVisualStyle(await transferAction('visual-save',null,JSON.stringify(read())));saved=true;view.dialog.close();},view.status);
}
const appearance=button('Aparência e sons','secondary',()=>openAppearance().catch(error=>$('#settings-status').textContent=error.message));appearance.id='appearance-open';
$('#settings-dialog .settings-card').append(appearance);
window.refreshVisualPrefs().catch(()=>{});

function selectionInfo(movie, imported = false){
  const minutes=Math.round((movie.durationMilliseconds||0)/60000);
  const availability=movie.hasLocalFile?'Disponível no PC':movie.canPlay?'Disponível online':movie.isOnline?'Na origem':'Arquivo indisponível';
  const values = [minutes ? minutes + ' min' : '', movie.resolution,
    imported ? movie.language : availability].map(value => value?.trim()).filter(Boolean);
  if (!values.length) return null;
  const info=node('span','selection-info');
  for(const text of values)info.append(node('span','',text));
  return info;
}
let importSizeTimer,importSaveGeneration=0;
function applyImportCoverWidth(value){value=Math.max(124,Math.min(280,Number(value)||importCoverSizes.medium));document.documentElement.style.setProperty('--import-cover-min',value+'px');const input=document.getElementById('import-cover-size');if(input)input.value=value;const label=document.getElementById('import-cover-label');if(label)label.textContent=Math.round(value/importCoverSizes.medium*100)+'%';}
window.getImportCoverWidth=()=>visualStyle.importCoverWidth||importCoverSizes[visualStyle.covers]||importCoverSizes.medium;
window.saveImportCoverWidth=value=>{visualStyle.importCoverWidth=Number(value);applyImportCoverWidth(value);clearTimeout(importSizeTimer);const generation=++importSaveGeneration,viewer=window.cinevoViewerId;importSizeTimer=setTimeout(async()=>{try{const next=await transferAction('visual-import-covers',viewer,String(value));if(generation===importSaveGeneration&&viewer===window.cinevoViewerId)visualStyle=next;}catch(error){$('#status').textContent=error.message;}},450);};
let searchFetch;
let searchView;
const searchResults = node('section', 'organized-search');
searchResults.id = 'search-results';
searchResults.hidden = true;
searchResults.setAttribute('aria-label', 'Resultados por categoria');
$('#main').append(searchResults);
const searchContent = node('div', 'search-content');
searchResults.append(searchContent);

function clearSearchView() {
  for (const image of searchContent.querySelectorAll('img')) imageObserver.unobserve(image);
  searchContent.replaceChildren();
  searchView = null;
}

window.hideOrganizedSearch = () => {
  if (searchFetch) {
    searchFetch.abort();
    searchFetch = null;
    state.busy = false;
    $('#main').setAttribute('aria-busy', 'false');
  }
  if (searchView) clearSearchView();
  searchResults.hidden = true;
  $('#collection').hidden = state.section === 'downloads';
};

window.organizedSearch = query => {
  const { section, site, type } = state;
  const key = JSON.stringify([section, site, type, query, window.cinevoViewerId]);
  if (searchView?.key !== key) {
    clearSearchView();
    const message = node('p', 'meta', 'Buscando na coleção…');
    message.setAttribute('role', 'status');
    searchView = { key, query, section, site, type, limit: 60, message };
    searchContent.append(message);
  }
  $('#hero').hidden = true;
  $('#profile-home').hidden = true;
  $('#collection').hidden = true;
  searchResults.hidden = false;
  return loadSearchResults(searchView);
};

async function loadSearchResults(view, more = false, chronological = !!view.chronological) {
  fetchCatalog?.abort();
  searchFetch?.abort();
  const search = searchFetch = new AbortController();
  const { section, site, type, query } = view;
  const changingOrder = chronological !== !!view.chronological;
  const limit = changingOrder ? 60 : more ? Math.min(view.limit + 60, 10000) : view.limit;
  const oldIds = more ? new Set(state.movies.map(movie => movie.id)) : null;
  state.busy = true;
  $('#main').setAttribute('aria-busy', 'true');
  if (more) view.more.disabled = true;
  try {
    const response = await request('/api/action', {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, signal: search.signal,
      body: JSON.stringify({ name: 'search-organized', address: query, section, site, mediaType: type, limit, chronological })
    });
    const data = await response.json();
    if (searchView !== view || search.signal.aborted) return false;
    if (section === 'imports') updateImportFilters(data.sites);
    const timeline = data.timeline || [];
    const movies = [...data.films, ...data.series, ...data.episodes, ...timeline];
    if (data.studioStatus && !movies.length && view.studioSections && searchContent.querySelector('.card')) {
      showSearchMessage(view, data.studioStatus);
      return false;
    }

    state.movies = movies;
    view.limit = limit;
    if (data.studio) {
      view.chronological = data.chronological;
      renderStudioSearch(view, data);
      if (oldIds) {
        const newCard = [...searchContent.querySelectorAll('.grid > .card')].find(card => !oldIds.has(card.dataset.movie));
        newCard?.querySelector('.poster-button')?.focus({ preventScroll: false });
      }
    } else {
      renderTitleSearch(view, data);
    }
    return true;
  } catch (error) {
    if (searchView === view && !search.signal.aborted) showSearchMessage(view, error.message);
    return false;
  } finally {
    if (searchFetch === search) {
      searchFetch = null;
      state.busy = false;
      $('#main').setAttribute('aria-busy', 'false');
      if (view.more) view.more.disabled = false;
    }
  }
}

function showSearchMessage(view, text) {
  if (view.message.textContent !== text) view.message.textContent = text;
  view.message.hidden = !text;
}

function renderStudioSearch(view, data) {
  if (!view.studioSections) {
    const marvel = data.studio === 'Marvel';
    view.studioSections = [];
    view.summary = node('p', 'meta');
    view.empty = node('p', 'meta', 'Nenhum título identificado com os filtros atuais.');
    view.more = button(marvel && view.type !== 'movie' ? 'Mostrar mais títulos' : 'Mostrar mais filmes', 'secondary', () => loadSearchResults(view, true));
    const heading = marvel && view.type !== 'movie' ? 'Marvel nos importados' : 'Filmes da ' + data.studio;
    searchContent.replaceChildren(node('h1', '', heading), view.summary);
    if (marvel) {
      const orders = node('div', 'actions studio-order');
      orders.setAttribute('role', 'group');
      orders.setAttribute('aria-label', 'Ordem dos títulos da Marvel');
      view.listOrder = button('Todos os títulos', 'secondary', () => {
        if (view.chronological || state.busy) loadSearchResults(view, false, false);
      });
      view.timelineOrder = button('Cronologia do MCU', 'secondary', () => {
        if (!view.chronological || state.busy) loadSearchResults(view, false, true);
      });
      orders.append(view.listOrder, view.timelineOrder);
      view.timelineGrid = node('div', 'grid');
      view.timelineGrid.hidden = true;
      searchContent.append(orders, view.timelineGrid);
      view.timelineSource = node('a', 'detail-source studio-reference', 'Referência da ordem do MCU ↗');
      view.timelineSource.href = 'https://www.disneyplus.com/pt-br/browse/page-60f4707d-19bb-4c0c-9390-ab269137be50';
      view.timelineSource.target = '_blank';
      view.timelineSource.rel = 'noopener noreferrer';
    }
    function addSection(label, key, countKey) {
      const section = node('section', 'search-category');
      const title = node('h2');
      const grid = node('div', 'grid');
      section.append(title, grid);
      searchContent.append(section);
      view.studioSections.push({ label, key, countKey, section, title, grid });
    }
    if (view.type !== 'series') addSection('Filmes', 'films', 'filmCount');
    if (marvel && view.type !== 'movie') addSection('Séries', 'series', 'seriesCount');
    searchContent.append(view.empty, view.message, view.more);
    if (view.timelineSource) searchContent.append(view.timelineSource);
  }
  const total = view.chronological ? data.timelineCount : data.filmCount + data.seriesCount;
  const summary = (view.site || 'Todos os sites importados') + ' · ' + total.toLocaleString('pt-BR') +
    (total === 1 ? ' título' : ' títulos') + (view.chronological ? ' na cronologia' : '');
  if (view.summary.textContent !== summary) view.summary.textContent = summary;
  if (view.timelineGrid) {
    view.listOrder.setAttribute('aria-pressed', String(!view.chronological));
    view.timelineOrder.setAttribute('aria-pressed', String(!!view.chronological));
    reconcileMovieCards(view.timelineGrid, data.timeline || []);
    view.timelineGrid.hidden = !view.chronological || !data.timeline?.length;
    view.timelineSource.hidden = !view.chronological;
  }
  for (const part of view.studioSections) {
    const label = part.label + ' · ' + data[part.countKey].toLocaleString('pt-BR');
    if (part.title.textContent !== label) part.title.textContent = label;
    reconcileMovieCards(part.grid, data[part.key]);
    part.section.hidden = !data[part.key].length;
  }
  showSearchMessage(view, data.studioStatus);
  view.empty.hidden = !!total || !!data.studioStatus;
  const hasMore = view.chronological ? data.timeline.length < data.timelineCount :
    data.films.length < data.filmCount || data.series.length < data.seriesCount;
  view.more.hidden = !hasMore || view.limit >= 10000;
  $('#status').textContent = 'Busca por estúdio usando dados do TMDB.';
}

function renderTitleSearch(view, data) {
  const imported = view.section === 'imports';
  if (!view.categories) {
    view.categories = [];
    view.summary = node('p', 'meta');
    searchContent.replaceChildren(node('h1', '', 'Resultados para “' + view.query + '”'), view.summary, view.message);
    function addCategory(title, field) {
      const section = node('section', 'search-category');
      const heading = node('h2');
      const grid = node('div', 'grid');
      const empty = node('p', 'meta', 'Nenhum título encontrado.');
      section.append(heading, grid, empty);
      searchContent.append(section);
      view.categories.push({ title, field, heading, grid, empty });
    }
    if (!imported || view.type !== 'series') addCategory('Filmes', 'films');
    if (!imported || view.type !== 'movie') {
      addCategory('Séries', 'series');
      addCategory('Episódios', 'episodes');
    }
    createPeopleSearch(view);
  }
  const notes = [imported ? view.site || 'Todos os sites importados' : 'Em toda a coleção',
    data.translated ? 'Correspondência pelo título original' : '', 'Até 60 títulos por categoria'];
  const summary = notes.filter(Boolean).join(' · ');
  if (view.summary.textContent !== summary) view.summary.textContent = summary;
  for (const { title, field, heading, grid, empty } of view.categories) {
    const movies = data[field];
    const label = title + ' · ' + movies.length;
    if (heading.textContent !== label) heading.textContent = label;
    reconcileMovieCards(grid, movies);
    empty.hidden = !!movies.length;
  }
  if (!view.remotePeople && JSON.stringify(data.people) !== view.peopleKey) {
    view.peopleKey = JSON.stringify(data.people);
    view.setPeople(data.people.map(name => ({ name })));
    view.peopleStatus.textContent = data.people.length ? 'Elenco identificado nas fichas da coleção.' :
      'Nenhuma pessoa identificada nas fichas da coleção.';
  }
  showSearchMessage(view, '');
  $('#status').textContent = 'Busca organizada em filmes, séries, episódios e elenco.';
}

function createPeopleSearch(view) {
  const people = node('section', 'search-category');
  const list = node('div', 'people-results');
  view.peopleStatus = node('p', 'meta');
  people.append(node('h2', '', 'Pessoas do elenco'), list, view.peopleStatus);
  searchContent.append(people);
  view.setPeople = results => list.replaceChildren(...results.map(person => {
    const control = button('', 'secondary', async () => {
      const dialog = smartDialog('Na coleção com ' + person.name);
      try {
        const movies = await transferAction(person.id ? 'search-person-library' : 'search-person-local',
          person.id ? String(person.id) : null, person.name);
        if (!dialog.dialog.open) return;
        if (!movies?.length) {
          dialog.status.textContent = 'Nenhum título identificado com esta pessoa na sua coleção.';
          return;
        }
        const grid = node('div', 'grid');
        grid.append(...movies.map(movie => {
          const card = movieCard(movie);
          card.querySelector('button').onclick = () => { dialog.dialog.close(); showDetails(movie); };
          return card;
        }));
        dialog.body.append(grid);
      } catch (error) { dialog.status.textContent = error.message; }
    });
    control.append(node('strong', '', person.name), node('small', '', person.knownFor || 'Identificado na coleção'));
    return control;
  }));
  if (view.query.length < 2) return;
  const online = button('Pesquisar pessoas no TMDB', 'secondary', async () => {
    online.disabled = true;
    try {
      const result = await transferAction('search-people', null, view.query);
      if (searchView !== view) return;
      if (!result.configured) {
        view.peopleStatus.textContent = 'Conecte o TMDB nas configurações para pesquisar pessoas.';
        return;
      }
      view.remotePeople = true;
      view.setPeople(result.people);
      view.peopleStatus.textContent = result.people.length ? 'TMDB · selecione para ver títulos identificados na sua coleção.' :
        'Nenhuma pessoa encontrada no TMDB.';
    } catch (error) { view.peopleStatus.textContent = error.message; }
    finally { online.disabled = false; }
  });
  people.append(online);
}

