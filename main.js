(() => {
  const motion = !document.documentElement.classList.contains('rm');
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

  // App showcase: real screenshots cross-fade, the frame tilts toward the pointer.
  const show = document.getElementById('show');
  if (show && motion) {
    const shots = $$('.screen img', show);
    let k = 0, seen = false;
    new IntersectionObserver(([e]) => { seen = e.isIntersecting; }).observe(show);
    shots[0].classList.add('on');
    setInterval(() => {
      if (!seen || document.hidden) return;
      shots[k].classList.replace('on', 'off');
      k = (k + 1) % shots.length;
      shots[k].classList.remove('off');
      void shots[k].offsetWidth; // restart the slow zoom
      shots[k].classList.add('on');
    }, 4200);
    if (matchMedia('(pointer: fine)').matches) {
      const tilt = show.querySelector('.show-tilt');
      let raf = 0;
      show.parentElement.addEventListener('pointermove', (ev) => {
        if (raf) return;
        raf = requestAnimationFrame(() => {
          raf = 0;
          const r = show.getBoundingClientRect();
          tilt.style.setProperty('--ry', `${((ev.clientX - r.left) / r.width - 0.5) * 16}deg`);
          tilt.style.setProperty('--rx', `${((ev.clientY - r.top) / r.height - 0.5) * -12}deg`);
        });
      });
      show.parentElement.addEventListener('pointerleave', () => { tilt.style.removeProperty('--rx'); tilt.style.removeProperty('--ry'); });
    }
  }

  // Hero chip: package explodes, the view dives into the core die, threads pile up and get spread out.
  const chip = document.getElementById('chip');
  if (!chip) return;
  const cap = document.getElementById('chip-cap');
  const replay = document.getElementById('replay');
  const caps = chip.querySelector('.caps');
  // SMD capacitors along the substrate edges, like a real package.
  for (let k = 0; k < 9; k++) {
    for (const [x, y, v] of [[8 + k * 10, 4, 0], [8 + k * 10, 94, 0], [3.5, 8 + k * 10, 1], [94.5, 8 + k * 10, 1]]) {
      const i = document.createElement('i');
      if (v) i.className = 'v';
      i.style.left = `${x}%`; i.style.top = `${y}%`;
      caps.appendChild(i);
    }
  }
  const cdie = chip.querySelector('.cdie');
  const cores = $$('.core', chip);
  const layer = chip.querySelector('.threads');
  const N = 12;
  const dots = Array.from({ length: N }, () => layer.appendChild(document.createElement('i')));
  const slot = (c, n) => { // n-th thread position inside core c, 3 by 2 grid
    const el = cores[c];
    return [el.offsetLeft + el.offsetWidth * (0.25 + (n % 3) * 0.25), el.offsetTop + el.offsetHeight * (0.3 + Math.floor(n / 3) % 2 * 0.28)];
  };
  const place = (assign, delay = 0) => {
    const count = cores.map(() => 0);
    assign.forEach((c, d) => {
      const [x, y] = slot(c, count[c]++);
      dots[d].style.transitionDelay = `${delay ? d * delay : 0}ms`;
      dots[d].style.transform = `translate(${x}px,${y}px)`;
      dots[d].style.opacity = 1;
    });
    cores.forEach((el, c) => el.style.setProperty('--load', Math.min(count[c] / 4, 1)));
    return count;
  };
  const mark = (count, hot = []) => cores.forEach((el, c) => {
    el.classList.toggle('hot', hot.includes(c));
    el.classList.toggle('ok', count[c] > 0 && !hot.includes(c));
  });
  const balanced = Array.from({ length: N }, (_, d) => d % 8);
  const say = (t) => { cap.textContent = t; };

  if (!motion) {
    chip.dataset.stage = 'inside';
    say('Every core in the green');
    requestAnimationFrame(() => mark(place(balanced)));
    return;
  }

  // Sequence with cancel token; waits while the hero is off screen or the tab is hidden.
  let run = 0, visible = true, wake = null;
  new IntersectionObserver(([e]) => { visible = e.isIntersecting; if (visible && wake) wake(); }).observe(chip);
  document.addEventListener('visibilitychange', () => { if (!document.hidden && wake) wake(); });
  const sleep = async (ms, id) => {
    await new Promise((r) => setTimeout(r, ms));
    while (!visible || document.hidden) await new Promise((r) => { wake = r; });
    if (id !== run) throw 0;
  };
  const pairs = [[1, 2], [5, 6], [0, 4], [3, 7]];
  const play = async () => {
    const id = ++run;
    chip.dataset.stage = 'pkg'; replay.hidden = true;
    cores.forEach((el) => { el.classList.remove('hot', 'ok'); el.style.setProperty('--load', 0); });
    dots.forEach((d) => { d.style.transitionDelay = '0ms'; d.style.opacity = 0; d.style.transform = 'translate(-30px,50%)'; });
    say('A desktop CPU package');
    try {
      await sleep(900, id);
      chip.dataset.stage = 'explode'; say('Lid, cache and core dies');
      await sleep(2300, id);
      chip.dataset.stage = 'inside'; say('Inside a core die');
      await sleep(1500, id);
      replay.hidden = false;
      for (let n = 0; ; n++) {
        const [a, b] = pairs[n % pairs.length];
        const h = cdie.offsetHeight;
        dots.forEach((d, k) => { d.style.transitionDelay = '0ms'; d.style.opacity = 0; d.style.transform = `translate(-24px,${(k / N) * h}px)`; });
        await sleep(80, id);
        // Threads land on two cores; a few spill to neighbours.
        const crowded = Array.from({ length: N }, (_, k) => (k < 5 ? a : k < 10 ? b : (b + 1 + k) % 8));
        say('Processes arrive');
        const count = place(crowded, 60);
        await sleep(1300, id);
        mark(count, [a, b]); say('Two cores take all the load');
        await sleep(1900, id);
        say('ThreadPilot moves work to free cores');
        cores.forEach((el) => el.classList.remove('hot'));
        const fair = place(balanced.map((c) => (c + n) % 8), 45);
        await sleep(900, id);
        mark(fair); say('Every core in the green');
        await sleep(2600, id);
        dots.forEach((d, k) => { d.style.transitionDelay = `${k * 30}ms`; d.style.opacity = 0; d.style.transform = `translate(${cdie.offsetWidth + 24}px,${(k / N) * h}px)`; });
        cores.forEach((el) => { el.classList.remove('ok'); el.style.setProperty('--load', 0); });
        await sleep(1000, id);
      }
    } catch { /* cancelled by replay */ }
  };
  replay.addEventListener('click', play);
  play();

  // Pointer tilt on the package, fine pointers only.
  if (matchMedia('(pointer: fine)').matches) {
    const hero = document.querySelector('.hero');
    let raf = 0;
    hero.addEventListener('pointermove', (ev) => {
      if (raf) return;
      raf = requestAnimationFrame(() => {
        raf = 0;
        chip.style.setProperty('--px', `${(ev.clientX / innerWidth - 0.5) * 14}deg`);
        chip.style.setProperty('--py', `${(ev.clientY / innerHeight - 0.5) * -10}deg`);
      });
    });
    hero.addEventListener('pointerleave', () => { chip.style.setProperty('--px', '0deg'); chip.style.setProperty('--py', '0deg'); });
  }
})();
