// The bars between the panels of the demo page are dragged to change their sizes. The browser keeps them.
const root = document.documentElement, key = 'simfeed.panels';
let sizes = {};
try { sizes = JSON.parse(localStorage.getItem(key)) ?? {}; } catch { /* without it, the usual sizes */ }
for (const [name, size] of Object.entries(sizes)) root.style.setProperty(name, `${size}px`);

for (const bar of document.querySelectorAll('.split')) {
  const across = bar.dataset.axis === 'x', sign = 'reverse' in bar.dataset ? -1 : 1;
  // The panel that the bar sizes is before it, or after it when reversed.
  const panel = () => sign > 0 ? bar.previousElementSibling : bar.nextElementSibling;
  const size = () => panel().getBoundingClientRect()[across ? 'width' : 'height'];
  const set = value => {
    const whole = bar.parentElement.getBoundingClientRect()[across ? 'width' : 'height'];
    const wanted = Math.round(Math.max(60, Math.min(value, whole * (across ? 0.45 : 0.6))));
    sizes[bar.dataset.size] = wanted;
    root.style.setProperty(bar.dataset.size, `${wanted}px`);
    try { localStorage.setItem(key, JSON.stringify(sizes)); } catch { /* not kept */ }
  };
  bar.onpointerdown = e => {
    e.preventDefault();
    bar.setPointerCapture(e.pointerId);
    const from = across ? e.clientX : e.clientY, start = size();
    bar.onpointermove = move => set(start + sign * ((across ? move.clientX : move.clientY) - from));
  };
  bar.onlostpointercapture = () => { bar.onpointermove = null; };
  bar.onkeydown = e => {
    const step = { ArrowRight: 20, ArrowDown: 20, ArrowLeft: -20, ArrowUp: -20 }[e.key];
    if (!step) return;
    e.preventDefault();
    set(size() + sign * step);
  };
}
