const transferCards = new Map();
let transferFilter = 'all';
let transferRequest;
let transferRefreshQueued = false;

async function transferAction(name, id, address, downloadFolder) {
  const response = await request(name === 'space-order' ? '/api/watchlist/order' : '/api/action', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ name, id, address, downloadFolder })
  });
  if (response.status === 204) return null;
  const result = await response.json();
  if (name === 'play' || name === 'torrent-play') window.CinevoDesktopPlayer?.present(result);
  return result;
}

function storageSize(value) {
  const sizes = ['B', 'KiB', 'MiB', 'GiB', 'TiB'];
  const bytes = Math.max(0, value || 0);
  const unit = bytes ? Math.min(4, Math.floor(Math.log(bytes) / Math.log(1024))) : 0;
  return (bytes / 1024 ** unit).toLocaleString('pt-BR', { maximumFractionDigits: unit ? 1 : 0 }) + ' ' + sizes[unit];
}

function timeLeft(seconds) {
  if (!Number.isFinite(seconds) || seconds < 0 || seconds >= 8640000) return 'Sem estimativa';
  if (seconds >= 86400) return Math.floor(seconds / 86400) + ' d ' + Math.floor(seconds % 86400 / 3600) + ' h';
  if (seconds >= 3600) return Math.floor(seconds / 3600) + ' h ' + Math.floor(seconds % 3600 / 60) + ' min';
  if (seconds >= 60) return Math.floor(seconds / 60) + ' min ' + seconds % 60 + ' s';
  return seconds + ' s';
}

function transferState(item) {
  const state = item.state || '';
  if (['error', 'missingFiles', 'unknown'].includes(state)) return ['Erro na transferência', 'error'];
  if (/checking|allocating|moving/i.test(state)) return ['Verificando arquivos', 'wait'];
  if (item.progress >= 1) return [/(upload|seed|UP$)/i.test(state) && !/^(stopped|paused)/.test(state) ? 'Concluído · compartilhando' : 'Concluído', 'done'];
  if (/^(paused|stopped)/.test(state)) return ['Pausado', 'paused'];
  if (/meta/i.test(state)) return ['Buscando dados do torrent', 'wait'];
  if (/queued/i.test(state)) return ['Na fila', 'wait'];
  if (/stalled/i.test(state)) return ['Aguardando pares', 'wait'];
  return ['Baixando', 'active'];
}

function setText(element, value) {
  if (element.textContent !== value) element.textContent = value;
}


function transferMonitor() {
  // Keep only recent samples while the Downloads page is being observed.
  let samples = [], lastChange, start, engine;
  return (item, external, now = performance.now()) => {
    const [label, mode] = transferState(item);
    const bytes = item.completed || 0;
    const previous = samples.at(-1);
    const active = mode === 'active' || /stalled/i.test(item.state);
    if (!active || engine !== external || !previous || bytes < previous.bytes || now - previous.now > 6000) {
      samples = [];
      engine = external;
      lastChange = null;
      start = now;
    }
    if (!active) return mode === 'done' ? [] : [item.scheduled ? 'Aguardando o horário programado' :
      /queued/i.test(item.state) ? 'Aguardando vaga na fila' : label];
    if (samples.length && bytes > previous.bytes) lastChange = now;
    samples.push({now, bytes});
    while (samples.length > 1 && (samples[0].now < now - 30000 || samples.length > 40)) samples.shift();
    const seconds = (now - samples[0].now) / 1000;
    const rate = seconds >= 1 ? Math.round((bytes - samples[0].bytes) / seconds) : null;
    const elapsed = Math.floor((now - (lastChange ?? start)) / 1000);
    const status = item.seeds === 0 && item.leechers === 0 ? 'Buscando pares' :
      elapsed >= 10 ? 'Aguardando dados' : item.seeds > 0 ? item.seeds + (item.seeds === 1 ? ' fonte completa' : ' fontes completas') :
      item.seeds === 0 ? 'Sem fonte completa conectada' : label;
    return [status,rate === null ? 'Medindo velocidade…' : 'Média (' + Math.round(seconds) + ' s) · ' + storageSize(rate) + '/s',
      lastChange === null ? (elapsed ? 'Sem avanço há ' + timeLeft(elapsed) : 'Iniciando leitura') :
      elapsed === 0 ? 'Dados recebidos agora' : 'Último avanço há ' + timeLeft(elapsed)];
  };
}

