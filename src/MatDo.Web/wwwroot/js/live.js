/* MatDo: the open window stays up to date (GET /api/app/events, Server-Sent Events, LiveService). A task that comes in by the webhook (dictated with a
   shortcut) or a change made on another device makes the lists of this window reload at once, but never while someone is typing, has a dialog or a
   panel open or drags a row: then it waits until that is done. After the reload the new task is marked for a moment and, from the webhook, named in a note.
   The stream is open only while the window is visible; a window that was in the background compares the fingerprint of its lists when it comes back
   (GET /api/app/stamp) and reloads only when something changed. */
(function () {
  'use strict';

  if (!window.EventSource || !window.MatDoHost || !window.MatDoHost.person) { return; }
  // only pages that show tasks
  if (!document.querySelector('.md-tasks, .md-view')) { return; }

  var TEXTS = (function () { try { return JSON.parse(document.getElementById('md-texts').textContent); } catch (e) { return {}; } })();
  function t(key, a) { return (TEXTS[key] || key).replace('{0}', a === undefined ? '' : a); }
  var NOTE = 'md-live-note';

  // ---- after a reload: mark the task and say where it came from -----------------------------------------------------------
  (function () {
    var note = null;
    try { note = JSON.parse(sessionStorage.getItem(NOTE) || 'null'); sessionStorage.removeItem(NOTE); } catch (e) { /* private mode */ }
    if (!note) { return; }
    var row = note.task ? document.querySelector('[data-task="' + note.task + '"]') : null;
    if (row) {
      row.classList.add('md-task--new');
      setTimeout(function () { row.classList.remove('md-task--new'); }, 2600);
    }
    if (note.source === 'webhook' && note.title && window.MatUi && MatUi.toast) {
      setTimeout(function () { MatUi.toast(t('Js.Live.Webhook', note.title), { tone: 'info', timeout: 4000 }); }, 50);
    }
  })();

  // ---- reload when nothing is in the way --------------------------------------------------------------------------------------
  var pending = null;
  function busy() {
    var a = document.activeElement;
    if (a && (a.matches('input:not([type=checkbox]):not([type=radio]), textarea, select, [contenteditable]') )) { return true; }
    if (document.querySelector('dialog[open], .mat-itemlist.is-reordering, .md-task.is-leaving, .mat-item.is-swiping, [data-md-dragging], .md-card.is-picked, .md-day__block.is-moving')) { return true; }
    try { if (document.querySelector(':popover-open')) { return true; } } catch (e) { /* no popovers */ }
    var typed = Array.prototype.some.call(document.querySelectorAll('[data-qa-input]'), function (i) { return i.value.trim() !== ''; });
    return typed;
  }
  function reload() {
    if (!pending) { return; }
    if (busy()) { setTimeout(reload, 1000); return; }
    try { sessionStorage.setItem(NOTE, JSON.stringify(pending)); } catch (e) { /* private mode */ }
    pending = null;
    location.reload();
  }

  // ---- what the page shows: the fingerprint of the lists (GET /api/app/stamp), kept when the page opens --------------------------------------
  // A window that comes back from the background asks again and reloads only when it differs: opening the app on a phone does not rebuild a list that
  // did not change. Without an answer (no network, an old server) it reloads as before.
  var stamp = null;
  function fetchStamp() {
    return fetch(MatDoHost.api('/stamp'), { credentials: 'same-origin', headers: { 'Accept': 'application/json' }, cache: 'no-store' })
      .then(function (r) { if (!r.ok) { throw new Error(r.status); } return r.json(); })
      .then(function (d) { return d && d.stamp ? d.stamp : null; });
  }
  function keepStamp() { fetchStamp().then(function (s) { stamp = s; }, function () { stamp = null; }); }
  if (window.requestIdleCallback) { requestIdleCallback(keepStamp, { timeout: 2000 }); } else { setTimeout(keepStamp, 300); }
  // a change made in this window (tasks.js): the page shows it already, so its fingerprint is the new one
  var restamp = 0;
  document.addEventListener('md:changed', function () { clearTimeout(restamp); restamp = setTimeout(keepStamp, 400); });
  function lookAgain() {
    if (pending) { return; }
    var known = stamp;
    fetchStamp().then(function (s) {
      if (known && s === known) { return; }
      if (!pending) { pending = { task: null, title: '', source: '' }; reload(); }
    }, function () {
      // offline: nothing to fetch now (offline.js says so); online but no answer: as before
      if (navigator.onLine && !pending) { pending = { task: null, title: '', source: '' }; reload(); }
    });
  }

  // ---- the stream ---------------------------------------------------------------------------------------------------------------
  var source = null;
  var hiddenAt = 0;
  function open() {
    if (source) { return; }
    source = new EventSource(MatDoHost.api('/events?tab=') + encodeURIComponent(window.MatDoTab || ''));
    source.addEventListener('tasks', function (e) {
      var data = {};
      try { data = JSON.parse(e.data); } catch (x) { /* an empty note */ }
      var first = !pending;
      pending = { task: data.task || null, title: data.title || '', source: data.source || '' };
      if (first) { setTimeout(reload, 150); } // a few changes in a row are one reload
    });
  }
  function close() { if (source) { source.close(); source = null; } }

  document.addEventListener('visibilitychange', function () {
    if (document.hidden) { hiddenAt = Date.now(); close(); return; }
    open();
    // what came while the window was away (its stream was closed): look again, and reload only when the lists changed
    if (hiddenAt && Date.now() - hiddenAt > 5000) { lookAgain(); }
    hiddenAt = 0;
  });
  window.addEventListener('pagehide', close);
  if (!document.hidden) { open(); }
})();
