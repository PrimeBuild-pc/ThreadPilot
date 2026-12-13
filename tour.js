for (const tour of document.querySelectorAll("[data-tour]")) {
  const panel = tour.querySelector("[data-tour-slides]");
  const slides = [...panel.querySelectorAll("[data-slide]")];
  const controls = tour.querySelector("[data-tour-controls]");
  const reducedMotion = matchMedia("(prefers-reduced-motion: reduce)");
  let current = 0;
  let visible = false;
  let paused = reducedMotion.matches;
  let timer;

  function button(label, action) {
    const control = document.createElement("button");
    control.type = "button";
    control.textContent = label;
    control.addEventListener("click", action);
    return control;
  }

  const toggle = button("Pause tour", () => {
    paused = !paused;
    schedule();
  });
  const chapters = document.createElement("div");
  chapters.className = "tour-chapters";
  chapters.setAttribute("role", "group");
  chapters.setAttribute("aria-label", "Choose a screen");
  const selectors = slides.map((slide, index) => {
    const selector = button(slide.querySelector("h3").textContent, () => {
      paused = true;
      schedule();
      show(index);
    });
    chapters.append(selector);
    return selector;
  });
  controls.append(chapters, toggle);

  function show(index) {
    current = index;
    slides.forEach((slide, i) => {
      slide.hidden = i !== index;
      if (i === index) selectors[i].setAttribute("aria-current", "true");
      else selectors[i].removeAttribute("aria-current");
    });
  }

  function schedule() {
    clearTimeout(timer);
    toggle.textContent = paused ? "Play tour" : "Pause tour";
    panel.setAttribute("aria-live", paused ? "polite" : "off");
    if (paused || !visible || document.hidden) return;
    timer = setTimeout(() => {
      show((current + 1) % slides.length);
      schedule();
    }, 5600);
  }

  show(0);
  tour.classList.add("tour-ready");
  controls.hidden = false;
  schedule();

  new IntersectionObserver(([entry]) => {
    visible = entry.isIntersecting;
    schedule();
  }, { threshold: 0.2 }).observe(panel);
  tour.addEventListener("focusin", (event) => {
    if (event.target === toggle) return;
    paused = true;
    schedule();
  });
  reducedMotion.addEventListener("change", (event) => {
    paused = event.matches;
    schedule();
  });
  document.addEventListener("visibilitychange", schedule);
}
