(function(){
 var ambient=document.createElement('div');ambient.className='ambient';ambient.setAttribute('aria-hidden','true');document.body.insertBefore(ambient,document.body.firstChild);
 var player=document.getElementById('player-panel');
 function update(){
   var playing=document.querySelector('#player-panel:not(.hidden),dialog[open] .trailer-stage');
   var paused=document.hidden||!document.hasFocus()||!!playing;
   document.body.classList.toggle('ambient-still',paused);
   if(window.CinevoMusic)window.CinevoMusic.pause(paused);
 }
 window.updateAmbience=update;
 document.addEventListener('visibilitychange',update);window.addEventListener('focus',update);window.addEventListener('blur',update);
 if(player&&window.MutationObserver)new MutationObserver(update).observe(player,{attributes:true,attributeFilter:['class']});
 update();
})();
