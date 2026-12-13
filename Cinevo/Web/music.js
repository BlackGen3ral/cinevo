// Two original, slow phrases. The audio clock schedules the notes, independently of rendering.
(() => {
  const toggle = $('#music-toggle');
  const phrases = [
    [[48,55,59,64], [43,50,57,62], [45,52,60,64], [41,48,55,60]],
    [[38,45,53,60], [45,52,55,60], [41,48,57,64], [43,50,57,62]]
  ];
  const melodies = [
    [67,72,71, 69,62,0, 64,67,72, 69,67,64],
    [65,69,72, 76,72,0, 69,64,67, 62,69,67]
  ];
  let context, output, timer, suspendTimer, nextBar = 0, bar = 0;
  let volume = 0, muted = true, away = true, started = false;

  function note(key, at, level, attack, duration) {
    const oscillator = context.createOscillator();
    const envelope = context.createGain();
    oscillator.frequency.value = 440 * 2 ** ((key - 69) / 12);
    envelope.gain.setValueAtTime(0, at);
    envelope.gain.linearRampToValueAtTime(level, at + attack);
    envelope.gain.exponentialRampToValueAtTime(0.0001, at + duration);
    envelope.gain.linearRampToValueAtTime(0, at + duration + .04);
    oscillator.connect(envelope).connect(output);
    oscillator.start(at);
    oscillator.stop(at + duration + .05);
  }

  function schedule() {
    if (context.state !== 'running' || away || muted || !volume) return;
    const now = context.currentTime;
    if (nextBar < now + .35) {
      nextBar = Math.max(nextBar, now + .03);
      const phrase = Math.floor(bar / 8) % phrases.length;
      const measure = bar % 4;
      phrases[phrase][measure].forEach((key, i) =>
        note(key, nextBar + i * .14, .105, 1.8, 10));
      for (let i = 0; i < 3; i++) {
        const key = melodies[phrase][measure * 3 + i];
        if (!key) continue;
        const start = nextBar + [0.35, 2.55, 3.65][i];
        note(key, start, .13, .07, 4.8);
        note(key + 12, start, .021, .035, 1.5);
        if (bar % 8 >= 4) note(key, start + .82, .025, .15, 3);
      }
      nextBar += 5.6;
      bar++;
    }
    timer = setTimeout(schedule, Math.max(100, (nextBar - now - .3) * 1000));
  }

  function update() {
    clearTimeout(timer);
    clearTimeout(suspendTimer);
    const enabled = !muted && volume > 0;
    toggle.setAttribute('aria-pressed', String(enabled));
    toggle.title = enabled ? 'Silenciar música de fundo' : 'Ativar música de fundo';
    if (!enabled || away) {
      if (context?.state === 'running') {
        output.gain.setTargetAtTime(0, context.currentTime, .035);
        suspendTimer = setTimeout(() => context.suspend().catch(() => {}), 220);
      }
      return;
    }
    if (!context) {
      if (!window.AudioContext) { toggle.hidden = true; return; }
      context = new AudioContext({ latencyHint: 'playback' });
      output = context.createGain();
      output.gain.value = 0;
      output.connect(context.destination);
      context.onstatechange = update;
    }
    output.gain.setTargetAtTime(volume / 350, context.currentTime, .4);
    if (context.state === 'running') {
      started = true;
      schedule();
    } else if (context.state === 'suspended' && (started || navigator.userActivation?.isActive))
      context.resume().catch(() => {});
  }

  function unlock() {
    if (context?.state === 'suspended' && !muted && !away && volume) update();
  }
  document.addEventListener('pointerdown', unlock, true);
  document.addEventListener('keydown', unlock, true);
  window.CinevoMusic = {
    configure(style) {
      volume = style.musicVolume;
      muted = style.musicMuted;
      toggle.disabled = false;
      update();
    },
    pause(value) { away = value; update(); }
  };
  toggle.onclick = async () => {
    const previous = { musicMuted: muted, musicVolume: volume };
    muted = !muted && volume > 0;
    if (!volume) volume = 14;
    update();
    toggle.disabled = true;
    try {
      applyVisualStyle(await transferAction('visual-mute', null, String(muted)));
    } catch (error) {
      window.CinevoMusic.configure(previous);
      $('#status').textContent = error.message;
    }
  };
})();
