(() => {
  const motion = !matchMedia('(prefers-reduced-motion: reduce)').matches;
  const $$ = (s, r = document) => [...r.querySelectorAll(s)];

  // Nav border once the page leaves the top (no scroll listener).
  const nav = document.querySelector('.nav');
  const top = document.createElement('div');
  top.style.cssText = 'position:absolute;top:0;height:8px;width:1px';
  document.body.prepend(top);
  new IntersectionObserver(([e]) => nav.classList.toggle('scrolled', !e.isIntersecting)).observe(top);

  // Reveal on scroll.
  const io = new IntersectionObserver((es) => es.forEach((e) => {
    if (e.isIntersecting) { e.target.classList.add('in'); io.unobserve(e.target); }
  }), { rootMargin: '0px 0px -8% 0px', threshold: 0.12 });
  $$('.reveal').forEach((el) => io.observe(el));

  // Copy buttons.
  $$('[data-copy]').forEach((b) => b.addEventListener('click', async () => {
    try { await navigator.clipboard.writeText(b.dataset.copy); } catch { return; }
    const use = b.querySelector('use');
    b.classList.add('copied'); use.setAttribute('href', '#i-check');
    setTimeout(() => { b.classList.remove('copied'); use.setAttribute('href', '#i-copy'); }, 1600);
  }));

  // Point download buttons at the newest release assets; the static links stay as fallback.
  const apply = (r) => {
    const find = (end) => r.assets.find((a) => a.name.endsWith(end));
    const setup = find('_Setup.exe'), zip = find('_Portable.zip');
    if (setup) $$('[data-setup]').forEach((a) => { a.href = setup.browser_download_url; });
    if (zip) $$('[data-zip]').forEach((a) => { a.href = zip.browser_download_url; });
    $$('[data-version]').forEach((s) => { s.textContent = `Latest release: ${r.tag_name}`; });
  };
  const cached = sessionStorage.getItem('tp-rel');
  if (cached) apply(JSON.parse(cached));
  else fetch('https://api.github.com/repos/PrimeBuild-pc/ThreadPilot/releases/latest')
    .then((r) => (r.ok ? r.json() : Promise.reject()))
    .then((r) => {
      const slim = { tag_name: r.tag_name, assets: r.assets.map(({ name, browser_download_url }) => ({ name, browser_download_url })) };
      sessionStorage.setItem('tp-rel', JSON.stringify(slim)); apply(slim);
    }).catch(() => {});

  // CPU die: example core selections.
  const die = document.getElementById('die');
  if (!die) return;
  const cap = document.getElementById('die-cap');
  const P = $$('.pcores i', die), E = $$('.ecores i', die), all = [...P, ...E];
  const states = [
    ['P-cores for the game', P],
    ['E-cores for background apps', E],
    ['Custom mask: four P-cores', P.slice(0, 4)],
    ['All cores, Windows decides', all],
  ];
  const show = ([text, on]) => {
    all.forEach((c) => c.classList.toggle('on', on.includes(c)));
    cap.textContent = text;
  };
  if (!motion) { show(states[0]); return; }

  // Boot: cores flash in order, then the cycle starts.
  all.forEach((c, i) => setTimeout(() => c.classList.add('on'), 350 + i * 28));
  setTimeout(() => all.forEach((c) => c.classList.remove('on')), 350 + all.length * 28 + 250);

  let i = 0, timer = 0, visible = true;
  const tick = () => { show(states[i]); i = (i + 1) % states.length; };
  const run = () => { clearInterval(timer); if (visible && !document.hidden) timer = setInterval(tick, 2600); };
  setTimeout(() => { tick(); run(); }, 350 + all.length * 28 + 700);
  new IntersectionObserver(([e]) => { visible = e.isIntersecting; run(); }).observe(die);
  document.addEventListener('visibilitychange', run);

  // Pointer tilt, fine pointers only.
  if (matchMedia('(pointer: fine)').matches) {
    const hero = document.querySelector('.hero');
    let raf = 0;
    hero.addEventListener('pointermove', (ev) => {
      if (raf) return;
      raf = requestAnimationFrame(() => {
        raf = 0;
        const x = ev.clientX / innerWidth - 0.5, y = ev.clientY / innerHeight - 0.5;
        die.style.setProperty('--tx', `${x * 14}deg`);
        die.style.setProperty('--ty', `${y * -10}deg`);
      });
    });
    hero.addEventListener('pointerleave', () => { die.style.setProperty('--tx', '0deg'); die.style.setProperty('--ty', '0deg'); });
  }
})();
