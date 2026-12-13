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
  const customize = button('Personalizar início', 'secondary', () => editPersonalRows(false));
  customize.dataset.icon = 'settings';
  const watch = button('Quero assistir', 'secondary', () => editPersonalRows(true));
  watch.dataset.icon = 'list';
  tabs.append(watch);
  actions.append(folder, organize, covers, customize);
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

const homeLabels = {
  returning: 'Continue assistindo', 'next-episodes': 'Próximo episódio', watchlist: 'Quero assistir',
  'recent-downloads': 'Recém-baixados · prontos no PC', favorites: 'Seus favoritos'
};

function renderPersonalRows(data, showShelf) {
  const items = { returning: data.returning, 'next-episodes': data.nextEpisodes,
    watchlist: data.watchlist, 'recent-downloads': data.recentDownloads, favorites: data.favorites };
  for (const { id, visible } of data.homeRows || []) {
    if (!visible || !items[id]?.length) continue;
    showShelf(id, homeLabels[id], items[id], true);
    const shelf = shelves.get(id);
    if (id === 'returning') {
      const heading = shelf.querySelector('h2');
      const count = heading.querySelector('span') || node('span', 'library-count');
      count.textContent = data.librarySummary?.watching ?? data.returning.length;
      if (!count.isConnected) heading.append(count);
    } else if (id === 'watchlist') {
      for (const [index, card] of [...shelf.lastElementChild.children].entries()) {
        const movie = items[id][index];
        const badge = card.querySelector('.watch-availability') || node('span', 'watch-availability');
        badge.textContent = availability(movie);
        if (!badge.isConnected) card.querySelector('.poster').append(badge);
      }
    }
  }
}

function availability(movie) {
  return movie.hasLocalFile ? 'No PC' : movie.canPlay ? 'Online' : movie.isOnline ? 'Na origem' : 'Arquivo ausente';
}

async function toggleWatchlist(movie) {
  try {
    await transferAction('space-watch', movie.id, movie.inWatchlist ? 'remove' : 'add');
    await refresh(false, true);
  } catch (error) { $('#status').textContent = error.message; }
}

async function editPersonalRows(watch) {
  const view = smartDialog(watch ? 'Quero assistir' : 'Personalizar início', watch ? 'list' : 'settings');
  view.dialog.classList.add('space-dialog');
  try {
    const data = await transferAction(watch ? 'space-read' : 'space-layout');
    if (!view.dialog.open) return;
    const entries = watch ? data.watchlist : data.rows;
    if (!entries.length) {
      view.body.append(node('p','meta','Clique com o botão direito em uma capa e escolha “Quero assistir” para guardar o título neste perfil.'));
      return;
    }
    const list = node('ol', 'space-list');
    const save = button('Salvar alterações','primary', async () => {
      save.disabled = true;
      try {
        await smartCall(watch ? 'space-order' : 'space-rows', data.viewer, watch ? entries.map(m => m.id) : entries);
        view.dialog.close();
        await refresh(false,true);
      } catch (error) { view.status.textContent = error.message; save.disabled = false; }
    });
    save.disabled = true;
    let page = 0;
    const size = 40;
    const pages = node('div','actions');
    const previous = button('Anterior','secondary',() => {page--; draw();});
    const following = button('Próxima','secondary',() => {page++; draw();});
    const indicator = node('small','meta');
    if (entries.length > size) pages.append(previous,indicator,following);
    else pages.hidden = true;
    function draw(focus, delta) {
      if (focus != null) page = Math.floor(focus / size);
      const start = page * size;
      previous.disabled = !page;
      following.disabled = start + size >= entries.length;
      indicator.textContent = (page + 1) + ' de ' + Math.ceil(entries.length / size);
      list.replaceChildren();
      entries.slice(start,start + size).forEach((entry,index) => {
        const i = start + index;
        const row = node('li');
        if (watch) {
          const open = button(entry.title, 'secondary space-title', () => { view.dialog.close(); showDetails(entry); });
          open.append(node('small','', [entry.year,availability(entry)].filter(Boolean).join(' · ')));
          row.append(open);
        } else {
          const label = node('label'), toggle = node('input');
          toggle.type = 'checkbox';
          toggle.checked = entry.visible;
          toggle.onchange = () => { entry.visible = toggle.checked; save.disabled = false; };
          label.append(toggle, node('span','',homeLabels[entry.id]));
          row.append(label);
        }
        for (const step of [-1,1]) {
          const move = button(step < 0 ? '↑' : '↓', 'secondary space-move', () => {
            const target = i + step;
            entries.splice(target, 0, ...entries.splice(i, 1));
            save.disabled = false;
            draw(target, step);
          });
          move.setAttribute('aria-label',(step < 0 ? 'Subir ' : 'Descer ') + (entry.title || homeLabels[entry.id]));
          move.disabled = !entries[i + step];
          row.append(move);
        }
        list.append(row);
      });
      if (focus != null) {
        const row = list.children[focus - start];
        const desired = row.children[delta < 0 ? 1 : 2];
        (desired.disabled ? row.querySelector('.space-move:enabled') : desired)?.focus();
      }
    }
    draw();
    const help = watch ? 'Os primeiros 16 títulos aparecem no início. Use as setas para mudar a ordem.' :
      'Escolha as fileiras e a ordem deste perfil. Fileiras vazias ficam ocultas até terem títulos.';
    view.body.append(node('p','meta',help),list,pages,save);
  } catch (error) { view.status.textContent = error.message; }
}

for (const control of document.querySelectorAll('.reconnect-videos')) control.onclick = () => {
  const view = smartDialog('Reconectar vídeos','folder');
  view.dialog.classList.add('space-dialog');
  const results = node('div','reconnect-results');
  const search = button('Escolher pasta','secondary', async () => {
    search.disabled = true;
    results.replaceChildren();
    view.status.textContent = 'Procurando vídeos ausentes…';
    try {
      const plan = await transferAction('reconnect-find');
      if (!plan || !view.dialog.open) { view.status.textContent=''; return; }
      view.status.textContent = plan.errors ? 'Algumas pastas não puderam ser lidas.' : '';
      results.append(node('strong','',plan.files.length + ' de ' + plan.missing + ' arquivos ausentes encontrados'));
      if (!plan.files.length) return;
      const list = node('ul','space-list');
      for (const file of plan.files) {
        const item = node('li');
        item.append(node('strong','',file.name),node('small','',file.from),node('small','','→ ' + file.to));
        list.append(item);
      }
      const apply = button('Confirmar vínculos','primary', async () => {
        apply.disabled = search.disabled = true;
        try {
          const result = await transferAction('reconnect-apply',plan.id);
          results.replaceChildren();
          view.status.textContent = 'Vídeos reconectados · ' + result.count;
          await refresh(false,true);
        } catch (error) { view.status.textContent = error.message; }
        finally { search.disabled = false; }
      });
      results.append(list, apply);
    } catch (error) { view.status.textContent = error.message; }
    finally { search.disabled = false; }
  });
  view.body.append(node('p','meta','Escolha a nova pasta antes de adicioná-la à biblioteca. Confira os caminhos antes de confirmar. Só aparecem arquivos com nome e tamanho iguais, sem duplicatas. Os vídeos ficam no lugar.'),search,results);
};
