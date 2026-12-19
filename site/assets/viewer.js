// A four-photo illustration. No local files, uploads, storage or telemetry.
(() => {
  const demo = document.getElementById('demo');
  const thumbnails = Array.from(demo.querySelectorAll('[data-shot]'));
  const image = document.getElementById('main-photo');
  const zoom = document.getElementById('zoom');
  const pick = document.getElementById('pick');
  const counter = document.getElementById('index');
  const picked = new Set();
  let current = 0;
  let enlarged = false;

  function draw() {
    const shot = thumbnails[current];
    const src = shot.querySelector('img').src;
    if (image.src !== src) image.src = src;
    image.alt = shot.getAttribute('aria-label');
    counter.textContent = '0' + (current + 1) + ' / 04';
    image.dataset.index = String(current);
    zoom.setAttribute('aria-pressed', String(enlarged));
    zoom.querySelector('span').textContent = enlarged ? '−' : '＋';
    pick.setAttribute('aria-pressed', String(picked.has(current)));
    thumbnails.forEach((button, index) => {
      button.setAttribute('aria-pressed', String(current === index));
      button.classList.toggle('picked', picked.has(index));
    });
  }
  thumbnails.forEach((button, index) => button.addEventListener('click', () => {
    current = index;
    draw();
  }));
  zoom.addEventListener('click', () => {
    enlarged = !enlarged;
    draw();
  });
  pick.addEventListener('click', () => {
    if (picked.has(current)) picked.delete(current);
    else picked.add(current);
    draw();
  });
  demo.addEventListener('keydown', event => {
    if (event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return;
    if (event.key === 'Escape' && enlarged) {
      enlarged = false;
      draw();
    } else if (event.key === 'ArrowLeft' || event.key === 'ArrowRight') {
      event.preventDefault();
      const delta = event.key === 'ArrowRight' ? 1 : -1;
      thumbnails[(current + delta + thumbnails.length) % thumbnails.length].click();
      thumbnails[current].focus({preventScroll: true});
    }
  });
  draw();
  demo.classList.add('live');
})();
