/* MatDo: the timeline of a day (Pages/Shared/_Timeline.cshtml; the drag itself is drag.js).

   - The scale comes from the server (data-points: "minute:top" of every point, DayPlan of the domain): an hour with something in it is higher than a free one.
     It does not change while a task is dragged; the page is drawn anew after the drop.
   - A task dragged to a time: POST /api/app/tasks/{id}/plan { date, time } – a repeating one just this once, one of a team nobody has taken becomes the
     person's; dragged beside the timeline: time null. A frame shows where it would stand (quarters of an hour).
   - The lower edge of a block (data-day-length) changes its length: POST /api/app/tasks/{id}/duration { minutes }.
   - The arrow keys on the two handles do the same: 15 minutes a press, saved after a short pause (Enter: at once, Escape: put back).
   - Free time (data-day-add) opens the quick add at its start. The line of the time it is moves every half a minute. */
(function () {
  'use strict';

  var root = document.querySelector('[data-timeline]');
  if (!root) { return; }

  var TEXTS = (function () { try { return JSON.parse(document.getElementById('md-texts').textContent); } catch (e) { return {}; } })();
  function t(key, a) { return (TEXTS[key] || key).replace('{0}', a === undefined ? '' : a); }
  function toast(message, tone) { if (window.MatUi && window.MatUi.toast) { window.MatUi.toast(message, { tone: tone || 'success', timeout: 4000 }); } }
  function toastAfterReload(message) { try { sessionStorage.setItem('md-toast', message); } catch (e) { /* private mode */ } location.reload(); }

  function post(url, body) {
    if (!navigator.onLine) { return Promise.reject(new Error('offline')); }
    return fetch(url, {
      method: 'POST', credentials: 'same-origin',
      headers: { 'X-MatDo-Request': '1', 'X-MatDo-Tab': window.MatDoTab || '', 'Accept': 'application/json', 'Content-Type': 'application/json' },
      body: JSON.stringify(body)
    }).then(function (r) {
      if (!r.ok) { throw new Error(r.status); }
      document.dispatchEvent(new CustomEvent('md:changed'));
      return r.json();
    });
  }

  var STEP = 15, DEFAULT = 30;
  var day = root.getAttribute('data-timeline');
  var track = root.querySelector('[data-day-track]');
  var tray = root.querySelector('[data-day-tray]');
  var live = root.querySelector('[data-day-live]');
  var points = root.getAttribute('data-points').split(' ').map(function (p) { var x = p.split(':'); return { minute: +x[0], top: +x[1] }; });
  var FROM = points[0].minute, TO = points[points.length - 1].minute;

  // ---- the scale: as DayLayout.TopOf and MinuteAt of the domain ----------------------------------------------------------
  function topOf(minute) {
    for (var i = 1; i < points.length; i++) {
      var a = points[i - 1], b = points[i];
      if (minute <= b.minute) { return a.top + (b.top - a.top) * Math.max(0, Math.min(minute, b.minute) - a.minute) / (b.minute - a.minute); }
    }
    return points[points.length - 1].top;
  }
  function minuteAt(top) {
    var minute = TO;
    for (var i = 1; i < points.length; i++) {
      var a = points[i - 1], b = points[i];
      if (top <= b.top) { minute = a.minute + (b.minute - a.minute) * Math.max(0, top - a.top) / (b.top - a.top); break; }
    }
    return Math.max(FROM, Math.min(TO, Math.floor(minute / STEP + 0.5) * STEP));
  }
  function pad(n) { return (n < 10 ? '0' : '') + n; }
  function clock(minute) { return pad(Math.floor(minute / 60) % 24) + ':' + pad(minute % 60); }
  function lengthOf(el) { return parseInt(el.getAttribute('data-minutes'), 10) || 0; }
  function spanText(start, minutes) { return window.MatDoPick.span(clock(start), minutes || ''); }
  function titleOf(el) { return el.querySelector('.md-task__title').textContent.trim(); }

  // ---- the frame of a new place --------------------------------------------------------------------------------------------
  var place = null;
  function showPlace(start, minutes) {
    if (!place) {
      place = document.createElement('div');
      place.className = 'md-day__place';
      place.setAttribute('aria-hidden', 'true');
      place.appendChild(document.createElement('span'));
    }
    if (!place.parentNode) { track.appendChild(place); }
    var top = topOf(start);
    place.style.top = top + 'px';
    place.style.height = Math.max(20, topOf(Math.min(start + (minutes || DEFAULT), TO)) - top) + 'px';
    place.firstChild.textContent = spanText(start, minutes);
  }
  function clear() { if (place && place.parentNode) { place.remove(); } }

  // ---- saving -----------------------------------------------------------------------------------------------------------------
  function plan(el, start) {
    return post(MatDoHost.api('/tasks/') + el.getAttribute('data-task') + '/plan', { date: day, time: start === null ? null : clock(start) }).then(function (data) {
      toastAfterReload(data.taken ? t('Js.Day.Taken', titleOf(el)) : data.once ? t('Js.Day.Once', data.time) : t('Js.Task.Due', data.dueText));
    });
  }
  function setLength(el, minutes) {
    return post(MatDoHost.api('/tasks/') + el.getAttribute('data-task') + '/duration', { minutes: minutes }).then(function (data) { toastAfterReload(t('Js.Day.Length', data.text)); });
  }

  // ---- for drag.js: where the task in the hand would go; top = the pointer, for a block of the timeline its upper edge ----------
  function target(el, under, top) {
    if (!under || !under.closest) { return null; }
    var start = el.hasAttribute('data-start') ? parseInt(el.getAttribute('data-start'), 10) : null;
    if (under.closest('[data-day-track], .md-day__plan')) {
      var minute = Math.min(minuteAt(top - track.getBoundingClientRect().top), 1440 - STEP);
      if (minute === start) { return null; }
      showPlace(minute, lengthOf(el));
      return { el: null, name: spanText(minute, lengthOf(el)), run: function () { return plan(el, minute); } };
    }
    if (start !== null && under.closest('[data-day-tray]')) {
      return { el: tray, name: tray.getAttribute('data-drop-name'), run: function () { return plan(el, null); } };
    }
    return null;
  }
  window.MatDoDay = { target: target, clear: clear };

  // ---- the length, by the lower edge --------------------------------------------------------------------------------------------
  function label(el, text) { el.querySelector('.md-day__time').textContent = text; }
  function showLength(el, start, minutes) {
    el.classList.add('is-moving');
    el.style.height = Math.max(20, topOf(Math.min(start + minutes, TO)) - topOf(start) - 2) + 'px';
    label(el, spanText(start, minutes));
  }
  function restore(el) {
    el.classList.remove('is-moving');
    el.style.height = '';
    label(el, spanText(parseInt(el.getAttribute('data-start'), 10), lengthOf(el)));
    clear();
  }
  var pull = null;
  function endPull(save) {
    var p = pull;
    pull = null;
    if (!save || p.minutes === null || p.minutes === lengthOf(p.el)) { restore(p.el); return; }
    setLength(p.el, p.minutes).catch(function () { restore(p.el); toast(t('Js.Task.Failed'), 'danger'); });
  }
  root.addEventListener('pointerdown', function (e) {
    var edge = e.target.closest('[data-day-length]');
    if (!edge || e.button !== 0 || pull) { return; }
    e.preventDefault();
    edge.focus({ preventScroll: true });
    edge.setPointerCapture(e.pointerId);
    pull = { el: edge.closest('[data-task]'), id: e.pointerId, y: e.clientY, minutes: null };
    pull.start = parseInt(pull.el.getAttribute('data-start'), 10);
  });
  root.addEventListener('pointermove', function (e) {
    if (!pull || e.pointerId !== pull.id || (pull.minutes === null && Math.abs(e.clientY - pull.y) < 4)) { return; }
    pull.minutes = Math.max(STEP, minuteAt(e.clientY - track.getBoundingClientRect().top) - pull.start);
    showLength(pull.el, pull.start, pull.minutes);
  });
  root.addEventListener('pointerup', function (e) { if (pull && e.pointerId === pull.id) { endPull(true); } });
  root.addEventListener('pointercancel', function (e) { if (pull && e.pointerId === pull.id) { endPull(false); } });

  // ---- the arrow keys on the handles ------------------------------------------------------------------------------------------------
  var FOCUS = 'md-day-focus';
  var nudge = null;
  function saveNudge() {
    var n = nudge;
    if (!n) { return; }
    clearTimeout(n.timer);
    nudge = null;
    if (n.move ? n.start === n.from : n.minutes === lengthOf(n.el)) { restore(n.el); return; }
    // the page is drawn anew: the handle has the focus again
    try { sessionStorage.setItem(FOCUS, JSON.stringify({ task: n.el.getAttribute('data-task'), handle: n.move ? 'data-day-move' : 'data-day-length' })); } catch (e) { /* private mode */ }
    (n.move ? plan(n.el, n.start) : setLength(n.el, n.minutes)).catch(function () {
      try { sessionStorage.removeItem(FOCUS); } catch (e) { /* private mode */ }
      restore(n.el);
      toast(t('Js.Task.Failed'), 'danger');
    });
  }
  root.addEventListener('keydown', function (e) {
    if (e.key === 'Escape' && pull) { e.preventDefault(); endPull(false); return; }
    var handle = e.target.closest('[data-day-move], [data-day-length]');
    if (!handle) { return; }
    if (nudge && e.key === 'Escape') { e.preventDefault(); clearTimeout(nudge.timer); restore(nudge.el); nudge = null; return; }
    if (nudge && e.key === 'Enter') { e.preventDefault(); saveNudge(); return; }
    if (e.key !== 'ArrowUp' && e.key !== 'ArrowDown') { return; }
    e.preventDefault();
    var by = e.key === 'ArrowUp' ? -1 : 1;
    if (!nudge) {
      var el = handle.closest('[data-task]'), from = parseInt(el.getAttribute('data-start'), 10);
      nudge = { el: el, move: handle.hasAttribute('data-day-move'), from: from, start: from, minutes: lengthOf(el) || DEFAULT };
    }
    var n = nudge;
    // to the next quarter of an hour in that direction
    function next(value) { return by > 0 ? (Math.floor(value / STEP) + 1) * STEP : (Math.ceil(value / STEP) - 1) * STEP; }
    if (n.move) {
      n.start = Math.max(0, Math.min(1440 - STEP, next(n.start)));
      n.el.classList.add('is-moving');
      label(n.el, spanText(n.start, lengthOf(n.el)));
      showPlace(n.start, lengthOf(n.el));
      live.textContent = spanText(n.start, lengthOf(n.el));
    } else {
      n.minutes = Math.max(STEP, Math.min(1440 - n.from, next(n.minutes)));
      showLength(n.el, n.from, n.minutes);
      live.textContent = window.MatDoPick.length(n.minutes);
    }
    clearTimeout(n.timer);
    n.timer = setTimeout(saveNudge, 900);
  });
  root.addEventListener('focusout', function (e) { if (nudge && nudge.el.contains(e.target)) { saveNudge(); } });
  (function () {
    var f = null;
    try { f = JSON.parse(sessionStorage.getItem(FOCUS) || 'null'); sessionStorage.removeItem(FOCUS); } catch (e) { /* private mode */ }
    var handle = f && root.querySelector('[data-task="' + parseInt(f.task, 10) + '"] [' + (f.handle === 'data-day-move' ? 'data-day-move' : 'data-day-length') + ']');
    if (handle) { handle.focus(); }
  })();

  // ---- free time, and the time it is ----------------------------------------------------------------------------------------------------
  root.addEventListener('click', function (e) {
    var add = e.target.closest('[data-day-add]');
    if (add && window.MatDoQuick) { window.MatDoQuick.open({ due: day, time: add.getAttribute('data-day-add') }); }
  });

  // the server drew the line in the zone of the person: it moves on by the minutes that pass, whatever zone this device has
  var line = root.querySelector('[data-day-now]');
  var began = Date.now(), first = parseInt(line.getAttribute('data-day-now'), 10);
  setInterval(function () { line.querySelector('svg').setAttribute('height', topOf(Math.min(first + Math.floor((Date.now() - began) / 60000), TO))); }, 30000);
})();
