// Preferences are stored by the local app, independently for each viewer.
let visualStyle = {covers:'medium',glow:65,clickVolume:30,density:'comfortable',accent:'indigo'};
const importCoverSizes = { small: 148, medium: 204, large: 246 };
const buttonColors = [['indigo','Azul-violeta'],['blue','Azul'],['violet','Violeta'],['teal','Petróleo'],['amber','Âmbar'],['rose','Rosa']];
function applyVisualStyle(value) {
  visualStyle=value;
  const root=document.documentElement;
  root.dataset.covers=value.covers;root.dataset.density=value.density;
  root.dataset.accent=value.accent || 'indigo';
  root.style.setProperty('--focus-glow',String(value.glow/100));
  root.dataset.glow=value.glow===0?'off':'on';
  applyImportCoverWidth(window.getImportCoverWidth());
  window.CinevoControls?.setVolume(value.clickVolume);
}
window.refreshVisualPrefs=async()=>applyVisualStyle(await transferAction('visual-read'));
async function openAppearance(){
  const view=smartDialog('Aparência e sons', 'settings');view.dialog.id='appearance-dialog';
  const original=await transferAction('visual-read');const form=node('form','smart-grid');view.body.append(form);
  const select=(label,name,options)=>{const wrap=node('label','smart-field',label),input=node('select');input.name=name;for(const [value,text] of options){const option=node('option','',text);option.value=value;input.append(option);}input.value=original[name];wrap.append(input);form.append(wrap);return input;};
  const covers=select('Tamanho das capas','covers',[['small','Pequenas'],['medium','Médias'],['large','Grandes']]);
  const density=select('Densidade da interface','density',[['compact','Compacta'],['comfortable','Confortável'],['spacious','Espaçosa']]);
  const range=(label,name)=>{const wrap=node('label','smart-field'),title=node('span'),input=node('input');input.name=name;input.type='range';input.min=0;input.max=100;input.step=1;input.value=original[name];const update=()=>title.textContent=label+' · '+input.value+'%';input.addEventListener('input',update);update();wrap.append(title,input);form.append(wrap);return input;};
  const glow=range('Intensidade do brilho','glow'),volume=range('Volume dos cliques','clickVolume');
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
  const read=()=>({...original,covers:covers.value,density:density.value,glow:+glow.value,clickVolume:+volume.value,
    accent:new FormData(form).get('accent') || 'indigo'});
  form.addEventListener('input',()=>applyVisualStyle(read()));
  view.body.append(node('p','meta','Prévia imediata. O brilho mantém o contorno de foco visível. As preferências ficam salvas neste PC por perfil e são aplicadas também no modo TV ao conectar.'));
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
let searchGeneration=0;
let searchFetch;
const searchResults=node('section','organized-search');searchResults.id='search-results';searchResults.hidden=true;searchResults.setAttribute('aria-label','Resultados por categoria');$('#main').append(searchResults);
const searchContent = node('div', 'search-content');
searchResults.append(searchContent);
window.hideOrganizedSearch = () => {
  searchGeneration++;
  if (searchFetch) {
    searchFetch.abort();
    searchFetch = null;
    state.busy = false;
  }
  searchResults.hidden = true;
  $('#collection').hidden = state.section === 'downloads';
};
window.organizedSearch=async query=>{
  const generation=++searchGeneration;state.busy=true;fetchCatalog?.abort();searchFetch?.abort();
  const search = searchFetch = new AbortController();
  const { section, site, type } = state;
  const imports = section === 'imports';
  $('#hero').hidden=true;$('#profile-home').hidden=true;$('#collection').hidden=true;searchResults.hidden=false;
  searchContent.replaceChildren(node('p','meta','Buscando na coleção…'));$('#main').setAttribute('aria-busy','true');
  const fetchPage = async (offset, signal) => (await request('/api/action', {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, signal,
    body: JSON.stringify({ name: 'search-organized', id: String(offset), address: query, section, site, mediaType: type })
  })).json();
  try{
    const data = await fetchPage(0, search.signal);
    if(generation!==searchGeneration)return;
    if (imports) updateImportFilters(data.sites);
    state.movies=[...data.films,...data.series,...data.episodes];
    const scope = imports ? site || 'Todos os sites importados' : 'Em toda a coleção';
    if (data.studio) {
      const heading = node('h1', '', 'Filmes da ' + data.studio);
      const count = node('p', 'meta');
      const message = node('p', 'meta', data.studioStatus);
      message.setAttribute('role', 'status');
      message.hidden = !data.studioStatus;
      const grid = node('div', 'grid');
      let offset = data.nextOffset;
      const setCount = total => count.textContent = scope + ' · ' + total.toLocaleString('pt-BR') + (total === 1 ? ' filme' : ' filmes');
      setCount(data.filmCount);
      grid.append(...data.films.map(movie => movieCard(movie)));
      if (!data.films.length && !data.studioStatus) grid.append(node('p', 'meta', 'Nenhum filme identificado com os filtros atuais.'));
      const more = button('Mostrar mais filmes', 'secondary', async () => {
        const page = searchFetch = new AbortController();
        more.disabled = true;
        try {
          const next = await fetchPage(offset, page.signal);
          if (generation !== searchGeneration) return;
          offset = next.nextOffset;
          message.textContent = next.studioStatus;
          message.hidden = !next.studioStatus;
          if (next.studioStatus) return;
          setCount(next.filmCount);
          state.movies.push(...next.films);
          const cards = next.films.map(movie => movieCard(movie));
          grid.append(...cards);
          more.hidden = offset >= next.filmCount || !cards.length;
          cards[0]?.querySelector('button')?.focus();
        } catch (error) {
          if (generation !== searchGeneration) return;
          message.textContent = error.message;
          message.hidden = false;
        } finally {
          if (searchFetch === page) searchFetch = null;
          more.disabled = false;
        }
      });
      more.hidden = offset >= data.filmCount;
      searchContent.replaceChildren(heading, count, grid, message, more);
      $('#status').textContent = 'Busca por estúdio usando dados do TMDB.';
      return;
    }
    const notes = [scope, data.translated ? 'Correspondência pelo título original' : '', 'Até 60 títulos por categoria'];
    searchContent.replaceChildren(node('h1','','Resultados para “'+query+'”'),node('p','meta',notes.filter(Boolean).join(' · ')));
    const category=(title,movies)=>{const section=node('section','search-category'),grid=node('div','grid');section.append(node('h2','',title+' · '+movies.length));if(movies.length)grid.append(...movies.map(movie => movieCard(movie)));else grid.append(node('p','meta','Nenhum título encontrado.'));section.append(grid);searchContent.append(section);return section;};
    if (!imports || type !== 'series') category('Filmes',data.films);
    if (!imports || type !== 'movie') { category('Séries',data.series); category('Episódios',data.episodes); }
    const people=node('section','search-category');people.append(node('h2','','Pessoas do elenco'));const list=node('div','people-results');people.append(list);searchContent.append(people);
    const showPerson=async(person)=>{const view=smartDialog('Na coleção com '+person.name);try{const movies=await transferAction(person.id?'search-person-library':'search-person-local',person.id?String(person.id):null,person.name);if(!Array.isArray(movies)||!movies.length)view.status.textContent='Nenhum título identificado com esta pessoa na sua coleção.';else{const grid=node('div','grid');grid.append(...movies.map(movie=>{const card=movieCard(movie);card.querySelector('button').onclick=()=>{view.dialog.close();showDetails(movie);};return card;}));view.body.append(grid);}}catch(error){view.status.textContent=error.message;}};
    const addPerson=person=>{const control=button('','secondary',()=>showPerson(person));control.append(node('strong','',person.name),node('small','',person.knownFor||'Identificado na coleção'));list.append(control);};
    for(const name of data.people)addPerson({name});
    const peopleStatus=node('p','meta',data.people.length?'Elenco identificado nas fichas da coleção.':'Nenhuma pessoa identificada nas fichas da coleção.');people.append(peopleStatus);
    const online=button('Pesquisar pessoas no TMDB','secondary',async()=>{online.disabled=true;try{const result=await transferAction('search-people',null,query);if(generation!==searchGeneration)return;if(!result.configured){peopleStatus.textContent='Conecte o TMDB nas configurações para pesquisar pessoas.';return;}list.replaceChildren();for(const person of result.people)addPerson(person);peopleStatus.textContent=result.people.length?'TMDB · selecione para ver títulos identificados na sua coleção.':'Nenhuma pessoa encontrada no TMDB.';}catch(error){peopleStatus.textContent=error.message;}finally{online.disabled=false;}});if(query.length>=2)people.append(online);
    $('#status').textContent='Busca organizada em filmes, séries, episódios e elenco.';
  }catch(error){if(generation===searchGeneration)searchContent.replaceChildren(node('p','meta',error.message));}
  finally{if(generation===searchGeneration){searchFetch=null;state.busy=false;$('#main').setAttribute('aria-busy','false');}}
  return generation === searchGeneration && !search.signal.aborted;
};