function createTransferCard(hash) {
  const card = node('article', 'transfer-card');
  card.dataset.hash = hash;
  card.setAttribute('aria-labelledby', 'transfer-title-' + hash);
  const artwork = node('div', 'transfer-art');
  const fallback = node('span', 'surface-emblem transfer-art-fallback');
  fallback.dataset.icon = 'download';
  fallback.setAttribute('aria-hidden', 'true');
  artwork.append(fallback);
  let coverKey = '', mode;

  const title = node('h2'), badge = node('span', 'transfer-badge'), fileName = node('p', 'transfer-filename');
  title.id = 'transfer-title-' + hash;
  const header = node('div', 'transfer-card-header');
  header.append(title, badge);
  const track = node('div', 'transfer-track'), fill = node('span');
  track.setAttribute('role', 'progressbar');
  track.setAttribute('aria-label', 'Progresso do download');
  track.setAttribute('aria-valuemin', '0');
  track.setAttribute('aria-valuemax', '100');
  track.append(fill);
  const percent = node('strong'), bytes = node('span'), speed = node('span'), eta = node('span'), peers = node('span');
  const facts = node('div', 'transfer-facts');
  facts.append(percent, bytes, speed, eta, peers);
  const note = node('p', 'transfer-note');
  const body = node('div', 'transfer-body');
  body.append(header, fileName, track, facts, note);

  const control = button('', 'primary', event => actOnTransfer(control.dataset.action, hash, event.currentTarget));
  const diagnose = button('', 'secondary', () => diagnoseTransfer(hash));
  diagnose.dataset.icon = 'info';
  diagnose.title = 'Diagnóstico';
  diagnose.setAttribute('aria-label', 'Diagnóstico do download');
  const extra = node('details', 'menu transfer-menu'), toggle = node('summary'), menu = node('div');
  toggle.dataset.icon = 'more';
  toggle.title = 'Mais ações';
  toggle.setAttribute('aria-label', 'Mais ações para este download');
  extra.append(toggle, menu);
  const entry = (label, run) => button(label, 'secondary', event => { extra.open = false; return run(event.currentTarget); });
  const first = entry('Baixar primeiro', async () => {
    try { await smartCall('smart-torrent-priority', hash, { direction: 'topPrio' }); refreshTransfers(true); }
    catch (error) { setText($('#torrent-message'), error.message); }
  });
  const reannounce = entry('Buscar pares novamente', trigger => actOnTransfer('torrent-reannounce', hash, trigger));
  menu.append(first, entry('Arquivos e agendamento', () => organizeTorrent(hash)), reannounce,
    entry('Remover da fila', () => confirmRemoval('Remover transferência?', title.textContent + ' sai da fila. Os arquivos ficam no PC.',
      async () => { await transferAction('torrent-remove', hash); refreshTransfers(true); })));
  const actions = node('div', 'transfer-actions');
  actions.append(control, diagnose, extra);
  card.append(artwork, body, actions);

  const monitor = transferMonitor();
  const show = (element, value) => { setText(element, value); element.hidden = !value; };
  return { card, update(item, external) {
    const readings = monitor(item, external), [label, color] = transferState(item);
    const progress = Math.max(0, Math.min(100, (item.progress || 0) * 100)), value = Math.floor(progress * 10) / 10;
    const done = color === 'done';
    Object.assign(card.dataset, { name: item.movie?.title || item.name || hash, progress, speed: item.speed || 0, priority: item.priority || 0, status: color });
    setText(title, card.dataset.name);
    show(fileName, item.name && item.name !== card.dataset.name ? item.name : '');
    const nextCover = item.movie?.hasCover ? item.movie.id + '|' + item.movie.coverVersion : '';
    if (nextCover !== coverKey) {
      coverKey = nextCover;
      const old = artwork.querySelector('img');
      if (old) imageObserver.unobserve(old);
      artwork.replaceChildren();
      if (nextCover) {
        const image = poster(item.movie);
        image.alt = 'Capa de ' + item.movie.title;
        artwork.append(image);
        imageObserver.observe(image);
      } else artwork.append(fallback);
    }
    setText(badge, label);
    badge.dataset.status = color;
    fill.style.width = value + '%';
    track.setAttribute('aria-valuenow', value);
    track.hidden = done;
    show(percent, done ? '' : value.toLocaleString('pt-BR', { maximumFractionDigits: 1 }) + '%');
    show(bytes, done ? storageSize(item.size || item.completed) : item.size > 0 ? storageSize(item.completed) + ' de ' + storageSize(item.size) : '');
    show(speed, !done && item.speed > 0 ? storageSize(item.speed) + '/s' : '');
    show(eta, !done && item.speed > 0 && item.eta > 0 && item.eta < 8640000 ? 'Faltam ' + timeLeft(item.eta) : '');
    const connected = item.seeds >= 0 && item.leechers >= 0 ? item.seeds + item.leechers : 0;
    show(peers, !done && connected ? connected.toLocaleString('pt-BR') + (connected === 1 ? ' par conectado' : ' pares conectados') : '');
    const active = color === 'active' || /stalled/i.test(item.state || '');
    show(note, item.scheduled ? 'Programado para ' + new Date(item.scheduled).toLocaleString('pt-BR') :
      item.fallback || (color === 'error' ? 'Abra o diagnóstico para conferir a pasta, o espaço livre e as permissões.' :
      active && !done && !(item.speed > 0) ? [readings[0], readings[2]].filter(Boolean).join('. ') :
      /queued/i.test(item.state || '') && item.priority > 0 ? 'Posição ' + item.priority + ' na fila' : ''));
    first.hidden = done;
    reannounce.hidden = !(/meta|stalledDL/i.test(item.state || '') && color === 'wait');
    const nextMode = done ? 'torrent-files' : color === 'paused' ? 'torrent-resume' : 'torrent-pause';
    if (mode !== nextMode) {
      mode = control.dataset.action = nextMode;
      control.dataset.icon = mode === 'torrent-pause' ? 'pause' : 'play';
      control.classList.toggle('primary', mode !== 'torrent-pause');
      control.classList.toggle('secondary', mode === 'torrent-pause');
      setText(control, mode === 'torrent-files' ? 'Assistir' : mode === 'torrent-resume' ? 'Retomar' : 'Pausar');
    }
    control.hidden = color === 'error' || /checking|moving|allocating/i.test(item.state || '');
  } };
}

