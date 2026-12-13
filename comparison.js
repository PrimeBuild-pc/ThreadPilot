{
  const comparison = document.querySelector("[data-comparison]");
  const canvas = comparison.querySelector("canvas");
  const plot = canvas.getContext("2d");
  const reducedMotion = matchMedia("(prefers-reduced-motion: reduce)");

  if (plot) {
    const example = [
      { color: "#ffa78d", dash: [8, 7], values: [12, 14, 11, 17, 26, 13, 10, 15, 20, 12, 18, 11, 15, 23, 12, 14, 10] },
      { color: "#90e7d8", dash: [], values: [11, 10, 11, 9, 13, 11, 10, 11, 12, 10, 11, 9, 12, 13, 10, 11, 10] },
    ];

    function draw(progress) {
      plot.clearRect(0, 0, canvas.width, canvas.height);
      plot.save();
      plot.beginPath();
      plot.rect(0, 0, canvas.width * progress, canvas.height);
      plot.clip();
      plot.lineWidth = 3.5;
      plot.lineJoin = "round";
      plot.lineCap = "round";
      for (const { color, dash, values } of example) {
        plot.beginPath();
        plot.setLineDash(dash);
        plot.strokeStyle = color;
        values.forEach((value, index) => {
          const x = index * canvas.width / (values.length - 1);
          const y = canvas.height * (1 - value / 30);
          if (index === 0) plot.moveTo(x, y);
          else plot.lineTo(x, y);
        });
        plot.stroke();
      }
      plot.restore();
    }

    canvas.hidden = false;
    comparison.querySelector(".chart-fallback").remove();
    if (reducedMotion.matches) {
      draw(1);
    } else {
      const observer = new IntersectionObserver(([entry]) => {
        if (!entry.isIntersecting) return;
        observer.disconnect();
        const start = performance.now();

        function reveal(now) {
          const elapsed = Math.max(0, now - start);
          const progress = reducedMotion.matches ? 1 : Math.min(elapsed / 1050, 1);
          draw(1 - (1 - progress) ** 2);
          if (progress < 1) requestAnimationFrame(reveal);
        }

        requestAnimationFrame(reveal);
      }, { threshold: 0.3 });
      observer.observe(comparison);
    }
  }
}
