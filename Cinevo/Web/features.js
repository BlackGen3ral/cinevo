async function openProfiles(){
 const view=smartDialog('Quem vai assistir?');view.body.classList.add('profile-picker');
 try{const data=await transferAction('profile-list');
  for(const [index,profile] of data.profiles.entries()){const control=button('', 'profile-tile',async()=>{try{await transferAction('profile-switch',profile.id);view.dialog.close();await refresh(false);await updateProfileLabel();}catch(error){view.status.textContent=error.message;}});control.append(profilePortrait(profile,'profile-avatar'),node('strong','',profile.name),node('small','',profile.id===data.active?'Perfil atual':'Assistidos e favoritos individuais'));control.dataset.color=index%4;view.body.append(control);}
  const form=node('form','profile-create');const name=smartField(form,'Adicionar uma pessoa','','text');name.maxLength=24;name.required=true;smartSubmit(form,'Criar perfil',async()=>{await transferAction('profile-add',null,name.value);view.dialog.close();openProfiles();},view.status);view.body.append(form);
  view.body.append(node('p','meta','A biblioteca e os arquivos são compartilhados. Favoritos, assistidos e progresso ficam separados. A TV escolhe seu próprio perfil, sem trocar o perfil do PC.'));
 }catch(error){view.status.textContent=error.message;}
}
function profilePortrait(profile,style=''){const img=node('img',style);img.alt='';img.src='/avatar.svg';if(profile.avatarVersion)request('/api/avatar/'+encodeURIComponent(profile.id)+'?v='+profile.avatarVersion).then(r=>r.blob()).then(blob=>{if(!img.isConnected)return;const url=URL.createObjectURL(blob);img.onload=img.onerror=()=>URL.revokeObjectURL(url);img.src=url;}).catch(()=>{});return img;}
async function updateProfileLabel(){try{const data=await transferAction('profile-list'),profile=data.profiles.find(p=>p.id===data.active);window.cinevoViewerId=profile?.id;const control=$('#viewer-button');control.replaceChildren(profilePortrait(profile,'viewer-photo'),node('span','',profile?.name||'Perfil'));control.title='Abrir meu perfil';control.setAttribute('aria-label','Abrir perfil de '+(profile?.name||''));await window.refreshVisualPrefs?.();return profile;}catch{}}
async function changeProfilePhoto(remove=false){try{await transferAction(remove?'profile-photo-remove':'profile-photo');await updateProfileLabel();if(state.section==='history')await refreshWatchHistory();}catch(error){$('#status').textContent=error.message;}}
async function openMediaCenter(){const view=smartDialog('Seu PC, sua central de mídia');
 async function load(command='media-read'){try{const data=await transferAction(command);view.body.replaceChildren();const stats=node('div','media-stats');stats.append(node('strong','',data.ready+' vídeos prontos'),node('span','',data.tv?'Central TV ativa':'Ative a central em Conta e TV'));view.body.append(stats,node('p','',data.status),node('p','meta','Os downloads ficam no PC. Vídeos concluídos nos downloads são adicionados automaticamente à biblioteca, inclusive episódios concluídos de um pacote. A TV reproduz pela rede local com o computador ligado.'));
 view.body.append(button(data.automatic?'Desativar inclusão automática':'Ativar inclusão automática','secondary',()=>load('media-auto')));
 view.body.append(button('Atualizar vídeos baixados','primary',()=>load('media-scan')),button('Escolher pasta dos downloads','secondary',()=>load('media-folder')),button('Conectar à TV','secondary',()=>{view.dialog.close();openAccountTv();}));view.body.append(node('p','meta',data.folder?'Pasta padrão: '+data.folder:'Os torrents usam a pasta padrão do qBittorrent até você escolher outra.'));}catch(error){view.status.textContent=error.message;}}await load();}
