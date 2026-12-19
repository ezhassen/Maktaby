/* ==========================================================================
   Maktaby landing page locale loader

   The site is one page: index.html?lang=en (default) or index.html?lang=ar.
   English is the markup already in index.html; Arabic is the full translated
   document in assets/lang/ar.html. When ?lang=ar is present this module swaps
   the body, html lang/dir, title, meta tags and JSON-LD before main.js boots.

   Each language has a real, shareable URL (?lang=ar) and language links reload
   the same single page through that parameter.
   ========================================================================= */
(function () {
  'use strict';

  var params = new URLSearchParams(window.location.search);
  var lang = (params.get('lang') || 'en').toLowerCase();
  var BASE_URL = 'https://ezhassen.github.io/Maktaby/';

  if (lang !== 'ar') {
    window.maktabyLocaleReady = Promise.resolve();
    return;
  }

  // Browsers block fetch() for file:// pages, so fall back to the standalone
  // Arabic document when the site is opened straight from disk.
  if (window.location.protocol === 'file:') {
    window.location.replace('assets/lang/ar.html' + (window.location.hash || ''));
    window.maktabyLocaleReady = new Promise(function () {});
    return;
  }

  document.documentElement.classList.add('locale-loading');

  function setHeadAttr(selector, attr, value) {
    var el = document.head.querySelector(selector);
    if (el) el.setAttribute(attr, value);
  }

  function applyArabic(html) {
    var doc = new DOMParser().parseFromString(html, 'text/html');

    document.documentElement.lang = doc.documentElement.lang || 'ar';
    document.documentElement.dir = doc.documentElement.dir || 'rtl';
    document.title = doc.title;

    ['description'].forEach(function (key) {
      var src = doc.head.querySelector('meta[name="' + key + '"]') ||
                doc.querySelector('meta[name="' + key + '"]');
      if (!src) return;
      var dst = document.head.querySelector('meta[name="' + key + '"]');
      if (!dst) {
        dst = document.createElement('meta');
        dst.setAttribute('name', key);
        document.head.appendChild(dst);
      }
      dst.setAttribute('content', src.getAttribute('content') || '');
    });

    ['og:title', 'og:description', 'og:image:alt', 'og:locale'].forEach(function (key) {
      var src = doc.head.querySelector('meta[property="' + key + '"]') ||
                doc.querySelector('meta[property="' + key + '"]');
      if (!src) return;
      var dst = document.head.querySelector('meta[property="' + key + '"]');
      if (!dst) {
        dst = document.createElement('meta');
        dst.setAttribute('property', key);
        document.head.appendChild(dst);
      }
      dst.setAttribute('content', src.getAttribute('content') || '');
    });

    var alternate = document.head.querySelector('meta[property="og:locale:alternate"]');
    if (!alternate) {
      alternate = document.createElement('meta');
      alternate.setAttribute('property', 'og:locale:alternate');
      document.head.appendChild(alternate);
    }
    alternate.setAttribute('content', 'en_US');

    setHeadAttr('link[rel="canonical"]', 'href', BASE_URL + '?lang=ar');
    setHeadAttr('meta[property="og:url"]', 'content', BASE_URL + '?lang=ar');

    var srcLd = doc.head.querySelector('script[type="application/ld+json"]') ||
                doc.querySelector('script[type="application/ld+json"]');
    var dstLd = document.head.querySelector('script[type="application/ld+json"]');
    if (srcLd && dstLd) {
      dstLd.textContent = srcLd.textContent;
    }

    var body = doc.body.cloneNode(true);
    Array.prototype.forEach.call(body.querySelectorAll('script'), function (script) {
      script.parentNode.removeChild(script);
    });
    document.body.className = body.className;
    document.body.innerHTML = body.innerHTML;

    if (window.location.hash) {
      try {
        var id = decodeURIComponent(window.location.hash.slice(1));
        var target = document.getElementById(id);
        if (target) target.scrollIntoView();
      } catch (e) { /* malformed fragment: leave the page at the top */ }
    }
  }

  window.maktabyLocaleReady = fetch('assets/lang/ar.html', { cache: 'no-cache' })
    .then(function (res) {
      if (!res.ok) throw new Error('HTTP ' + res.status);
      return res.text();
    })
    .then(applyArabic)
    .catch(function (err) {
      if (window.console && console.debug) {
        console.debug('[maktaby] locale load skipped:', err.message);
      }
    })
    .then(function () {
      document.documentElement.classList.remove('locale-loading');
    });
})();