// Visão geral: velocidade medida enquanto a tela está aberta e ações para a fila inteira.
const transferOverview = (() => {
  const root = $('#torrent-summary'), samples = [];
  const speed = node('strong', 'overview-speed'), text = node('p', 'overview-text'), numbers = node('div', 'overview-numbers');
  numbers.append(speed, text);
  const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  svg.setAttribute('viewBox', '0 0 600 90');
  svg.setAttribute('preserveAspectRatio', 'none');
  svg.setAttribute('aria-hidden', 'true');
  svg.classList.add('overview-graph');
  const [area, line] = ['area', 'line'].map(name => {
    const path = document.createElementNS(svg.namespaceURI, 'path');
    path.classList.add('overview-' + name);
    svg.append(path);
    return path;
  });
  let list = [], last = 0;
  const every = async (name, items, trigger) => {
    trigger.disabled = true;
    setText($('#torrent-message'), '');
    const failed = [];
    for (const item of items) try { await transferAction(name, item.hash); } catch (error) { failed.push(error.message); }
    trigger.disabled = false;
    if (failed.length) setText($('#torrent-message'), failed.length + ' de ' + items.length + ' não responderam: ' + failed[0]);
    refreshTransfers(true);
  };
  const running = () => list.filter(item => ['active', 'wait'].includes(transferState(item)[1]) && !/checking|moving|allocating/i.test(item.state || ''));
  const paused = () => list.filter(item => transferState(item)[1] === 'paused' && !item.scheduled);
  const finished = () => list.filter(item => transferState(item)[1] === 'done');
  const pauseAll = button('Pausar todos', 'secondary', event => every('torrent-pause', running(), event.currentTarget));
  const resumeAll = button('Retomar todos', 'secondary', event => every('torrent-resume', paused(), event.currentTarget));
  const clear = button('Limpar concluídos', 'secondary', event => {
    const trigger = event.currentTarget, items = finished();
    confirmRemoval('Limpar concluídos?', items.length + (items.length === 1 ? ' download sai' : ' downloads saem') + ' da fila. Os arquivos ficam no PC.',
      () => every('torrent-remove', items, trigger));
  });
  pauseAll.dataset.icon = 'pause';
  resumeAll.dataset.icon = 'play';
  const actions = node('div', 'overview-actions');
  actions.append(pauseAll, resumeAll, clear);
  root.append(numbers, svg, actions);
  return next => {
    list = next;
    const now = performance.now(), total = list.reduce((sum, item) => sum + Math.max(0, item.speed || 0), 0);
    if (now - last > 6000) samples.length = 0;
    last = now;
    samples.push(total);
    if (samples.length > 80) samples.shift();
    const top = Math.max(...samples, 1) * 1.15, step = 600 / 79, from = 600 - (samples.length - 1) * step;
    const points = samples.map((value, index) => (from + index * step).toFixed(1) + ' ' + (88 - value / top * 84).toFixed(1));
    line.setAttribute('d', 'M' + points.join('L'));
    area.setAttribute('d', 'M' + from.toFixed(1) + ' 90L' + points.join('L') + 'L600 90Z');
    const active = list.filter(item => transferState(item)[1] === 'active');
    const left = active.reduce((sum, item) => sum + Math.max(0, (item.size || 0) - (item.completed || 0)), 0);
    setText(speed, storageSize(total) + '/s');
    setText(text, !active.length ? 'Nenhum download em andamento' :
      active.length + (active.length === 1 ? ' download em andamento, ' : ' downloads em andamento, ') + storageSize(left) + ' restantes');
    pauseAll.hidden = !running().length;
    resumeAll.hidden = !paused().length;
    clear.hidden = !finished().length;
  };
})();