async function openSeriesHub(movie, seasonNumber = undefined) {
  const view = smartDialog(movie.seriesTitle || movie.title);
  view.dialog.classList.add('series-hub');
  view.dialog.setAttribute('aria-label', movie.seriesTitle || movie.title);
  view.status.textContent = 'Carregando episódios…';
  let seasonUrl;
  view.dialog.addEventListener('close', () => {
    if (seasonUrl) URL.revokeObjectURL(seasonUrl);
  });
  try {
    const data = await transferAction('series-hub', movie.id);
    if (!view.dialog.isConnected) return;
    view.status.textContent = '';

    const header = node('div', 'series-intro');
    const image = poster(movie, 'series-main-poster');
    if (image) {
      header.append(image);
      imageObserver.observe(image);
    }
    const intro = node('div', 'series-summary');
    const seasons = data.seasons.filter(season => season.number != null).length;
    intro.append(node('p', 'eyebrow', 'SÉRIE'), node('h2', '', data.title));
    if (seasons) intro.append(node('p', 'series-count', seasons + (seasons === 1 ? ' temporada' : ' temporadas')));
    if (data.description) intro.append(node('p', 'series-synopsis', data.description));

    const toolbar = node('div', 'series-toolbar actions');
    if (data.next) {
      const next = data.next;
      const running = !next.watched && next.resumeMilliseconds > 1000;
      const play = button(running ? 'Continuar assistindo' : next.watched ? 'Rever episódio' : 'Assistir episódio', 'primary', event => playEntry(next, event.currentTarget));
      play.dataset.icon = 'play';
      toolbar.append(play, node('span', 'series-next-code', 'T' + (next.season ?? 1) + ' · E' + episodeNumber(next)));
    }
    intro.append(toolbar);
    header.append(intro);
    const tabs = node('nav', 'season-tabs');
    tabs.setAttribute('aria-label', 'Temporadas');
    const panel = node('div', 'episode-list');
    const trailer = node('section', 'detail-trailer series-trailer');
    view.body.append(header, tabs, panel, trailer);

    transferAction('movie-details', movie.id).then(details => {
      if (trailer.isConnected) renderMovieTrailer(trailer, toolbar, movie, details?.trailerId, details?.trailerIds);
    }).catch(() => {
      if (trailer.isConnected) renderMovieTrailer(trailer, toolbar, movie, null);
    });

    async function playEntry(entry, control) {
      control.disabled = true;
      view.status.textContent = '';
      try {
        await transferAction('play', entry.id);
      } catch (error) {
        view.status.textContent = error.message;
      } finally {
        control.disabled = false;
      }
    }

    function episodeNumber(entry) {
      return String(entry.episode).padStart(2, '0');
    }

    function episodeTitle(entry) {
      if (entry.episode == null) return entry.title;
      const bareTitle = entry.title.replace(/\bs\d{1,3}e\d{1,4}\b/gi, '').replace(/[._\s:-]+$/g, '').trim();
      return bareTitle.toLocaleLowerCase() === data.title.trim().toLocaleLowerCase()
        ? 'Episódio ' + entry.episode : entry.title;
    }

    function episodeRow(entry) {
      const row = node('article', 'episode-row');
      if (entry.episode != null) row.append(node('span', 'episode-number', 'E' + episodeNumber(entry)));
      const content = node('div', 'episode-content');
      const inProgress = !entry.watched && entry.resumeMilliseconds > 1000;
      const availability = entry.hasLocalFile ? 'No PC' : entry.canPlay ? 'Vídeo online' : entry.isOnline ? entry.site || 'Na origem' : 'Indisponível';
      const meta = node('div', 'episode-meta');
      meta.append(node('span', entry.hasLocalFile ? 'episode-availability local' : 'episode-availability', availability));
      if (entry.watched) meta.append(node('span', 'episode-state', 'Assistido'));
      else if (inProgress) meta.append(node('span', 'episode-state', 'Em andamento'));
      content.append(node('strong', '', episodeTitle(entry)), meta);
      if (inProgress && entry.progress > 0) {
        const progress = node('progress', 'episode-progress');
        progress.max = 100;
        progress.value = entry.progress;
        progress.setAttribute('aria-label', 'Progresso de ' + episodeTitle(entry));
        content.append(progress);
      }
      const actions = node('div', 'episode-actions');
      if (entry.canPlay) actions.append(button(inProgress ? 'Continuar' : 'Assistir', 'primary', event => playEntry(entry, event.currentTarget)));
      actions.append(button('Detalhes', 'secondary', () => {
        view.dialog.close();
        showDetails(entry, true);
      }));
      row.append(content, actions);
      return row;
    }

    function sourceSection(title, items, expanded = false, sourceOnly = false) {
      if (!items.length) return;
      const group = node('details', 'series-sources');
      group.open = expanded;
      const label = node('summary');
      label.append(node('span', '', title), node('span', 'series-source-count', String(items.length)));
      const list = node('div', 'series-source-list');
      for (const item of items) {
        if (!sourceOnly) {
          list.append(episodeRow(item));
          continue;
        }
        const row = node('article', 'series-source-row');
        const name = node('div');
        name.append(node('strong', '', item.title), node('small', '', item.site || 'Origem'));
        row.append(name, button('Ver opções', 'secondary', () => {
          view.dialog.close();
          showDetails(item, true);
        }));
        list.append(row);
      }
      group.append(label, list);
      panel.append(group);
    }

    async function select(season, control) {
      for (const tab of tabs.children) tab.setAttribute('aria-pressed', String(tab === control));
      if (seasonUrl) URL.revokeObjectURL(seasonUrl);
      seasonUrl = undefined;
      panel.replaceChildren();

      const downloaded = season.episodes.filter(entry => entry.hasLocalFile).length;
      const watched = season.episodes.filter(entry => entry.watched).length;
      const seasonTitle = season.number == null ? 'Sem temporada definida' : 'Temporada ' + season.number;
      const heading = node('header', 'season-overview');
      const copy = node('div');
      copy.append(node('h3', '', seasonTitle));
      const summary = node('p','meta');
      const bar = node('progress','season-meter');
      bar.setAttribute('aria-label','Progresso da temporada');
      copy.append(summary,bar);
      heading.append(copy);
      const rows = node('div','season-episodes');
      panel.append(heading,rows);
      const known = new Map(season.episodes.map(entry=>[entry.episode,entry]));
      function updateEpisodes(schedule) {
        const planned = new Map(schedule.map(ep=>[ep.number,ep]));
        // Lacunas entre episódios locais também são úteis sem cadastro no TMDB.
        const last = Math.max(0,...known.keys(),...planned.keys());
        if (season.number > 0 && last <= 300)
          for (let n=1;n<last;n++)
            if (!known.has(n) && !planned.has(n)) planned.set(n,{number:n});
        const numbers = [...new Set([...known.keys(),...planned.keys()])].sort((a,b)=>a-b);
        const playable = season.episodes.filter(ep=>ep.canPlay).length;
        summary.textContent = numbers.length ? watched + ' de ' + numbers.length + ' assistidos · ' +
          downloaded + ' no PC · ' + (numbers.length - playable) + ' sem vídeo' : 'Sem episódios individuais';
        bar.hidden = !numbers.length;
        bar.max = numbers.length || 1;
        bar.value = watched;
        const now = new Date();
        now.setHours(0,0,0,0);
        for (const number of numbers) {
          const entry = known.get(number);
          const ep = planned.get(number);
          let row = rows.querySelector('[data-episode="' + number + '"]');
          if (!row) {
            row = entry ? episodeRow(entry) : node('article','episode-row pending-episode');
            row.dataset.episode = number;
            if (!entry) row.append(node('span','episode-number','E'+String(number).padStart(2,'0')),node('div','episode-content'));
            const next = [...rows.children].find(child=>+child.dataset.episode>number);
            rows.insertBefore(row,next || null);
          }
          const body = row.querySelector('.episode-content');
          if (ep?.name && (!entry || episodeTitle(entry)==='Episódio '+number))
            (body.querySelector('strong') || body.appendChild(node('strong'))).textContent = ep.name;
          if (!entry && !ep.name && !body.querySelector('strong')) body.append(node('strong','','Episódio '+number));
          if (!entry?.canPlay) {
            const date = new Date(ep?.date + 'T00:00:00');
            const status = body.querySelector('.episode-availability') || body.appendChild(node('small','episode-availability'));
            status.textContent = date > now ? 'Estreia em ' + date.toLocaleDateString('pt-BR') : entry?.isOnline ? 'Na origem · sem vídeo no PC' : 'Sem arquivo';
          }
        }
      }
      updateEpisodes([]);
      sourceSection('Fontes da temporada', season.sources, !season.episodes.length, true);
      sourceSection('Outras versões dos episódios', season.alternatives);
      sourceSection('Outros vídeos', season.extras, !season.episodes.length);

      if (season.number == null) return;
      const art = node('img', 'season-poster');
      art.alt = '';
      let requestVersion = 0;
      async function loadArt() {
        const version = ++requestVersion;
        try {
          const response = await request('/api/season-cover/' + season.coverId);
          const blob = await response.blob();
          if (!heading.isConnected || version !== requestVersion) return;
          if (seasonUrl) URL.revokeObjectURL(seasonUrl);
          seasonUrl = URL.createObjectURL(blob);
          art.src = seasonUrl;
          heading.prepend(art);
        } catch {}
      }
      loadArt();
      transferAction('series-season', season.coverId).then(result => {
        if (heading.isConnected && result.episodes?.length) updateEpisodes(result.episodes);
        if (result.available && heading.isConnected) loadArt();
      }).catch(() => {});
    }

    for (const season of data.seasons) {
      const name = season.number == null ? 'Outros títulos' : 'Temporada ' + season.number;
      const tab = button(name, 'secondary', () => select(season, tab));
      tab.dataset.season = season.number ?? '';
      if (season.episodes.length) {
        const count = season.episodes.length;
        tab.append(node('span', 'season-count', String(count)));
        tab.setAttribute('aria-label', name + ', ' + count + (count === 1 ? ' episódio' : ' episódios'));
      }
      tabs.append(tab);
    }
    const preferred = seasonNumber !== undefined ? seasonNumber : movie.episode == null && movie.season != null ? movie.season
      : data.next ? data.next.season ?? 1 : movie.season;
    const initial = data.seasons.findIndex(season => season.number === preferred);
    if (data.seasons.length) select(data.seasons[Math.max(0, initial)], tabs.children[Math.max(0, initial)]);
  } catch (error) {
    view.status.textContent = error.message;
  }
}
const viewerButton=button('Meu perfil','secondary',()=>changeSection('history'));viewerButton.id='viewer-button';$('.topbar .tools').prepend(viewerButton);updateProfileLabel();
const mediaButton=button('Mídia no PC','secondary',openMediaCenter);mediaButton.dataset.icon='library';$('.sidebar-support').prepend(mediaButton);

