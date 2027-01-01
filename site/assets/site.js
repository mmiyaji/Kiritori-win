// Language menu, light/dark toggle, demo video switch and GLightbox for the Kiritori intro page.
(function () {
  var root = document.documentElement;
  var english = new URLSearchParams(location.search).get('lang') === 'en';
  var EN = window.KR_EN || {};

  if (english) {
    root.lang = 'en';
    if (EN['meta.title']) document.title = EN['meta.title'];
    var description = document.querySelector('meta[name="description"]');
    if (description && EN['meta.description']) description.content = EN['meta.description'];
    document.querySelectorAll('[data-i18n]').forEach(function (el) {
      var text = EN[el.getAttribute('data-i18n')];
      if (typeof text === 'string') el.innerHTML = text;
    });
    // Images: swap -ja. for -en. and take alt / lightbox description from the dictionary.
    document.querySelectorAll('[data-img]').forEach(function (el) {
      var key = 'img.' + el.getAttribute('data-img');
      var img = el.tagName === 'IMG' ? el : el.querySelector('img');
      var link = el.tagName === 'A' ? el : el.closest('a.glightbox');
      if (link) {
        link.href = link.getAttribute('href').replace('-ja.', '-en.');
        if (EN[key]) link.setAttribute('data-description', EN[key]);
      }
      if (img) {
        img.src = img.getAttribute('src').replace('-ja.', '-en.');
        if (EN[key]) img.alt = EN[key];
      }
    });
    document.querySelectorAll('[data-en-src]').forEach(function (img) {
      img.src = img.getAttribute('data-en-src');
      if (img.closest('.store-badge')) img.alt = 'Get it from Microsoft Store';
    });
  }
  root.classList.remove('en-pending');

  // Language menu (same behaviour as the Chat Agent Bridge site)
  var current = english ? 'en' : 'ja';
  var names = { ja: '日本語', en: 'English' };
  var langButton = document.getElementById('lang');
  var langLabel = document.getElementById('lang-label');
  var langList = document.getElementById('lang-list');
  if (langButton && langLabel && langList) {
    langLabel.textContent = names[current];
    langLabel.lang = current;
    langButton.setAttribute('aria-label', (english ? 'Language: ' : '言語: ') + names[current]);
    langList.querySelectorAll('a[data-lang]').forEach(function (link) {
      var code = link.getAttribute('data-lang');
      link.href = location.pathname + (code === 'ja' ? '' : '?lang=' + code) + location.hash;
      if (code === current) link.setAttribute('aria-current', 'true');
    });
    var links = function () { return Array.prototype.slice.call(langList.querySelectorAll('a')); };
    var setOpen = function (open, focusFirst) {
      if (open) langList.querySelectorAll('a[data-lang]').forEach(function (link) {
        var code = link.getAttribute('data-lang');
        link.href = location.pathname + (code === 'ja' ? '' : '?lang=' + code) + location.hash;
      });
      langList.hidden = !open;
      langButton.setAttribute('aria-expanded', open ? 'true' : 'false');
      if (open && focusFirst) (langList.querySelector('[aria-current]') || links()[0]).focus();
    };
    langButton.addEventListener('click', function () { setOpen(langList.hidden, false); });
    langButton.addEventListener('keydown', function (e) {
      if (e.key === 'ArrowDown' || e.key === 'Enter' || e.key === ' ') { e.preventDefault(); setOpen(true, true); }
    });
    langList.addEventListener('keydown', function (e) {
      var items = links(), i = items.indexOf(document.activeElement);
      if (e.key === 'Escape') { setOpen(false); langButton.focus(); }
      else if (e.key === 'ArrowDown') { e.preventDefault(); items[(i + 1) % items.length].focus(); }
      else if (e.key === 'ArrowUp') { e.preventDefault(); items[(i - 1 + items.length) % items.length].focus(); }
    });
    document.addEventListener('click', function (e) {
      if (!langList.hidden && !e.target.closest('.langmenu')) setOpen(false);
    });
    langList.addEventListener('focusout', function (e) {
      if (!e.relatedTarget || !e.relatedTarget.closest('.langmenu')) setOpen(false);
    });
  }

  // Light / dark toggle. Default follows the OS (light when unknown).
  var themeButton = document.getElementById('theme');
  var labels = english ? ['Switch to light mode', 'Switch to dark mode'] : ['ライトモードに切り替え', 'ダークモードに切り替え'];
  function theme() { return root.dataset.theme || (matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light'); }
  function label() { themeButton.setAttribute('aria-label', theme() === 'dark' ? labels[0] : labels[1]); }
  if (themeButton) {
    label();
    themeButton.addEventListener('click', function () {
      root.dataset.theme = theme() === 'dark' ? 'light' : 'dark';
      try { localStorage.setItem('kiritori-theme', root.dataset.theme); } catch (e) { /* not persisted */ }
      label();
    });
  }

  // Sidebar navigation: retain the chosen section during smooth scrolling,
  // then follow the section beneath the page's scroll padding.
  var sidebarNav = document.querySelector('.sidebar nav');
  var navLinks = Array.prototype.slice.call(document.querySelectorAll(sidebarNav ? '.sidebar nav a[href^="#"]' : 'header nav a[href^="#"]'));
  var sections = navLinks.map(function (link) { return document.getElementById(link.getAttribute('href').slice(1)); })
    .filter(function (section) { return section; });
  var header = sidebarNav ? null : document.querySelector('header');
  function markSection(id) {
    navLinks.forEach(function (link) {
      var on = !!id && link.getAttribute('href') === '#' + id;
      link.classList.toggle('on', on);
      if (on) link.setAttribute('aria-current', 'location'); else link.removeAttribute('aria-current');
    });
  }
  function sectionInView() {
    if (window.innerHeight + window.scrollY >= document.documentElement.scrollHeight - 2) return sections[sections.length - 1].id;
    var headerBottom = header ? header.getBoundingClientRect().bottom : 0;
    var scrollPadding = window.getComputedStyle ? parseFloat(window.getComputedStyle(document.documentElement).scrollPaddingTop) || 0 : 0;
    var threshold = Math.max(headerBottom, scrollPadding) + 1;
    var currentId = sidebarNav ? sections[0].id : null;
    sections.forEach(function (section) {
      if (section.getBoundingClientRect().top <= threshold) currentId = section.id;
    });
    return currentId;
  }
  var pending = false, clicked = null, settle = 0;
  function finishScroll() {
    clearTimeout(settle);
    clicked = null;
    if (sections.length) markSection(sectionInView());
  }
  function scheduleSelection() {
    if (pending || !sections.length) return;
    pending = true;
    requestAnimationFrame(function () {
      pending = false;
      if (!clicked) markSection(sectionInView());
    });
  }
  if (sections.length) {
    window.addEventListener('scroll', function () {
      if (clicked) {
        clearTimeout(settle);
        settle = setTimeout(finishScroll, 240);
        return;
      }
      scheduleSelection();
    }, { passive: true });
    navLinks.forEach(function (link) {
      link.addEventListener('click', function (event) {
        var target = (link.getAttribute('target') || '').toLowerCase();
        if (event.defaultPrevented || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey || (target && target !== '_self') || link.hasAttribute('download')) return;
        clicked = link.getAttribute('href').slice(1);
        markSection(clicked);
        clearTimeout(settle);
        settle = setTimeout(finishScroll, 4000);
      });
    });
    window.addEventListener('scrollend', finishScroll);
    window.addEventListener('resize', scheduleSelection);
    window.addEventListener('load', scheduleSelection);
    window.addEventListener('hashchange', function () {
      if (clicked) return;
      var id = location.hash.slice(1);
      if (sections.some(function (section) { return section.id === id; })) markSection(id);
      else scheduleSelection();
    });
    window.addEventListener('popstate', function () {
      var id = location.hash.slice(1);
      if (sections.some(function (section) { return section.id === id; })) markSection(id);
      else scheduleSelection();
    });
    window.addEventListener('wheel', finishScroll, { passive: true });
    window.addEventListener('touchstart', finishScroll, { passive: true });
    window.addEventListener('keydown', function (event) {
      if (['ArrowUp', 'ArrowDown', 'PageUp', 'PageDown', 'Home', 'End', ' '].indexOf(event.key) !== -1) finishScroll();
    });
    var initialId = location.hash.slice(1);
    markSection(sections.some(function (section) { return section.id === initialId; }) ? initialId : sectionInView());
  }

  // Preserve the existing capture demo, pausing when its disclosure closes.
  var captureDemo = document.getElementById('demo');
  var demoDetails = captureDemo && captureDemo.closest('.demo-details');
  if (demoDetails) demoDetails.addEventListener('toggle', function () {
    if (!demoDetails.open) captureDemo.pause();
  });

  // Feature clips have separate native controls; only fetch a clip after its own play button.
  document.querySelectorAll('[data-demo-play]').forEach(function (button) {
    var video = document.getElementById(button.getAttribute('aria-controls'));
    if (!video) return;
    button.addEventListener('click', function () {
      video.poster = button.querySelector('img').src;
      video.src = video.getAttribute('data-src');
      button.hidden = true;
      video.hidden = false;
      video.focus({ preventScroll: true });
      var playing = video.play();
      if (playing) playing.catch(function () { /* Native controls are ready for a retry. */ });
    });
  });

  var year = document.getElementById('year');
  if (year) year.textContent = new Date().getFullYear();

  if (window.GLightbox) GLightbox({ selector: '.glightbox', touchNavigation: true, loop: true });
})();
