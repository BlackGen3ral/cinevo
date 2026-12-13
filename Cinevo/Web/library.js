(() => {
  const dashboard = node('section', 'library-dashboard');
  dashboard.id = 'library-dashboard';
  dashboard.hidden = true;
  dashboard.setAttribute('aria-label', 'Minha biblioteca');
  $('#hero').after(dashboard);

  const tabs = node('div', 'library-tabs');
  tabs.setAttribute('role', 'group');
  tabs.setAttribute('aria-label', 'Filtrar minha biblioteca');
  const counts = {};
  for (const [value, label, metric] of [['','Tudo'], ['movie','Filmes','films'], ['series','Séries','series']]) {
    const tab = button(label, 'secondary', () => {
      if (state.type === value) return;
      state.type = value;
      refresh();
    });
    tab.dataset.libraryType = value;
    if (metric) {
      counts[metric] = node('span', 'library-count');
      tab.append(counts[metric]);
    }
    tabs.append(tab);
  }
  const imported = button('Importados', 'secondary library-imported-filter', () => {
    state.site = state.site === 'imported' ? '' : 'imported';
    refresh();
  });
  tabs.append(imported);

  const actions = node('div', 'library-actions');
  const folder = command('Adicionar pasta', 'primary', 'add-folder');
  folder.dataset.icon = 'add';
  const organize = button('Organizar coleção', 'secondary', () => openSmartFilters());
  organize.dataset.icon = 'organize';
  const covers = button('Buscar capas faltantes', 'secondary', openCoverBatch);
  covers.dataset.icon = 'covers';
  actions.append(folder, organize, covers);
  dashboard.append(tabs, actions);
  window.updateLibraryHome = data => {
    dashboard.hidden = state.section !== 'library';
    if (dashboard.hidden) return;
    for (const key in counts) {
      counts[key].textContent = Number(data.librarySummary?.[key] ?? 0).toLocaleString('pt-BR');
    }
    for (const tab of tabs.querySelectorAll('[data-library-type]'))
      tab.setAttribute('aria-pressed', String(tab.dataset.libraryType === state.type));
    imported.setAttribute('aria-pressed', String(state.site === 'imported'));
  };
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
