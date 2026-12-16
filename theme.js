// Runs in <head> so the saved theme applies before first paint.
{
  const key = "primebuild-pages-theme";
  const root = document.documentElement;
  const dark = matchMedia("(prefers-color-scheme: dark)");
  let choice = "system";
  try {
    choice = localStorage.getItem(key) || choice;
  } catch {
    // Storage disabled: follow the system.
  }
  const apply = () => {
    root.dataset.theme = choice === "light" || choice === "dark" ? choice : dark.matches ? "dark" : "light";
  };
  apply();
  dark.addEventListener("change", apply);

  addEventListener("DOMContentLoaded", () => {
    const control = document.querySelector("[data-theme-control]");
    const select = control.querySelector("select");
    select.value = choice;
    control.hidden = false;
    select.addEventListener("change", () => {
      choice = select.value;
      apply();
      try {
        localStorage.setItem(key, choice);
      } catch {
        // Keep the choice for this visit.
      }
    });
    // Full-size links open the screenshot of the current theme.
    for (const link of document.querySelectorAll("[data-full]")) {
      link.addEventListener("click", () => {
        link.href = link.href.replace(/-(dark|light)\.webp$/, `-${root.dataset.theme}.webp`);
      });
    }
    if (!navigator.clipboard) return;
    for (const button of document.querySelectorAll("[data-copy]")) {
      button.hidden = false;
      button.addEventListener("click", async () => {
        try {
          await navigator.clipboard.writeText(button.previousElementSibling.textContent);
          button.textContent = "Copied";
          setTimeout(() => (button.textContent = "Copy"), 2000);
        } catch {
          button.textContent = "Select and copy";
        }
      });
    }
  });
}
