async function openMovieEditor(id, trigger) {
  if ($('#movie-editor')) return;
  const details = $('#details');
  const wasInDetails = details.open;
  const wasEpisode = details.dataset.episode === 'true';
  const view = smartDialog('Editar detalhes');
  const dialog = view.dialog;
  dialog.id = 'movie-editor';
  dialog.setAttribute('aria-label', 'Editar detalhes do título');
  view.status.textContent = 'Carregando detalhes…';
  let session, previewUrl, draftCover = {}, busy = false, saved = false;
  const action = (name, values = {}) =>
    transferAction('movie-edit-' + name, id, JSON.stringify({ session, ...values }));
  dialog.addEventListener('close', () => {
    if (previewUrl) URL.revokeObjectURL(previewUrl);
    if (session && !saved) action('close').catch(() => {});
    if (trigger?.isConnected) trigger.focus({ preventScroll: true });
  });
  dialog.addEventListener('cancel', event => { if (busy) event.preventDefault(); });
  try {
    const data = await action('read');
    session = data.session;
    if (!dialog.open) {
      action('close').catch(() => {});
      return;
    }
    view.status.textContent = '';
    dialog.querySelector('.settings-heading').firstElementChild.append(node('small', 'editor-current-title', data.fields.title));
    const close = dialog.querySelector('.settings-heading button');
    const form = node('form', 'movie-editor-form');
    const layout = node('div', 'movie-editor-layout');
    const art = node('aside', 'movie-editor-cover');
    const fields = node('div', 'movie-editor-fields');
    layout.append(art, fields);
    form.append(layout);
    view.body.append(form);

    function group(label) {
      const section = node('fieldset', 'movie-editor-group');
      section.append(node('legend', '', label));
      fields.append(section);
      return section;
    }
    function field(parent, name, label, options = {}) {
      const wrap = node('label', 'smart-field', label);
      const input = node(options.tag || 'input');
      input.name = name;
      input.value = data.fields[name] ?? '';
      if (options.type) input.type = options.type;
      if (options.maxLength) input.maxLength = options.maxLength;
      wrap.append(input);
      parent.append(wrap);
      return input;
    }

    const identity = group('Ficha');
    const title = field(identity, 'title', 'Título');
    title.required = true;
    const metadata = node('div', 'movie-editor-metadata');
    field(metadata, 'year', 'Ano').inputMode = 'numeric';
    field(metadata, 'genre', 'Gênero');
    identity.append(metadata);
    const synopsis = field(identity, 'synopsis', 'Sinopse personalizada', { tag: 'textarea', maxLength: 3000 });
    synopsis.rows = 4;

    const links = group('Links');
    field(links, 'trailer', 'Trailer no YouTube', { type: 'url', maxLength: 512 }).placeholder = 'https://www.youtube.com/watch?v=…';
    field(links, 'tmdb', 'Ficha no TMDB', { type: 'url', maxLength: 512 }).placeholder = 'https://www.themoviedb.org/…';

    const personal = group('Minha coleção');
    field(personal, 'notes', 'Anotações', { tag: 'textarea' }).rows = 3;
    const personalControls = node('div', 'movie-editor-personal');
    const rating = field(personalControls, 'rating', 'Avaliação', { tag: 'select' });
    for (let value = 0; value <= 5; value++) {
      const option = node('option', '', value ? value + ' de 5 estrelas' : 'Sem avaliação');
      option.value = value;
      rating.append(option);
    }
    rating.value = data.fields.rating;
    const flags = node('div', 'movie-editor-flags');
    for (const [name, label] of [['watched', 'Já assisti'], ['favorite', 'Favorito']]) {
      const wrap = node('label');
      const input = node('input');
      input.type = 'checkbox';
      input.name = name;
      input.checked = data.fields[name];
      wrap.append(input, node('span', '', label));
      flags.append(wrap);
    }
    personalControls.append(flags);
    personal.append(personalControls);

    const frame = node('div', 'movie-editor-poster', data.fields.title[0]?.toUpperCase() || 'C');
    if (data.movie.hasCover) {
      const cover = node('img');
      cover.alt = 'Capa atual';
      cover.dataset.cover = coverRequest(data.movie, false);
      frame.append(cover);
      loadImage(cover);
    }
    const source = node('a', 'detail-source', 'Fonte na Wikipédia ↗');
    source.target = '_blank';
    source.rel = 'noopener noreferrer';
    function credit(url) {
      source.hidden = !url;
      if (url) source.href = url;
      else source.removeAttribute('href');
    }
    credit(data.coverSource);
    const coverStatus = node('p', 'meta movie-editor-cover-status');
    coverStatus.setAttribute('role', 'status');
    function setCover(blob, selection, page) {
      if (previewUrl) URL.revokeObjectURL(previewUrl);
      previewUrl = URL.createObjectURL(blob);
      const image = node('img');
      image.alt = 'Prévia da nova capa';
      image.src = previewUrl;
      frame.replaceChildren(image);
      draftCover = selection;
      credit(page);
      coverStatus.textContent = 'Nova capa selecionada';
    }
    const file = node('input');
    file.type = 'file';
    file.accept = 'image/jpeg,image/png,image/bmp,image/webp,.bmp';
    file.hidden = true;
    const pick = button('Escolher imagem do PC', 'secondary', () => file.click());
    const finder = node('details', 'movie-editor-finder');
    finder.append(node('summary', '', 'Buscar na Wikipédia'));
    const lookup = node('input');
    lookup.type = 'search';
    lookup.setAttribute('aria-label', 'Título para buscar capa');
    lookup.maxLength = 400;
    const results = node('div', 'movie-editor-results');
    const search = button('Buscar capa', 'secondary', async () => {
      const query = lookup.value.trim() || title.value.trim();
      search.disabled = true;
      results.replaceChildren();
      coverStatus.textContent = 'Buscando capas…';
      try {
        const candidates = await action('search', { title: query, year: form.elements.year.value });
        if (!dialog.open) return;
        coverStatus.textContent = candidates.length ? 'Escolha um resultado para ver a prévia.' : 'Nenhuma capa encontrada.';
        for (const candidate of candidates) {
          const choose = button(candidate.title, 'secondary', async () => {
            toggleCoverControls(true);
            coverStatus.textContent = 'Carregando prévia…';
            try {
              const result = await action('preview', { index: candidate.index });
              if (!dialog.open) return;
              const bytes = Uint8Array.from(atob(result.bytes), char => char.charCodeAt(0));
              setCover(new Blob([bytes], { type: result.type }), { coverToken: result.token }, result.source);
            } catch (error) { coverStatus.textContent = error.message; }
            finally { toggleCoverControls(false); }
          });
          results.append(choose);
        }
      } catch (error) { coverStatus.textContent = error.message; }
      finally { search.disabled = false; }
    });
    lookup.addEventListener('keydown', event => {
      if (event.key === 'Enter') { event.preventDefault(); search.click(); }
    });
    finder.addEventListener('toggle', () => {
      if (finder.open && !lookup.value) lookup.value = data.movie.seriesTitle || title.value;
    });
    finder.append(lookup, search, results);
    function toggleCoverControls(disabled) {
      for (const control of [pick, search, save, ...results.querySelectorAll('button')]) control.disabled = disabled;
    }
    file.onchange = async () => {
      const image = file.files[0];
      file.value = '';
      if (!image) return;
      toggleCoverControls(true);
      try {
        const { blob, payload } = await prepareEditorCover(image);
        if (dialog.open) setCover(blob, { localCover: payload }, '');
      } catch (error) { coverStatus.textContent = error.message; }
      finally { toggleCoverControls(false); }
    };
    art.append(node('h3', '', 'Capa'), frame, source, file, pick, finder, coverStatus);
    if (data.hasFile) art.append(button('Mostrar vídeo no Explorer', 'secondary',
      () => action('reveal').catch(error => view.status.textContent = error.message)));

    const footer = node('footer', 'movie-editor-footer');
    const save = button('Salvar alterações', 'primary', () => {});
    save.type = 'submit';
    const cancel = button('Cancelar', 'secondary', () => dialog.close());
    footer.append(view.status, cancel, save);
    form.append(footer);
    form.addEventListener('input', () => { if (!busy) view.status.textContent = ''; });
    form.onsubmit = async event => {
      event.preventDefault();
      if (busy || save.disabled) return;
      busy = true;
      close.disabled = cancel.disabled = true;
      toggleCoverControls(true);
      view.status.textContent = 'Salvando…';
      try {
        const values = new FormData(form);
        const edits = Object.fromEntries(values);
        edits.rating = Number(edits.rating);
        edits.watched = values.has('watched');
        edits.favorite = values.has('favorite');
        const response = await request('/api/movie-editor/save', {
          method: 'POST', headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ name: 'movie-edit-save', id, address: JSON.stringify({ session, fields: edits, ...draftCover }) })
        });
        const updated = await response.json();
        saved = true;
        dialog.close();
        if (wasInDetails && details.open) showDetails(updated, wasEpisode);
        await refresh(false, true);
        $('#status').textContent = 'Detalhes salvos.';
      } catch (error) { view.status.textContent = error.message; }
      finally {
        busy = false;
        close.disabled = cancel.disabled = false;
        toggleCoverControls(false);
      }
    };
  } catch (error) { view.status.textContent = error.message; }
}

async function prepareEditorCover(file) {
  if (file.size > 20 * 1024 * 1024) throw new Error('Escolha uma imagem de até 20 MB.');
  let image;
  try { image = await createImageBitmap(file); }
  catch { throw new Error('Escolha uma imagem JPG, PNG, BMP ou WebP válida.'); }
  const canvas = document.createElement('canvas');
  const scale = Math.min(1, 1200 / Math.max(image.width, image.height));
  canvas.width = Math.max(1, Math.round(image.width * scale));
  canvas.height = Math.max(1, Math.round(image.height * scale));
  try {
    const context = canvas.getContext('2d', { alpha: false });
    context.fillStyle = '#161a29';
    context.fillRect(0, 0, canvas.width, canvas.height);
    context.drawImage(image, 0, 0, canvas.width, canvas.height);
  } finally { image.close(); }
  const payload = canvas.toDataURL('image/jpeg', .86).split(',')[1];
  if (!payload || payload.length > 1398104) throw new Error('A imagem ficou grande demais. Escolha outra capa.');
  const bytes = Uint8Array.from(atob(payload), char => char.charCodeAt(0));
  return { blob: new Blob([bytes], { type: 'image/jpeg' }), payload };
}