function renderTransfers(data) {
  const list = data.transfers || [];
  $('#torrent-open').hidden = !data.external;
  setText($('#torrent-engine-label'), data.external ? 'Fila do qBittorrent neste PC.' :
    data.background ? 'Downloads integrados · segundo plano ativado' : 'Downloads integrados neste PC.');
  $('#torrent-connection').hidden = data.configured;
  setText($('#torrent-connection'), data.configured ? '' : data.error || 'Configure a Interface Web do qBittorrent para usar a fila externa.');
  setText($('#torrent-configure'), 'Configurar downloads');
  $('#torrent-form').hidden = !data.configured;
  $('#torrent-empty').hidden = !data.configured || list.length > 0;
  $('#torrent-summary').hidden = !data.configured || !list.length;
  $('.transfer-toolbar').hidden = $('#transfer-filters').hidden = !list.length;
  if (list.length) transferOverview(list);
  const rows = $('#torrent-rows');
  const focused=rows.contains(document.activeElement)?document.activeElement:null;
  const current = new Set();
  for (const item of list) {
    if (current.has(item.hash)) continue;
    const index = current.size;
    current.add(item.hash);
    if (!transferCards.has(item.hash)) transferCards.set(item.hash, createTransferCard(item.hash));
    const entry = transferCards.get(item.hash);
    entry.update(item, data.external);
    if (rows.children[index] !== entry.card) rows.insertBefore(entry.card, rows.children[index] || null);
  }
  for (const [hash, entry] of transferCards) {
    if (current.has(hash)) continue;
    entry.card.remove();
    transferCards.delete(hash);
  }
  applyTransferFilter();if(focused?.isConnected&&document.activeElement===document.body)focused.focus({preventScroll:true});
  if (!list.length) setText($('#torrent-empty'), 'A fila está vazia. Cole um link magnet acima para começar um download.');
  readMagnetField();
  const awaited = magnetAwaiting && list.find(item => item.hash.toLowerCase() === magnetAwaiting && item.size > 0);
  if (awaited && !document.querySelector('dialog[open]')) { magnetAwaiting = ''; organizeTorrent(awaited.hash); }
  rows.classList.remove('stale-transfers');
}

function applyTransferFilter() {
  let visible = 0;const search=($('#transfer-search')?.value||'').trim().toLocaleLowerCase();
  for (const { card } of transferCards.values()) {
    card.hidden=(transferFilter!=='all'&&card.dataset.status!==transferFilter)||!!search&&!card.dataset.name.toLocaleLowerCase().includes(search);
    if (!card.hidden) visible++;
  }
  for (const filter of document.querySelectorAll('[data-transfer-filter]'))
    {filter.setAttribute('aria-pressed',filter.dataset.transferFilter===transferFilter);if(!filter.dataset.label)filter.dataset.label=filter.textContent;const count=[...transferCards.values()].filter(({card})=>filter.dataset.transferFilter==='all'||card.dataset.status===filter.dataset.transferFilter).length;filter.replaceChildren(node('span','',filter.dataset.label),node('small','',String(count)));}
  const order=$('#transfer-sort')?.value||'queue',rows=$('#torrent-rows'),focused=rows.contains(document.activeElement)?document.activeElement:null;const ordered=[...transferCards.values()].sort((a,b)=>order==='name'?a.card.dataset.name.localeCompare(b.card.dataset.name,'pt-BR'):order==='progress'?Number(b.card.dataset.progress)-Number(a.card.dataset.progress):order==='speed'?Number(b.card.dataset.speed)-Number(a.card.dataset.speed):Number(a.card.dataset.priority||999999)-Number(b.card.dataset.priority||999999));for(const [index,item] of ordered.entries())if(rows.children[index]!==item.card)rows.insertBefore(item.card,rows.children[index]||null);if(focused?.isConnected&&document.activeElement===document.body)focused.focus({preventScroll:true});
  if (transferCards.size) {
    $('#torrent-empty').hidden = visible > 0;
    $('#torrent-empty').textContent = 'Nenhum download neste filtro.';
  }
}

