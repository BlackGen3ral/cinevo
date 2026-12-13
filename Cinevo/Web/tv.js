(function(){
 var viewer=localStorage.getItem('cinevo-viewer')||'principal',playingViewer=viewer,seriesParent=null,episodeOpen=false;
 var converting=false,attemptedConversion=false;
 var autoTimer=null,autoCancelled=false,playGeneration=0,libraryFocus=null;
 var tvCatalog='library';var chosen=null,page=1,lastSaved=0,searchTimer,video=document.getElementById('tv-video');
 function el(id){return document.getElementById(id);}function hide(id,value){el(id).classList.toggle('hidden',value);}function text(id,value){el(id).textContent=value||'';}
 function request(path,data,done,profile){var delivered=false,callback=done;done=function(error,result){if(delivered)return;delivered=true;if(window.cinevoConnection)window.cinevoConnection(error,xhr.status);callback(error,result);};if(path!=='/api/pair')path+=(path.indexOf('?')>=0?'&':'?')+'profile='+encodeURIComponent(profile||viewer);var xhr=new XMLHttpRequest();xhr.open(data?'POST':'GET',path,true);xhr.timeout=25000;xhr.ontimeout=function(){done('O PC não respondeu. Confira se está ligado, com o Cinevo aberto e na mesma rede.',{});};if(data)xhr.setRequestHeader('Content-Type','application/json');xhr.onreadystatechange=function(){if(xhr.readyState!==4)return;var result={};try{result=JSON.parse(xhr.responseText||'{}');}catch(e){}if(xhr.status===401&&path!='/api/pair'){hide('pairing',false);hide('library',true);}done(xhr.status>=200&&xhr.status<300?null:(result.error||(xhr.status===401?'A conexão da TV expirou. Digite um novo código do PC.':'Não foi possível conectar ao PC.')),result);};xhr.onerror=function(){done('A conexão com o PC foi interrompida.',{});};xhr.send(data?JSON.stringify(data):null);}
 function loadAppearance(){request('/api/visual',null,function(error,value){if(error)return;var root=document.documentElement;root.setAttribute('data-accent',value.accent||'indigo');root.setAttribute('data-covers',value.covers);root.setAttribute('data-density',value.density);root.setAttribute('data-glow',value.glow===0?'off':'on');root.style.setProperty('--focus-glow',String(value.glow/100));CinevoControls.setVolume(value.clickVolume);soundLabel();});}
 function list(append){request((tvCatalog==='imports'?'/api/imports':'/api/list')+'?page='+page+'&search='+encodeURIComponent(el('query').value),null,function(error,data){if(error){text('status',error);return;}hide('pairing',true);hide('library',false);if(!append){if(tvCatalog==='imports')el('tv-home').textContent='';else renderHome(data);}if(!append)el('movies').textContent='';(data.movies||[]).forEach(function(movie){var button=document.createElement('button');button.className='movie';var image=document.createElement('img');image.alt='';image.loading='lazy';if(movie.hasCover)image.src='/api/cover/'+movie.id;else image.src='/brand.png';image.onerror=function(){image.onerror=null;image.src='/brand.png';};var title=document.createElement('strong');title.textContent=movie.title;var meta=document.createElement('small');meta.textContent=(movie.year||'')+(movie.watched?' · Assistido':movie.progress>0?' · Continuar':'');button.appendChild(image);button.appendChild(title);button.appendChild(meta);var info=document.createElement('span');info.className='tv-selection';info.textContent=[movie.durationMilliseconds?Math.round(movie.durationMilliseconds/60000)+' min':'Duração não informada',movie.resolution||'Resolução não informada',movie.hasLocalFile?'Disponível no PC':movie.canPlay?'Disponível online':'Indisponível'].join(' · ');button.appendChild(info);button.onclick=function(){open(movie);};el('movies').appendChild(button);});hide('more',!data.more);text('status',data.resultCount+' títulos na biblioteca');if(!document.activeElement||document.activeElement===document.body){var first=el('movies').querySelector('button');if(first)first.focus();}});}
 function renderHome(data){var root=el('tv-home');root.textContent='';var greeting=el('library').querySelector('.intro h1');if(greeting)greeting.textContent='Sua sessão, '+(data.viewerName||'Principal')+'.';[['Continue assistindo',data.returning],['Próximo episódio',data.nextEpisodes],['Recém-baixados',data.recentDownloads]].forEach(function(row){if(!row[1]||!row[1].length)return;var section=document.createElement('section'),title=document.createElement('h2'),rail=document.createElement('div');title.textContent=row[0];rail.className='tv-home-rail';row[1].forEach(function(movie){var button=document.createElement('button');button.className='tv-home-card';button.textContent=movie.title+(movie.resumeMilliseconds>1000?' · Continuar':'');button.onclick=function(){open(movie);};rail.appendChild(button);});section.appendChild(title);section.appendChild(rail);root.appendChild(section);});}
 function open(movie,episode){var origin=document.activeElement;if(origin&&origin.closest('.movie,.tv-home-card'))libraryFocus=origin;if(movie.mediaType==='series'&&!episode){seriesParent=movie;episodeOpen=false;openSeries(movie);return;}episodeOpen=!!episode;el('watch').disabled=movie.canPlay===false;hide('tv-series',true);el('favorite').classList.remove('hidden');if(!episode)seriesParent=null;chosen=movie;if(window.cinevoSelected)window.cinevoSelected(movie);text('film-title',movie.title);text('film-description',movie.description||'Sem sinopse disponível.');text('film-meta',[movie.year,movie.genre].filter(Boolean).join(' · '));text('favorite',movie.favorite?'Remover favorito':'Favoritar');text('watch',movie.resumeMilliseconds>1000&&!movie.watched?'Continuar de onde parou':'Assistir');text('film-message','Vídeos são reproduzidos pelo navegador. A compatibilidade de áudio, vídeo e legendas depende da TV.');if(movie.hasCover)el('film-cover').src='/api/cover/'+movie.id;else el('film-cover').src='/brand.png';hide('film',false);el('watch').focus();}
 function save(){if(!chosen||!isFinite(video.duration)||video.duration<=0)return;var data={position:Math.round(video.currentTime*1000),duration:Math.round(video.duration*1000)};chosen.resumeMilliseconds=data.position;chosen.progress=data.position*100/data.duration;chosen.watched=data.position>=data.duration;if(chosen.watched)chosen.resumeMilliseconds=0;request('/api/progress/'+chosen.id,data,function(error){if(error)text('play-message','O progresso não foi salvo: '+error);},playingViewer);}
 function stop(){cancelAutoNext();playGeneration++;save();video.pause();video.removeAttribute('src');video.load();hide('player-panel',true);hide('film',false);el('watch').focus();}
 el('pair-form').onsubmit=function(e){e.preventDefault();request('/api/pair',{pin:el('pin').value},function(error){if(error){text('pair-message',error);return;}loadProfiles(function(){list(false);});});};
 el('query').oninput=function(){clearTimeout(searchTimer);searchTimer=setTimeout(function(){page=1;list(false);},300);};el('more').onclick=function(){page++;list(true);};el('reload').onclick=function(){page=1;list(false);};
 el('film-back').onclick=function(){if(episodeOpen&&seriesParent){open(seriesParent);return;}hide('film',true);var first=libraryFocus&&libraryFocus.isConnected?libraryFocus:el('movies').querySelector('button');if(first)first.focus();};
 el('favorite').onclick=function(){if(!chosen)return;request('/api/progress/'+chosen.id,{position:0,duration:0,favorite:!chosen.favorite},function(error){if(error){text('film-message',error);return;}chosen.favorite=!chosen.favorite;text('favorite',chosen.favorite?'Remover favorito':'Favoritar');});};
 el('watch').onclick=function(){if(!chosen)return;var requestedViewer=viewer,requestedGeneration=playGeneration;el('watch').disabled=true;request('/api/title/'+chosen.id,null,function(error,fresh){el('watch').disabled=false;if(viewer!==requestedViewer||playGeneration!==requestedGeneration)return;if(error){text('film-message',error);return;}cancelAutoNext();autoCancelled=false;playGeneration++;chosen=fresh;playingViewer=viewer;hide('film',true);hide('player-panel',false);text('play-message','Conectando ao vídeo…');converting=false;attemptedConversion=false;hide('compatible',!chosen.hasLocalFile);text('compatible','Converter no PC');video.src='/api/video/'+chosen.id;video.onloadedmetadata=function(){if(!chosen.watched&&chosen.resumeMilliseconds>1000&&chosen.resumeMilliseconds<video.duration*1000-1000)video.currentTime=chosen.resumeMilliseconds/1000;text('play-message','');var playing=video.play();if(playing&&playing.catch)playing.catch(function(){text('play-message','Selecione Pausar / continuar para iniciar.');});};el('pause').focus();});};
 function switchFormat(convert){
  if(!chosen||!chosen.hasLocalFile||el('player-panel').classList.contains('hidden'))return;
  if(!video.error && video.currentTime>0)save();
  converting=convert;
  if(convert)attemptedConversion=true;
  text('compatible',convert?'Usar original':'Converter no PC');
  text('play-message',convert?'Preparando vídeo compatível no PC…':'Abrindo original…');
  video.src=convert?'/api/compatible/'+chosen.id+'/index.m3u8':'/api/video/'+chosen.id;
  video.load();
  revealTransport();
 }
 el('compatible').onclick=function(){switchFormat(!converting);};
 video.onerror=function(){
  if(el('player-panel').classList.contains('hidden'))return;
  if(!attemptedConversion&&!converting&&chosen&&chosen.hasLocalFile&&video.error&&[3,4].indexOf(video.error.code)>=0){
   switchFormat(true);return;
  }
  if(converting){text('play-message','A TV não reproduziu a conversão em HLS. Use o original ou abra Diagnóstico.');revealTransport();return;}
  if(window.cinevoPlaybackFailure)window.cinevoPlaybackFailure(video.error?video.error.code:0,chosen?chosen.id:null);};
 video.ontimeupdate=function(){if(Date.now()-lastSaved>5000){lastSaved=Date.now();save();}};video.onpause=function(){save();revealTransport();};video.onplay=revealTransport;video.onended=function(){save();var generation=playGeneration;if(!chosen)return;request('/api/next/'+chosen.id,null,function(error,next){if(error||!next||generation!==playGeneration||autoCancelled)return;var until=Date.now()+10000;hide('auto-next',false);function update(){var remaining=Math.max(0,Math.ceil((until-Date.now())/1000));text('auto-next-label','Próximo: '+next.title+' · '+remaining+' s');if(remaining===0){cancelAutoNext();chosen=next;el('watch').onclick();}}update();autoTimer=setInterval(update,250);},playingViewer);};
 function cancelAutoNext(){autoCancelled=true;if(autoTimer){clearInterval(autoTimer);autoTimer=null;}hide('auto-next',true);}
 el('cancel-auto-next').onclick=function(){cancelAutoNext();text('play-message','Reprodução automática cancelada.');};
 el('player-back').onclick=stop;window.cinevoTogglePlayback=function(){if(video.ended){cancelAutoNext();autoCancelled=false;playGeneration++;}if(video.paused){var p=video.play();if(p&&p.catch)p.catch(function(){});}else video.pause();};el('pause').onclick=window.cinevoTogglePlayback;
 el('rewind').onclick=function(){video.currentTime=Math.max(0,video.currentTime-10);};el('forward').onclick=function(){if(isFinite(video.duration))video.currentTime=Math.min(video.duration,video.currentTime+10);};el('fullscreen').onclick=function(){var panel=el('player-panel'),full=panel.requestFullscreen||panel.webkitRequestFullscreen;if(full)try{full.call(panel);}catch(e){}else if(video.webkitEnterFullscreen)try{video.controls=true;video.webkitEnterFullscreen();}catch(e){}};
 window.cinevoBack=function(){if(!el('central-panel').classList.contains('hidden')){el('central-back').click();return;}if(!el('profile-panel').classList.contains('hidden')){el('profiles-close').click();return;}if(!el('player-panel').classList.contains('hidden'))stop();else if(!el('film').classList.contains('hidden'))el('film-back').click();};
 function loadProfiles(done){request('/api/profiles',null,function(error,data){if(error)return;var options=el('tv-viewer');options.textContent='';if(!data.profiles.some(function(p){return p.id===viewer;}))viewer=data.active||data.profiles[0].id;data.profiles.forEach(function(p){var option=document.createElement('option');option.value=p.id;option.textContent=p.name;option.selected=p.id===viewer;options.appendChild(option);});var tiles=el('tv-profiles');tiles.textContent='';data.profiles.forEach(function(p){var control=document.createElement('button');control.textContent=p.name;control.onclick=function(){el('tv-viewer').value=p.id;el('tv-viewer').onchange();hide('profile-panel',true);el('tv-profile-button').focus();};tiles.appendChild(control);});profilePortrait(data.profiles.filter(function(p){return p.id===viewer;})[0]||data.profiles[0]);loadAppearance();done();});}
 function profilePortrait(profile){var control=el('tv-profile-button');control.textContent='';control.setAttribute('aria-label','Abrir perfil de '+profile.name);var image=document.createElement('img');image.className='viewer-photo';image.alt='';image.src=profile.avatarVersion?'/api/avatar/'+encodeURIComponent(profile.id)+'?v='+profile.avatarVersion:'/avatar.svg';image.onerror=function(){image.onerror=null;image.src='/avatar.svg';};control.appendChild(image);var name=document.createElement('span');name.textContent=profile.name;control.appendChild(name);}
 el('tv-profile-button').onclick=function(){el('tv-history-open').click();};window.cinevoChooseProfile=function(){hide('profile-panel',false);var first=el('tv-profiles').querySelector('button');if(first)first.focus();};el('profiles-close').onclick=function(){hide('profile-panel',true);el('tv-profile-button').focus();};
 el('tv-viewer').onchange=function(){cancelAutoNext();playGeneration++;save();video.pause();video.removeAttribute('src');video.load();chosen=null;viewer=el('tv-viewer').value;loadProfiles(function(){});localStorage.setItem('cinevo-viewer',viewer);hide('player-panel',true);hide('film',true);page=1;loadAppearance();list(false);};
 function openSeries(movie){request('/api/series/'+movie.id,null,function(error,data){if(error){text('status',error);return;}chosen=data.next||movie;if(window.cinevoSelected)window.cinevoSelected(movie);hide('film',false);hide('tv-series',false);el('favorite').classList.add('hidden');text('film-title',data.title);text('film-meta',data.seasons.length+' temporadas na coleção');text('film-description',data.description||'Escolha uma temporada para ver seus episódios.');text('watch',data.next?(data.next.resumeMilliseconds>1000?'Continuar de onde parou':'Assistir próximo episódio'):'Sem vídeo disponível');el('watch').disabled=!data.next;text('film-message','Episódios concluídos no PC ficam disponíveis automaticamente.');
 var panel=el('tv-series');panel.textContent='';var tabs=document.createElement('div'),rows=document.createElement('div');tabs.className='season-tabs';rows.className='tv-episodes';panel.appendChild(tabs);panel.appendChild(rows);
 var activeSeason;
 function episodeButton(entry,source){
  var control=document.createElement('button');control.className='tv-episode';
  var title=entry.title.replace(/\bs\d{1,3}e\d{1,4}\b/gi,'').replace(/[._\s:-]+$/g,'').trim();
  if(entry.episode!=null&&title.toLowerCase()===data.title.trim().toLowerCase())title='Episódio '+entry.episode;
  control.textContent=(entry.episode!=null?'E'+entry.episode+' · ':'')+(title||entry.title)+' · '+
   (source?entry.site||'Ver opções':entry.hasLocalFile?'No PC':entry.canPlay?'Vídeo online':'Ver detalhes');
  if(!source&&(entry.watched||entry.resumeMilliseconds>1000))control.textContent+=entry.watched?' · Assistido':' · Em andamento';
  control.onclick=function(){open(entry,true);};
  return control;
 }
 function season(selected,index){
  activeSeason=selected;
  Array.prototype.forEach.call(tabs.children,function(tab,i){tab.setAttribute('aria-pressed',String(i===index));});
  rows.textContent='';
  el('film-cover').src=selected.number!=null?'/api/season-cover/'+selected.coverId:movie.hasCover?'/api/cover/'+movie.id:'/brand.png';
  if(selected.number!=null)request('/api/season/'+selected.coverId,{},function(e,result){
   if(!e&&result.episodes&&activeSeason===selected&&seriesParent===movie&&!episodeOpen)renderEpisodes(result.episodes);
   if(!e&&result.available&&activeSeason===selected&&seriesParent===movie&&!episodeOpen)el('film-cover').src='/api/season-cover/'+selected.coverId+'?v='+Date.now();
  });
  var meter=document.createElement('p'),episodes=document.createElement('div');
  rows.appendChild(meter);
  rows.appendChild(episodes);
  function renderEpisodes(schedule){
   var all={},count=0,watched=0;
   selected.episodes.forEach(function(entry){all[entry.episode]=entry;});
   schedule.forEach(function(ep){if(!all[ep.number])all[ep.number]={episode:ep.number,title:ep.name,date:ep.date};});
   var last=Object.keys(all).reduce(function(max,n){return Math.max(max,+n);},0);
   if(selected.number>0&&last<=300)for(var n=1;n<last;n++)if(!all[n])all[n]={episode:n};
   episodes.textContent='';
   Object.keys(all).sort(function(a,b){return a-b;}).forEach(function(key){
    var episode=all[key];
    count++;
    if(episode.watched)watched++;
    if(episode.id) episodes.appendChild(episodeButton(episode,false));
    else {
     var missing=document.createElement('p'),date=new Date(episode.date+'T00:00:00');
     missing.textContent='E'+key+' · '+(episode.title||'Episódio '+key)+' · '+(date>new Date()?'Estreia em '+date.toLocaleDateString('pt-BR'):'Sem arquivo');
     episodes.appendChild(missing);
    }
   });
   meter.textContent=count?watched+' de '+count+' assistidos':'';
  }
  renderEpisodes([]);
  function group(items,label,source,expanded){
   if(!items.length)return;
   var details=document.createElement('details'),summary=document.createElement('summary');
   details.className='tv-series-sources';details.open=expanded;
   summary.textContent=label+' · '+items.length;details.appendChild(summary);
   items.forEach(function(entry){details.appendChild(episodeButton(entry,source));});
   rows.appendChild(details);
  }
  group(selected.sources,'Fontes da temporada',true,!selected.episodes.length);
  group(selected.alternatives,'Outras versões dos episódios',false,false);
  group(selected.extras,'Outros vídeos',false,!selected.episodes.length);
 }
 var selectedIndex=0,preferred=movie.episode==null&&movie.season!=null?movie.season:
  data.next?(data.next.season==null?1:data.next.season):movie.season;
 data.seasons.forEach(function(item,index){
  var tab=document.createElement('button');tab.textContent=item.number==null?'Outros títulos':'Temporada '+item.number;
  if(item.episodes.length)tab.textContent+=' · '+item.episodes.length;
  tab.onclick=function(){season(item,index);};tabs.appendChild(tab);
  if(item.number===preferred)selectedIndex=index;
 });
 if(data.seasons.length)season(data.seasons[selectedIndex],selectedIndex);
 if(data.next)el('watch').focus();else if(tabs.firstChild)tabs.firstChild.focus();
 });}

 // Keep the custom transport accessible; the first direction reveals it.
 var controlsTimer=null,transportHidden=false;
 video.controls=false;video.setAttribute('tabindex','-1');
 function revealTransport(){transportHidden=false;el('player-panel').classList.remove('controls-hidden');clearTimeout(controlsTimer);if(!video.paused&&!video.ended&&!el('player-panel').classList.contains('hidden'))controlsTimer=setTimeout(function(){if(video.paused||video.ended||!el('auto-next').classList.contains('hidden'))return;transportHidden=true;el('player-panel').classList.add('controls-hidden');if(el('player-panel').contains(document.activeElement))document.activeElement.blur();},3000);}
 document.addEventListener('mousemove',function(){if(!el('player-panel').classList.contains('hidden'))revealTransport();});
 document.addEventListener('keydown',function(event){if(el('player-panel').classList.contains('hidden'))return;var wasHidden=transportHidden;revealTransport();if(wasHidden&&[13,37,38,39,40].indexOf(event.keyCode)>=0){event.preventDefault();event.stopImmediatePropagation();el('pause').focus();}},true);
 document.addEventListener('cinevo-input',function(){if(!el('player-panel').classList.contains('hidden')){revealTransport();if(document.activeElement===document.body)el('pause').focus();}});
 window.cinevoRevealControls=function(){if(el('player-panel').classList.contains('hidden')||!transportHidden)return false;revealTransport();el('pause').focus();return true;};
 video.onclick=window.cinevoTogglePlayback;

 function soundLabel(){text('sound',CinevoControls.soundEnabled()?'Sons suaves: ligados':'Sons suaves: desligados');}el('sound').onclick=function(){CinevoControls.setSound(!CinevoControls.soundEnabled());soundLabel();};soundLabel();
 document.addEventListener('visibilitychange',function(){if(document.hidden){save();cancelAutoNext();}});window.addEventListener('pagehide',function(){if(chosen&&isFinite(video.duration)&&video.duration>0&&navigator.sendBeacon)navigator.sendBeacon('/api/progress/'+chosen.id+'?profile='+encodeURIComponent(playingViewer),new Blob([JSON.stringify({position:Math.round(video.currentTime*1000),duration:Math.round(video.duration*1000)})],{type:'application/json'}));});
 window.CinevoTv={request:request,selected:function(){return chosen;},video:video,reveal:revealTransport,open:open,reload:function(){page=1;list(false);},switchCatalog:function(){tvCatalog=tvCatalog==='library'?'imports':'library';text('tv-imports',tvCatalog==='imports'?'Minha biblioteca':'Filmes importados');page=1;list(false);},showLibrary:function(){tvCatalog='library';text('tv-imports','Filmes importados');page=1;list(false);},inPlayer:function(){return !el('player-panel').classList.contains('hidden');}};
 loadProfiles(function(){list(false);});el('pin').focus();
})();
