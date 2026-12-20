/* Broudo Holdings — site behaviour (no dependencies) */
(function () {
  'use strict';

  /* ---------- Header over the hero: dark once the page scrolls ---------- */
  var overHeader = document.querySelector('.site-header--over');
  if (overHeader) {
    var onScroll = function () { overHeader.classList.toggle('is-scrolled', window.scrollY > 40); };
    window.addEventListener('scroll', onScroll, { passive: true });
    onScroll();
  }

  /* ---------- Mobile menu ---------- */
  var header = document.querySelector('.site-header');
  var toggle = document.querySelector('.nav-toggle');
  if (header && toggle) {
    toggle.addEventListener('click', function () {
      var open = header.classList.toggle('is-open');
      toggle.setAttribute('aria-expanded', open ? 'true' : 'false');
    });
  }

  /* ---------- Projects page: filters + grid/map view ---------- */
  var filterRoot = document.querySelector('[data-filters]');
  if (filterRoot) {
    var state = { market: 'All', type: 'All', status: 'All' };
    var cards = Array.prototype.slice.call(document.querySelectorAll('[data-project]'));
    var count = document.querySelector('[data-count]');
    var empty = document.querySelector('[data-empty]');

    var apply = function () {
      var shown = 0;
      cards.forEach(function (card) {
        var ok = ['market', 'type', 'status'].every(function (key) {
          return state[key] === 'All' || card.dataset[key] === state[key];
        });
        card.hidden = !ok;
        if (ok) shown++;
      });
      if (count) count.textContent = shown + (shown === 1 ? ' project' : ' projects');
      if (empty) empty.hidden = shown !== 0;
      var active = ['market', 'type', 'status'].filter(function (key) { return state[key] !== 'All'; }).length;
      if (activeLabel) activeLabel.textContent = active ? '(' + active + ')' : '';
    };

    var activeLabel = filterRoot.querySelector('[data-filters-active]');
    filterRoot.querySelectorAll('select[data-filter]').forEach(function (select) {
      select.value = 'All'; // the browser may restore an old choice on Back
      select.addEventListener('change', function () {
        state[select.dataset.filter] = select.value;
        apply();
      });
    });

    // Phones: the filters fold behind one button
    var filtersToggle = filterRoot.querySelector('[data-filters-toggle]');
    if (filtersToggle) {
      filtersToggle.addEventListener('click', function () {
        var open = filterRoot.classList.toggle('is-open');
        filtersToggle.setAttribute('aria-expanded', open ? 'true' : 'false');
      });
    }

    // The filter bar sticks right under the sticky header, whose height changes with the screen
    var siteHeader = document.querySelector('.site-header');
    var setHeaderHeight = function () {
      if (siteHeader) document.documentElement.style.setProperty('--header-h', siteHeader.offsetHeight + 'px');
    };
    setHeaderHeight();
    window.addEventListener('resize', setHeaderHeight);

    var viewBtns = document.querySelectorAll('[data-view]');
    var grid = document.querySelector('[data-grid]');
    var map = document.querySelector('[data-map]');
    viewBtns.forEach(function (btn) {
      btn.addEventListener('click', function () {
        var isMap = btn.dataset.view === 'map';
        viewBtns.forEach(function (b) { b.setAttribute('aria-pressed', b === btn ? 'true' : 'false'); });
        if (grid) grid.hidden = isMap;
        if (map) map.hidden = !isMap;
      });
    });

    apply();
  }

  /* ---------- Before / after slider ---------- */
  document.querySelectorAll('[data-compare]').forEach(function (el) {
    var range = el.querySelector('input[type="range"]');
    if (!range) return;
    var set = function () { el.style.setProperty('--pos', range.value + '%'); };
    range.addEventListener('input', set);
    set();
  });

  /* ---------- Forms (demo only) ----------
     Replace with your real form handler (Formspree, Netlify Forms,
     your CMS, or a server endpoint). Until then this just shows a
     thank-you message without sending anything. */
  document.querySelectorAll('form[data-demo-form]').forEach(function (form) {
    form.addEventListener('submit', function (e) {
      e.preventDefault();
      form.classList.add('is-sent');
      form.reset();
    });
  });

  /* ---------- Gallery: click a photo to see it large in the middle of the page ---------- */
  var galleryImages = Array.prototype.slice.call(document.querySelectorAll('.gallery .ph__img'));
  if (galleryImages.length && typeof HTMLDialogElement === 'function') {
    var box = document.createElement('dialog');
    box.className = 'lightbox';
    box.setAttribute('aria-label', 'Photo viewer');
    box.innerHTML =
      '<img class="lightbox__img" alt="">' +
      '<button type="button" class="lightbox__btn lightbox__close" aria-label="Close">&times;</button>' +
      (galleryImages.length > 1
        ? '<button type="button" class="lightbox__btn lightbox__prev" aria-label="Previous photo">&#8249;</button>' +
          '<button type="button" class="lightbox__btn lightbox__next" aria-label="Next photo">&#8250;</button>' +
          '<span class="lightbox__count"></span>'
        : '');
    document.body.appendChild(box);
    var big = box.querySelector('.lightbox__img');
    var counter = box.querySelector('.lightbox__count');
    var current = 0;

    var show = function (index) {
      current = (index + galleryImages.length) % galleryImages.length;
      var source = galleryImages[current];
      big.src = source.currentSrc || source.src;
      big.alt = source.alt;
      if (counter) counter.textContent = (current + 1) + ' / ' + galleryImages.length;
    };

    galleryImages.forEach(function (img, index) {
      var tile = img.parentElement;
      tile.classList.add('is-zoomable');
      tile.setAttribute('role', 'button');
      tile.setAttribute('tabindex', '0');
      tile.setAttribute('aria-label', 'Open photo' + (img.alt ? ': ' + img.alt : ''));
      var open = function () { show(index); box.showModal(); };
      tile.addEventListener('click', open);
      tile.addEventListener('keydown', function (event) {
        if (event.key === 'Enter' || event.key === ' ') { event.preventDefault(); open(); }
      });
    });

    box.querySelector('.lightbox__close').addEventListener('click', function () { box.close(); });
    if (galleryImages.length > 1) {
      box.querySelector('.lightbox__prev').addEventListener('click', function () { show(current - 1); });
      box.querySelector('.lightbox__next').addEventListener('click', function () { show(current + 1); });
      box.addEventListener('keydown', function (event) {
        if (event.key === 'ArrowLeft') show(current - 1);
        if (event.key === 'ArrowRight') show(current + 1);
      });
      var startX = null;
      box.addEventListener('touchstart', function (event) { startX = event.touches[0].clientX; }, { passive: true });
      box.addEventListener('touchend', function (event) {
        if (startX === null) return;
        var dx = event.changedTouches[0].clientX - startX;
        if (Math.abs(dx) > 50) show(current + (dx < 0 ? 1 : -1));
        startX = null;
      });
    }
    // A click on the dark area around the photo closes the viewer
    box.addEventListener('click', function (event) { if (event.target === box) box.close(); });
  }

  /* ---------- Footer year ---------- */
  document.querySelectorAll('[data-year]').forEach(function (el) {
    el.textContent = new Date().getFullYear();
  });
})();