async function diagnoseTransfer(hash) {
  const dialog = $('#diagnostic-dialog');
  if (!dialog.open) dialog.showModal();
  const result = $('#diagnostic-result');
  result.replaceChildren(node('p', '', 'Consultando a transferência…'));
  try {
    const data = await transferAction('torrent-diagnose', hash);
    const label = transferState({ state: data.state, progress: data.progress })[0];
    const explanation = /meta/i.test(data.state) ? 'Aguardando receber os metadados do torrent de um par acessível.' :
      /^(paused|stopped)/i.test(data.state) ? 'A transferência está pausada. Use Retomar para continuar.' :
      /queued/i.test(data.state) ? 'Aguardando uma vaga na fila.' :
      /stalledDL/i.test(data.state) ? 'O download está ativo, mas ainda não conseguiu transferir dados dos pares.' :
      /error|missingFiles/i.test(data.state) ? 'Confira a pasta de destino, o espaço livre e as permissões.' :
      data.progress >= 1 ? 'O download foi concluído.' : 'A transferência está em andamento.';
    result.replaceChildren(node('h3', '', label), node('p', '', explanation),
      node('p', '', 'Semeadores conectados: ' + Math.max(0, data.seeds) + ' · Outros pares: ' + Math.max(0, data.leechers)),
      node('p', '', 'Rede: ' + ({ connected: 'conectada', listening: 'porta local ativa', firewalled: 'conexões de entrada limitadas', disconnected: 'desconectada' }[data.connection] || data.connection) +
        (data.dht >= 0 ? ' · Nós DHT: ' + data.dht : '')));
    if (!data.seeds && !data.leechers) result.append(node('p', '', 'Nenhum par conectado agora. Você pode buscar pares novamente ou consultar outra fonte do filme.'));
    result.append(node('h3', '', 'Trackers'));
    for (const tracker of data.trackers) {
      const section = node('section', 'settings-card');
      section.append(node('strong', '', tracker.name), node('p', '',
        (['Desativado', 'Ainda não consultado', 'Respondendo', 'Atualizando', 'Falhou'][tracker.status] || 'Estado desconhecido') +
        (tracker.seeds >= 0 ? ' · ' + tracker.seeds + ' semeadores informados' : '')));
      if (tracker.message) section.append(node('p', '', tracker.message));
      result.append(section);
    }
  } catch (error) { result.replaceChildren(node('p', '', error.message)); }
}
$('#diagnostic-close').onclick = () => $('#diagnostic-dialog').close();
for (const filter of document.querySelectorAll('[data-transfer-filter]')) filter.onclick = () => {
  transferFilter = filter.dataset.transferFilter;
  applyTransferFilter();
};

async function refreshTransfers(force = false) {
  if (state.section !== 'downloads' || (document.hidden && !force)) return;
  if (transferRequest) { if (force) transferRefreshQueued = true; return; }
  transferRequest = transferAction('torrent-list');
  try {
    const data = await transferRequest;
    if (state.section === 'downloads') renderTransfers(data);
  } catch (error) {
    $('#torrent-connection').hidden = false;
    setText($('#torrent-connection'), error.message);
    $('#torrent-rows').classList.add('stale-transfers');
    $('#torrent-summary').hidden = $('#torrent-empty').hidden = true;
  } finally {
    transferRequest = null;
    if (transferRefreshQueued) { transferRefreshQueued = false; refreshTransfers(true); }
  }
}

async function actOnTransfer(name, hash, trigger, address) {
  trigger.disabled = true;
  setText($('#torrent-message'), '');
  try {
    const result = await transferAction(name, hash, address);
    if (name === 'torrent-files') {
      if (!result.length) throw new Error('Nenhum vídeo compatível foi encontrado na pasta do torrent.');
      if (result.length === 1) {
        await transferAction('torrent-play', hash, String(result[0].index));
        return true;
      }
      const picker = $('#torrent-file-list');
      picker.replaceChildren(...result.map(file => button(file.name + ' · ' + storageSize(file.size), 'secondary',
        event => actOnTransfer('torrent-play', hash, event.currentTarget, String(file.index)))));
      $('#torrent-files').showModal();
    } else if (name === 'torrent-reannounce') {
      setText($('#torrent-message'), 'Nova busca de pares solicitada.');
    }
    refreshTransfers(true);
    return true;
  } catch (error) {
    if ($('#torrent-files').open) $('#torrent-files').close();
    setText($('#torrent-message'), error.message);
    return false;
  } finally { trigger.disabled = false; }
}

$('#torrent-open').onclick = event => actOnTransfer('torrent-open', null, event.currentTarget);
$('#torrent-configure').onclick = () => openSettings('connection');
$('#close-torrent-files').onclick = () => $('#torrent-files').close();
const magnetFolder = folderPicker();
$('#magnet-options').append(magnetFolder.element);

