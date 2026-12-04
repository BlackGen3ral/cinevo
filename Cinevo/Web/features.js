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
 async function load(command='media-read'){try{const data=await transferAction(command);view.body.replaceChildren();const stats=node('div','media-stats');stats.append(node('strong','',data.ready+' vídeos prontos'),node('span','',data.tv?'Central TV ativa':'Ative a central em Conta e TV'));view.body.append(stats,node('p','',data.status),node('p','meta','Os downloads ficam no PC. Vídeos concluídos no qBittorrent são adicionados automaticamente à biblioteca, inclusive episódios concluídos de um pacote. A TV reproduz pela rede local com o computador ligado.'));
 view.body.append(button(data.automatic?'Desativar inclusão automática':'Ativar inclusão automática','secondary',()=>load('media-auto')));
 view.body.append(button('Atualizar vídeos baixados','primary',()=>load('media-scan')),button('Escolher pasta dos downloads','secondary',()=>load('media-folder')),button('Conectar à TV','secondary',()=>{view.dialog.close();openAccountTv();}));view.body.append(node('p','meta',data.folder?'Pasta padrão: '+data.folder:'Os torrents usam a pasta padrão do qBittorrent até você escolher outra.'));}catch(error){view.status.textContent=error.message;}}await load();}
async function openSeriesHub(movie){
 const view=smartDialog(movie.seriesTitle||movie.title);view.dialog.classList.add('series-hub');
 try{const data=await transferAction('series-hub',movie.id);const header=node('div','series-intro');const image=poster(movie);if(image){image.loading='eager';header.append(image);imageObserver.observe(image);}const intro=node('div');intro.append(node('p','eyebrow','CENTRAL DE SÉRIES'),node('h2','',data.title),node('p','meta',data.description||'Temporadas e episódios da sua coleção.'));
 if(data.next)intro.append(button(data.next.resumeMilliseconds>1000&&!data.next.watched?'Continuar de onde parou':'Assistir próximo episódio','primary',()=>{view.dialog.close();transferAction('play',data.next.id);}));else intro.append(node('p','meta','Nenhum vídeo disponível no PC ou por link direto. Abra um episódio para consultar a origem.'));
 header.append(intro);view.body.append(header);const tabs=node('div','season-tabs');const episodes=node('div','episode-list');view.body.append(tabs,episodes);
 const trailer=node('section','detail-trailer series-trailer'),trailerActions=node('div','actions');intro.append(trailerActions);view.body.append(trailer);trailer.append(node('p','meta','Buscando trailer da série…'));
 transferAction('movie-details',movie.id).then(details=>{if(!trailer.isConnected)return;renderMovieTrailer(trailer,trailerActions,movie,details?.trailerId,details?.trailerIds);}).catch(()=>{if(trailer.isConnected)renderMovieTrailer(trailer,trailerActions,movie,null);});
 let seasonObjectUrl=null;view.dialog.addEventListener('close',()=>{if(seasonObjectUrl)URL.revokeObjectURL(seasonObjectUrl);});
 function select(season){if(seasonObjectUrl){URL.revokeObjectURL(seasonObjectUrl);seasonObjectUrl=null;}for(const b of tabs.children)b.setAttribute('aria-pressed',b.dataset.season==season.number);episodes.replaceChildren();const art=node('img','season-poster');art.alt='Capa da temporada '+season.number;art.onerror=()=>art.hidden=true;async function loadArt(){try{const response=await request('/api/season-cover/'+season.coverId);const url=URL.createObjectURL(await response.blob());if(!art.isConnected){URL.revokeObjectURL(url);return;}if(seasonObjectUrl)URL.revokeObjectURL(seasonObjectUrl);seasonObjectUrl=url;art.hidden=false;art.src=url;}catch{art.hidden=true;}}setTimeout(loadArt,0);episodes.append(art);const rows=node('div','season-episodes');episodes.append(rows);
  for(const entry of season.episodes){
    const row=node('article','episode-row'), detail=node('div'), actions=node('div','episode-actions');
    detail.append(node('strong','',(entry.episode!=null?'E'+String(entry.episode).padStart(2,'0')+' · ':'')+entry.title),
      node('small','',entry.hasLocalFile?'Pronto no PC':entry.canPlay?'Vídeo direto':entry.isOnline?'Disponível na origem':'Arquivo indisponível'),
      node('span','episode-state',entry.watched?'✓ Assistido':entry.resumeMilliseconds>1000?'Continuar · '+Math.floor(entry.resumeMilliseconds/60000)+' min':'Não assistido'));
    if(entry.canPlay) actions.append(button(entry.resumeMilliseconds>1000&&!entry.watched?'Continuar':'Assistir','primary',async event=>{
      const control=event.currentTarget;control.disabled=true;
      try{await transferAction('play',entry.id);}
      catch(error){view.status.textContent=error.message;}
      finally{control.disabled=false;}
    }));
    actions.append(button('Detalhes','secondary',()=>{view.dialog.close();showDetails(entry,true);}));
    row.append(detail,actions);rows.append(row);
  }
  transferAction('series-season',season.coverId).then(result=>{if(result.available&&art.isConnected){loadArt();}}).catch(()=>{});
 }
 for(const season of data.seasons){const tab=button('Temporada '+season.number+' · '+season.episodes.length,'secondary',()=>select(season));tab.dataset.season=season.number;tabs.append(tab);}if(data.seasons.length)select(data.seasons.find(s=>s.number===(data.next?.season??1))||data.seasons[0]);
 }catch(error){view.status.textContent=error.message;}
}
const viewerButton=button('Meu perfil','secondary',()=>changeSection('history'));viewerButton.id='viewer-button';$('.topbar .tools').prepend(viewerButton);updateProfileLabel();
const mediaButton=button('Mídia no PC','secondary',openMediaCenter);mediaButton.dataset.icon='library';$('.sidebar-support').prepend(mediaButton);

const quick=node('details','menu quick-tools');quick.append(node('summary','','Ferramentas'));const quickPanel=node('div');quickPanel.append($('.smart-toolbar'));quick.append(quickPanel);$('.tools').insertBefore(quick,$('#view-controls'));

async function openHubDiagnostics(){const view=smartDialog('Diagnóstico da central');async function load(){view.status.textContent='Consultando a central…';try{const data=await transferAction('tv-diagnostics');view.body.replaceChildren(node('h3','',data.enabled?'Central ativa · PC disponível':'PC disponível · central desativada'));for(const [index,device] of data.devices.entries()){const card=node('section','settings-card');card.append(node('strong','','TV / navegador '+(index+1)+' · '+(device.connected?'Conectado recentemente':'Sem contato recente')),node('p','',device.state),node('small','','Último contato: '+new Date(device.lastSeen).toLocaleTimeString('pt-BR')));if(device.error)card.append(node('p','',device.error));view.body.append(card);}if(!data.devices.length)view.body.append(node('p','','Nenhuma TV pareada em contato com esta central.'));view.body.append(node('p','meta','A conexão é considerada recente por 45 segundos. Falhas de reprodução informadas pela TV aparecem aqui, sem enviar vídeos para a nuvem.'),button('Verificar novamente','secondary',load));view.status.textContent='';}catch(error){view.status.textContent=error.message;}}await load();}
const diagnosticsButton=button('Diagnóstico da central','secondary',openHubDiagnostics);$('.sidebar-support').prepend(diagnosticsButton);
