// Movimento da interface: troca do destaque, luz ambiente, capas e mudança de seção.
window.CinevoStage = (() => {
  const root = document.documentElement;
  const ambient = document.querySelector('.ambient');
  const pointer = matchMedia('(hover: hover) and (pointer: fine)');

  // Mantém a arte anterior na tela até a próxima carregar, e então dissolve.
  function keepArt(hero, movieId) {
    const same = hero.dataset.movie === (movieId || '');
    hero.dataset.movie = movieId || '';
    const panorama = hero.querySelector('.hero-panorama');
    const art = panorama || (same ? null : hero.querySelector('.hero-art[src]'));
    if (!art || !motionAllowed()) return null;
    const poster = !panorama && hero.dataset.art === 'poster';
    art.className = poster ? 'hero-ghost from-poster' : 'hero-ghost';
    return art;
  }

  function dissolve(hero, ghost, hasBackdrop) {
    if (!ghost) return;
    hero.prepend(ghost);
    const watcher = new MutationObserver(check);
    const limit = setTimeout(leave, 2600);
    function check() {
      const next = hero.querySelector(hasBackdrop ? '.hero-panorama' : '.hero-art[src]');
      if (next || !ghost.isConnected) leave();
    }
    function leave() {
      watcher.disconnect();
      clearTimeout(limit);
      ghost.classList.add('leaving');
      setTimeout(() => ghost.remove(), 950);
    }
    watcher.observe(hero, { childList: true, subtree: true, attributes: true, attributeFilter: ['src'] });
    check();
  }

  // A sala assume a cor da capa apontada e volta à do destaque ao sair.
  const tones = new WeakMap();
  let lit, lightTimer;
  function toneOf(image) {
    if (!tones.has(image)) tones.set(image, sampleArtColor(image));
    return tones.get(image);
  }
  function light(button) {
    clearTimeout(lightTimer);
    lit = button;
    const image = button?.querySelector('img');
    if (!button) {
      lightTimer = setTimeout(() => ambient?.style.removeProperty('--room'), 220);
      return;
    }
    if (!image?.complete || !image.naturalWidth || root.dataset.light === 'true') return;
    const tone = toneOf(image);
    if (!tone) return;
    button.style.setProperty('--card-light', tone);
    lightTimer = setTimeout(() => ambient?.style.setProperty('--room', tone), 90);
  }

  const main = document.querySelector('#main');
  let frame;
  main.addEventListener('pointerover', event => {
    if (!pointer.matches) return;
    const button = event.target.closest('.poster-button');
    if (button !== lit) light(button);
  });
  main.addEventListener('pointerleave', () => light(null));
  main.addEventListener('pointermove', event => {
    const button = event.target.closest('.poster-button');
    if (!button || !pointer.matches || !motionAllowed()) return;
    cancelAnimationFrame(frame);
    frame = requestAnimationFrame(() => {
      const poster = button.querySelector('.poster');
      if (!poster) return;
      if (!poster.querySelector('.sheen')) {
        const sheen = document.createElement('span');
        sheen.className = 'sheen';
        poster.append(sheen);
      }
      const rect = button.getBoundingClientRect();
      const height = poster.offsetHeight || rect.height;
      const x = Math.max(0, Math.min(1, (event.clientX - rect.left) / rect.width));
      const y = Math.max(0, Math.min(1, (event.clientY - rect.top) / height));
      const strength = rect.width > 260 ? 5 : 11;
      poster.style.setProperty('--tilt-y', ((x - .5) * strength).toFixed(2) + 'deg');
      poster.style.setProperty('--tilt-x', ((.5 - y) * strength).toFixed(2) + 'deg');
      poster.style.setProperty('--px', (x * 100).toFixed(1) + '%');
      poster.style.setProperty('--py', (y * 100).toFixed(1) + '%');
    });
  });

  // Entrada em cascata só na abertura e ao trocar de seção, nunca em atualizações de fundo.
  const collection = document.querySelector('#collection');
  const rows = document.querySelector('#rows');
  let pending = true, fallback;
  function reveal() {
    if (!pending) return;
    pending = false;
    clearTimeout(fallback);
    collection.classList.remove('changing');
    if (!motionAllowed()) return;
    let order = 0;
    for (const card of rows.querySelectorAll('.card')) {
      const rect = card.getBoundingClientRect();
      if (rect.top > innerHeight) break;
      if (rect.left > innerWidth || order > 24) continue;
      card.animate([{ opacity: 0, translate: '0 34px', scale: .94 }, { opacity: 1, translate: '0 0', scale: 1 }],
        { duration: 620, delay: order++ * 32, easing: 'cubic-bezier(.22,1,.36,1)', fill: 'backwards' });
    }
  }
  new MutationObserver(() => { if (pending) requestAnimationFrame(reveal); }).observe(rows, { childList: true });
  let section = root.dataset.currentSection;
  new MutationObserver(() => {
    const next = root.dataset.currentSection;
    if (next === section) return;
    const first = section === undefined;
    section = next;
    if (first) return;
    light(null);
    pending = true;
    if (motionAllowed()) collection.classList.add('changing');
    clearTimeout(fallback);
    fallback = setTimeout(reveal, 900);
  }).observe(root, { attributes: true, attributeFilter: ['data-current-section'] });

  return { keepArt, dissolve };
})();