// O link é lido aqui antes de ir para o motor: nome, tamanho, repetidos e erros aparecem na hora.
let magnetAwaiting = '', magnetSignature = '';
function readMagnet(address) {
  const xt = address.match(/[?&]xt=urn:(?:btih:([a-f0-9]{40}|[a-z2-7]{32})|btmh:1220([a-f0-9]{64}))(?=&|$)/i);
  if (!/^magnet:\?/i.test(address) || !xt || address.length > 4096) return { address, hash: '' };
  let hash = (xt[1] || xt[2]).toLowerCase();
  if (hash.length === 32) {
    let bits = '';
    for (const letter of hash) bits += 'abcdefghijklmnopqrstuvwxyz234567'.indexOf(letter).toString(2).padStart(5, '0');
    hash = bits.match(/.{4}/g).map(group => parseInt(group, 2).toString(16)).join('');
  }
  const query = new URLSearchParams(address.slice(8)), size = Number(query.get('xl'));
  return { address, hash, name: (query.get('dn') || '').trim(), size: Number.isSafeInteger(size) && size > 0 ? size : 0, trackers: query.getAll('tr').length };
}
function readMagnetField() {
  const text = $('#torrent-magnet').value.trim(), seen = new Set();
  const links = (text ? text.split(/\s*(?=magnet:\?)|[\r\n]+/i) : []).map(part => part.trim()).filter(Boolean).slice(0, 30).map(readMagnet);
  for (const link of links) {
    link.problem = !link.hash ? 'Este não é um link magnet completo' :
      seen.has(link.hash) ? 'Link repetido' :
      [...transferCards.keys()].some(hash => hash.toLowerCase() === link.hash || link.hash.length === 64 && link.hash.startsWith(hash.toLowerCase())) ? 'Já está na fila' : '';
    if (link.hash) seen.add(link.hash);
  }
  const ready = links.filter(link => !link.problem);
  const signature = JSON.stringify(links.map(link => [link.address, link.problem]));
  if (signature === magnetSignature) return ready;
  magnetSignature = signature;
  $('#magnet-preview').hidden = !links.length;
  $('#torrent-form').classList.toggle('has-links', links.length > 0);
  $('#magnet-preview').replaceChildren(...links.map(link => {
    const row = node('li', link.problem ? 'magnet-problem' : ''), copy = node('div');
    copy.append(node('strong', '', link.hash ? link.name || 'Torrent sem nome no link' : link.address.slice(0, 90)),
      node('small', '', link.problem || [link.size ? storageSize(link.size) : 'Tamanho conhecido ao conectar',
        link.trackers ? link.trackers + (link.trackers === 1 ? ' tracker' : ' trackers') : 'busca pela rede DHT'].join(', ')));
    row.append(copy);
    if (links.length > 1) {
      const remove = button('', 'secondary', () => {
        $('#torrent-magnet').value = links.filter(other => other !== link).map(other => other.address).join('\n');
        readMagnetField();
        $('#torrent-magnet').focus();
      });
      remove.dataset.icon = 'close';
      remove.setAttribute('aria-label', 'Tirar ' + (link.name || 'este link') + ' da lista');
      row.append(remove);
    }
    return row;
  }));
  setText($('#magnet-submit'), ready.length > 1 ? 'Baixar ' + ready.length : 'Baixar');
  return ready;
}
function fillMagnetField(text) {
  const field = $('#torrent-magnet');
  field.value = [field.value.trim(), text.trim()].filter(Boolean).join('\n');
  setText($('#torrent-message'), '');
  readMagnetField();
  field.focus();
}
$('#torrent-magnet').oninput = readMagnetField;
$('#torrent-magnet').onkeydown = event => {
  if (event.key !== 'Enter' || event.shiftKey || event.isComposing) return;
  event.preventDefault();
  $('#torrent-form').requestSubmit();
};
$('#magnet-paste').onclick = async () => {
  try {
    const text = await navigator.clipboard.readText();
    if (/magnet:\?/i.test(text)) fillMagnetField(text);
    else setText($('#torrent-message'), 'A área de transferência não tem um link magnet.');
  } catch {
    $('#torrent-magnet').focus();
    setText($('#torrent-message'), 'O navegador não liberou a área de transferência. Use Ctrl+V no campo.');
  }
};
document.addEventListener('paste', event => {
  if (state.section !== 'downloads' || $('#torrent-form').hidden || document.querySelector('dialog[open]') || event.target.closest?.('input, textarea, select')) return;
  const text = event.clipboardData?.getData('text/plain') || '';
  if (/magnet:\?/i.test(text)) { event.preventDefault(); fillMagnetField(text); }
});
$('#downloads').addEventListener('dragover', event => {
  if ($('#torrent-form').hidden || ![...event.dataTransfer.types].some(type => type === 'text/plain' || type === 'text/uri-list')) return;
  event.preventDefault();
  $('#torrent-form').classList.add('dropping');
});
$('#downloads').addEventListener('dragleave', event => {
  if (!$('#downloads').contains(event.relatedTarget)) $('#torrent-form').classList.remove('dropping');
});
$('#downloads').addEventListener('drop', event => {
  $('#torrent-form').classList.remove('dropping');
  if ($('#torrent-form').hidden) return;
  const text = event.dataTransfer.getData('text/uri-list') || event.dataTransfer.getData('text/plain');
  if (!text) return;
  event.preventDefault();
  if (/magnet:\?/i.test(text)) fillMagnetField(text);
  else setText($('#torrent-message'), 'Solte aqui um link magnet.');
});
$('#torrent-form').onsubmit = async event => {
  event.preventDefault();
  const submit = $('#magnet-submit'), message = $('#torrent-message'), field = $('#torrent-magnet');
  if (submit.disabled) return;
  const links = readMagnetField(), choose = $('#torrent-choose-before')?.checked;
  if (!links.length) {
    setText(message, field.value.trim() ? 'Não há link novo para baixar.' : 'Cole um link magnet para começar.');
    field.focus();
    return;
  }
  submit.disabled = field.readOnly = true;
  setText(message, 'Adicionando à fila…');
  const failed = [], added = [];
  for (const link of links) try {
    if (choose) await smartCall('smart-metadata', null, { url: link.address, folder: magnetFolder.value || '' });
    else await transferAction('torrent-add', null, link.address, magnetFolder.value);
    added.push(link);
  } catch (error) { failed.push([link, error.message]); }
  submit.disabled = field.readOnly = false;
  field.value = failed.map(([link]) => link.address).join('\n');
  readMagnetField();
  if (choose && added.length === 1) magnetAwaiting = added[0].hash;
  setText(message, failed.length ? failed.length + (failed.length === 1 ? ' link não foi adicionado: ' : ' links não foram adicionados: ') + failed[0][1] :
    choose ? added.length === 1 ? 'Buscando a lista de arquivos. Ela abre aqui para você escolher.' : 'Buscando as listas de arquivos. Abra “Arquivos e agendamento” em cada download para escolher.' :
    added.length === 1 ? 'Download adicionado à fila.' : added.length + ' downloads adicionados à fila.');
  refreshTransfers(true);
};
$('#transfer-search').oninput=applyTransferFilter;$('#transfer-sort').onchange=applyTransferFilter;
setInterval(() => refreshTransfers(), 1500);