const quick=node('details','menu quick-tools');quick.append(node('summary','','Ferramentas'));const quickPanel=node('div');quickPanel.append($('.smart-toolbar'));quick.append(quickPanel);$('.tools').insertBefore(quick,$('#view-controls'));

async function openHubDiagnostics(){const view=smartDialog('Diagnóstico da central');async function load(){view.status.textContent='Consultando a central…';try{const data=await transferAction('tv-diagnostics');view.body.replaceChildren(node('h3','',data.enabled?'Central ativa · PC disponível':'PC disponível · central desativada'));for(const [index,device] of data.devices.entries()){const card=node('section','settings-card');card.append(node('strong','','TV / navegador '+(index+1)+' · '+(device.connected?'Conectado recentemente':'Sem contato recente')),node('p','',device.state),node('small','','Último contato: '+new Date(device.lastSeen).toLocaleTimeString('pt-BR')));if(device.error)card.append(node('p','',device.error));view.body.append(card);}if(!data.devices.length)view.body.append(node('p','','Nenhuma TV pareada em contato com esta central.'));view.body.append(node('p','meta','A conexão é considerada recente por 45 segundos. Falhas de reprodução informadas pela TV aparecem aqui, sem enviar vídeos para a nuvem.'),button('Verificar novamente','secondary',load));view.status.textContent='';}catch(error){view.status.textContent=error.message;}}await load();}
const diagnosticsButton=button('Diagnóstico da central','secondary',openHubDiagnostics);$('.sidebar-support').prepend(diagnosticsButton);
