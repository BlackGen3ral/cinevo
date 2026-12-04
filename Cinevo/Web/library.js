(function(){
 const root=node('section','library-dashboard');root.id='library-dashboard';root.hidden=true;document.getElementById('hero').before(root);
 const heading=node('div','library-welcome'),copy=node('div');copy.append(node('p','eyebrow','SUA COLEÇÃO PESSOAL'),node('h1','','Minha biblioteca'));const greeting=node('p','library-greeting');copy.append(greeting);const actions=node('div','library-actions');actions.append(command('Adicionar pasta','primary','add-folder'),button('Organizar coleção','secondary',()=>openSmartFilters()),button('Buscar capas faltantes','secondary',openCoverBatch));heading.append(copy,actions);
 const stats=node('div','library-stats');const values={};for(const [key,label] of [['films','Filmes'],['series','Séries'],['watching','Em andamento']]){const metric=node('div');values[key]=node('strong','','0');metric.append(values[key],node('span','',label));stats.append(metric);}
 const tabs=node('div','library-tabs');tabs.setAttribute('role','group');tabs.setAttribute('aria-label','Filtrar minha biblioteca');for(const [value,label] of [['','Tudo'],['movie','Filmes'],['series','Séries']]){const tab=button(label,'secondary',()=>{state.type=value;state.page=1;refresh();});tab.dataset.libraryType=value;tabs.append(tab);}
 const imported=button('Importados','secondary',()=>{
   state.site=state.site==='imported'?'':'imported';
   state.page=1;
   refresh();
 });imported.classList.add('library-imported-filter');tabs.append(imported);
 root.append(heading,stats,tabs);
 window.updateLibraryHome=data=>{root.hidden=state.section!=='library';if(root.hidden)return;greeting.textContent='Sua próxima sessão, '+(data.viewerName||'Principal')+'.';for(const key in values){const value=data.librarySummary?.[key]??0;if(values[key].textContent!==String(value))values[key].textContent=Number(value).toLocaleString('pt-BR');}for(const tab of tabs.querySelectorAll('[data-library-type]'))tab.setAttribute('aria-pressed',String(tab.dataset.libraryType===state.type));imported.setAttribute('aria-pressed',String(state.site==='imported'));};
})();

async function openCoverBatch() {
  const view = smartDialog('Buscar capas faltantes');
  view.dialog.classList.add('cover-batch-dialog');
  const imported = state.site === 'imported' ? state.movies.filter(movie => movie.importedOnly).slice(0, 150) : [];
  view.body.append(node('p', 'meta', imported.length
    ? 'Verifica a biblioteca e os importados desta página.'
    : 'Verifica as capas da biblioteca e busca as que estão faltando.'));
  const progress = node('progress', 'cover-batch-progress');
  progress.max = 1;
  progress.value = 0;
  progress.setAttribute('aria-label', 'Progresso da busca de capas');
  const figures = node('div', 'cover-batch-figures');
  const values = new Map();
  for (const [name, label] of [['existing','Já disponíveis'],['found','Recuperadas'],['missing','Sem resultado']]) {
    const box = node('div');
    const value = node('strong', '', '0');
    values.set(name, value);
    box.append(value, node('span', '', label));
    figures.append(box);
  }
  const actions = node('div', 'actions');
  const start = button('Buscar capas', 'primary', () => load('cover-batch-start'));
  const cancel = button('Cancelar busca', 'secondary', () => load('cover-batch-cancel'));
  cancel.hidden = true;
  actions.append(start, cancel);
  view.body.append(progress, figures, actions);
  let timer, previouslyRunning = false;
  view.dialog.addEventListener('close', () => clearTimeout(timer), { once: true });

  async function load(action = 'cover-batch-status') {
    clearTimeout(timer);
    start.disabled = cancel.disabled = true;
    try {
      const result = await transferAction(action, null, action === 'cover-batch-start' ? imported.map(movie => movie.id).join(',') : null);
      if (!view.dialog.open) return;
      const running = result.state === 'running';
      progress.max = Math.max(1, result.total);
      progress.value = result.checkedCount;
      for (const [name, element] of values) element.textContent = result[name].toLocaleString('pt-BR');
      start.hidden = running;
      cancel.hidden = !running;
      start.textContent = result.state === 'idle' ? 'Buscar capas' : 'Buscar novamente';
      const count = result.checkedCount + ' de ' + result.total + ' verificados';
      view.status.textContent = running ? count :
        result.state === 'complete' ? (result.total ? 'Busca concluída · ' + count : 'A biblioteca está vazia.') :
        result.state === 'cancelled' ? 'Busca cancelada · ' + count :
        result.state === 'error' ? 'A busca foi interrompida. Você pode tentar novamente.' : '';
      if (!running && (previouslyRunning || action === 'cover-batch-start' && result.found > 0)) await refresh(false, true);
      previouslyRunning = running;
      if (running) timer = setTimeout(load, 900);
    } catch (error) {
      view.status.textContent = error.message;
    } finally { start.disabled = cancel.disabled = false; }
  }
  await load();
}