function sourceOptionInfo(option){
  let name='',bytes=0;try{if(option.url?.startsWith('magnet:')){const url=new URL(option.url);name=url.searchParams.get('dn')||'';bytes=Number(url.searchParams.get('xl'))||0;}}catch{}
  const label=option.label||'Download da origem',text=label+' '+name;
  const resolution=text.match(/\b(4320|2160|1440|1080|720|576|480)p\b/i)?.[0].toLowerCase()||(/\b4k\b/i.test(text)?'2160p':'');
  const size=label.match(/\b\d+(?:[.,]\d+)?\s*(?:TiB|GiB|MiB|KiB|TB|GB|MB|KB)\b/i)?.[0]||(Number.isSafeInteger(bytes)&&bytes>0?storageSize(bytes):'');
  const audio=/\bdual\b|dublado\s+e\s+legendado/i.test(text)?'Dual áudio':/\bdublado\b/i.test(text)?'Dublado':/\blegendado\b/i.test(text)?'Legendado':'';
  const format=/\bWEB[ .-]?DL\b/i.test(text)?'WEB-DL':/\bBlu[ .-]?Ray\b/i.test(text)?'Blu-ray':'';
  return {label,resolution,size,audio,format};
}
function renderSourceOption(control,option){
  const info=sourceOptionInfo(option),quality=node('span','source-quality',info.resolution||'Vídeo');quality.dataset.quality=info.resolution;
  const copy=node('span','source-copy'),meta=node('span','source-specs');
  copy.append(node('strong','',info.resolution==='2160p'?'4K Ultra HD':info.resolution==='1080p'?'Full HD':info.resolution==='720p'?'HD':info.resolution||'Qualidade não informada'));
  for(const text of [info.resolution,info.size,info.audio,info.format].filter(Boolean))meta.append(node('span','',text));if(meta.childElementCount)copy.append(meta);
  copy.append(node('small','source-original',info.label));
  const action=node('span','source-option-action'),kind=option.kind==='torrent'?'Torrent':option.kind==='file'?'Arquivo direto':option.kind==='resolve'?'Verificar origem':'Link externo';
  action.append(node('span','source-cta',option.kind==='resolve'?'Consultar ↗':option.kind==='link'?'Abrir ↗':'Baixar ↓'),node('small','source-kind',kind));
  control.setAttribute('aria-label',[info.resolution||'Qualidade não informada',info.size,info.audio,info.label,kind].filter(Boolean).join(' · '));control.append(quality,copy,action);
}
async function showSourceDownloads(movie, trigger) {
  const existing=document.querySelector('.source-dialog[open] .source-downloads');
  if (existing) {
    if(existing.dataset.movie===movie.id){existing.closest('dialog').focus();return;}existing.closest('dialog').close();
  }
  const view=smartDialog('Opções de download', 'download');view.dialog.classList.add('source-dialog');view.dialog.setAttribute('aria-label','Opções de download de '+movie.title);
  const choices=node('div','source-downloads');choices.dataset.movie=movie.id;view.body.append(choices);
  const selected=node('div','source-selected'),cover=poster(movie);if(cover){selected.append(cover);imageObserver.observe(cover);}const selectedCopy=node('div');const availability=node('p','source-availability','Consultando fontes disponíveis…');selectedCopy.append(node('p','eyebrow','ESCOLHA SUA VERSÃO'),node('strong','',movie.title),availability);selected.append(selectedCopy);view.body.prepend(selected);
  const message = node('p', 'source-message');
  choices.append(message);choices.setAttribute('aria-busy','true');
  message.setAttribute('role', 'status');
  const sourceFolder = folderPicker();
  const preferences=node('div','source-preferences');preferences.append(node('p','source-preference-label','DESTINO DO TORRENT'),sourceFolder.element);choices.append(preferences);
  const selectEpisodes=smartField(preferences,'Escolher episódios / arquivos antes de baixar',null,'checkbox');
  selectEpisodes.parentElement.classList.add('source-file-choice');
  const sourceList=node('div','source-list');choices.append(sourceList);
  trigger.disabled = true;
  try {
    const sources = await transferAction('movie-sources', movie.id);
    let found = 0,offering=0;
    for (const source of sources) {
    if(!choices.isConnected)break;
    const group = node('section', 'source-group');
    const heading=node('div','source-group-heading'),count=node('span','source-count','Consultando…');heading.append(node('h4', '', source.site || 'Origem'),count);group.append(heading);
    sourceList.append(group);const loading=node('div','source-loading');loading.setAttribute('aria-hidden','true');loading.append(node('span'),node('span'));group.append(loading);
    let options;
    try { options = await transferAction('download-options', source.id); }
    catch (error) { count.textContent='Indisponível';group.append(node('p', '', error.message)); continue; }
    finally{loading.remove();}
    if(!choices.isConnected)break;
    found += options.length;
    if(options.length)offering++;count.textContent=options.length+' '+(options.length===1?'opção':'opções');availability.textContent=found+' '+(found===1?'opção':'opções')+' em '+offering+' '+(offering===1?'fonte':'fontes');
    if (!options.length) group.append(node('p', '', 'Nenhuma opção disponível nesta origem.'));
    for (const option of options) {
      const choose=button('', 'secondary source-option', async event => {
        const selected = event.currentTarget;
        selected.disabled = true;
        let torrentSelected = option.kind === 'torrent';
        setText(message, '');
        choices.querySelector('.source-connection')?.remove();
        try {
          if (option.kind === 'resolve') setText(message, 'Consultando a liberação do download na origem…');
          const resolved = option.kind === 'resolve' ? await transferAction('download-resolve', source.id, option.url) : option;
          torrentSelected = resolved.kind === 'torrent';
          if (resolved.kind !== 'torrent') {
            await transferAction('download-source', source.id, option.url);
            return;
          }
          setText(message, 'Adicionando à fila de downloads…');
          if(selectEpisodes.checked) await smartCall('smart-metadata', source.id, {url:resolved.url,folder:sourceFolder.value||''});
          else await transferAction('torrent-add', source.id, resolved.url, sourceFolder.value);
          if (choices.isConnected) {
            view.dialog.close();if($('#details').open)$('#details').close();
            changeSection('downloads');
            setText($('#torrent-message'), 'Link enviado. Se escolheu consultar arquivos, abra “Arquivos e agendamento” após receber os metadados.');
          }
        } catch (error) {
          setText(message, error.message);
          if (torrentSelected && /qbittorrent/i.test(error.message)) {
            const actions = node('div', 'actions source-connection');
            const open = button('Abrir qBittorrent', 'secondary', async () => {
              open.disabled = true;
              try {
                await transferAction('torrent-open');
                setText(message, 'Aguarde o qBittorrent abrir e selecione a opção de download novamente.');
              } catch (launchError) { setText(message, launchError.message); }
              finally { open.disabled = false; }
            });
            actions.append(open, button('Configurar conexão', 'secondary', async () => {
              try { await openSettings('connection'); }
              catch (setupError) { setText(message, setupError.message); }
            }));
            choices.append(actions);
          }
        } finally { selected.disabled = false; }
      });renderSourceOption(choose,option);group.append(choose);
    }
    }
    setText(message, found ? '' : 'Nenhuma fonte retornou opções. Confira as mensagens de cada site.');
    if(!found)availability.textContent='Sem opções disponíveis nesta consulta';
    if (!found) choices.append(button('Consultar fontes novamente', 'secondary', () => {
      view.dialog.close();
      showSourceDownloads(movie, trigger);
    }));
  } catch (error) {
    availability.textContent='Não foi possível consultar as fontes';
    setText(message, error.message || 'A consulta falhou. Tente novamente.');
    choices.append(button('Tentar novamente', 'secondary', () => {
      view.dialog.close();
      return showSourceDownloads(movie, trigger);
    }));
  } finally { trigger.disabled = false;choices.setAttribute('aria-busy','false'); }
}
