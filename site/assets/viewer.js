// The cover and download link paint before the small, silent recording loads.
(() => {
  const video = document.getElementById('flip');
  if (!video) return;
  const toggle = document.getElementById('toggle-flip');
  const player = document.getElementById('player');
  const motion = matchMedia('(prefers-reduced-motion: reduce)');
  const connection = navigator.connection;
  const allowAuto = () => !motion.matches && !connection?.saveData &&
    !['slow-2g', '2g', '3g'].includes(connection?.effectiveType);
  // Manual pause is sticky across scroll, visibility and modal changes.
  let requested = null;
  let painted = false;
  let visible = false;

  // First frame of each photo in the 30 fps capture, including two steps back.
  const cuts = [0, 16, 18, 22, 25, 27, 31, 33, 36, 40, 42, 46, 62, 71];
  const position = document.getElementById('position');
  const track = document.querySelector('.track');
  function showPosition(time) {
    const frame = Math.round(time * 30);
    let step = cuts.length;
    while (step > 1 && frame < cuts[step - 1]) step--;
    const photo = step <= 12 ? step : 24 - step;
    const label = String(photo).padStart(2, '0') + ' / 12';
    if (position.textContent !== label) {
      position.textContent = label;
      track.style.setProperty('--at', photo / 12 * 100 + '%');
    }
  }
  if (video.requestVideoFrameCallback) {
    function nextFrame(_, info) {
      showPosition(info.mediaTime);
      video.requestVideoFrameCallback(nextFrame);
    }
    video.requestVideoFrameCallback(nextFrame);
  } else {
    video.addEventListener('timeupdate', () => showPosition(video.currentTime));
  }

  function reflect() {
    toggle.classList.toggle('playing', !video.paused);
    toggle.setAttribute('aria-label', video.paused ? toggle.dataset.play : toggle.dataset.pause);
  }
  function update() {
    const shouldPlay = requested ?? (painted && allowAuto());
    if (!shouldPlay || !visible || document.hidden || player.open) {
      video.pause();
      return;
    }
    if (!video.paused) return;
    video.muted = true;
    if (!video.hasAttribute('src')) video.src = video.dataset.src;
    video.play().catch(error => {
      if (error.name !== 'AbortError') requested = false;
      reflect();
    });
  }
  video.addEventListener('play', reflect);
  video.addEventListener('pause', reflect);
  video.addEventListener('error', () => {
    requested = false;
    toggle.hidden = true;
    video.removeAttribute('src');
    video.load();
    showPosition(0);
  });
  toggle.addEventListener('click', () => {
    requested = video.paused;
    update();
  });
  reflect();
  toggle.hidden = false;
  document.addEventListener('visibilitychange', update);
  motion.addEventListener?.('change', update);
  connection?.addEventListener?.('change', update);
  new MutationObserver(update).observe(player, {attributes: true, attributeFilter: ['open']});
  if ('IntersectionObserver' in window) {
    new IntersectionObserver(entries => {
      visible = entries[entries.length - 1].isIntersecting;
      update();
    }).observe(video);
  } else {
    visible = true;
  }
  function ready() {
    painted = true;
    update();
  }
  window.addEventListener('load', () => {
    // Even two animation frames can run before the first pixels are presented.
    if (window.PerformanceObserver?.supportedEntryTypes?.includes('paint')) {
      const observer = new PerformanceObserver(list => {
        if (!list.getEntriesByName('first-contentful-paint').length) return;
        observer.disconnect();
        ready();
      });
      observer.observe({type: 'paint', buffered: true});
    } else {
      requestAnimationFrame(() => requestAnimationFrame(ready));
    }
  }, {once: true});
})();

// Keep the four large JPEGs outside the initial page load.
(() => {
  const demo = document.getElementById('demo');
  function mount() {
    demo.replaceChildren(demo.querySelector('template').content);
    setupPicker(demo);
  }
  if (!('IntersectionObserver' in window)) return mount();
  new IntersectionObserver((entries, observer) => {
    if (entries.some(entry => entry.isIntersecting)) {
      observer.disconnect();
      mount();
    }
  }, {rootMargin: '320px'}).observe(demo);
})();

// A four-photo illustration. No local files, uploads, storage or telemetry.
function setupPicker(demo) {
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
}

// The links also work without JS. Attach only the chosen MP4, on user input.
(() => {
  const player = document.getElementById('player');
  if (!player || !player.showModal) return;
  const video = player.querySelector('video');
  const direct = player.querySelector('.open-file');
  const title = document.getElementById('clip-title');
  for (const clip of document.querySelectorAll('#videos .clip')) {
    clip.setAttribute('aria-haspopup', 'dialog');
    clip.addEventListener('click', event => {
      if (event.button || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
      event.preventDefault();
      title.textContent = clip.querySelector('h3').textContent;
      direct.href = clip.href;
      video.poster = clip.querySelector('img').src;
      player.showModal();
      video.src = clip.href;
      // Native controls and the file link remain available if playback is blocked.
      video.play().catch(() => {});
    });
  }
  player.querySelector('button').addEventListener('click', () => player.close());
  player.addEventListener('click', event => {
    if (event.target === player) player.close();
  });
  player.addEventListener('close', () => {
    if (player.open) return;
    video.pause();
    video.removeAttribute('src');
    video.load();
  });
})();
