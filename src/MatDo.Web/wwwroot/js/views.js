/* MatDo: the board and the calendar of a project (Pages/Projects/_Board.cshtml, Shared/_TaskCalendar.cshtml) and of all tasks (Pages/Tasks/_ProjectBoard.cshtml).

   - Board: a card moves by its handle (any pointer; with a mouse also by the card itself): into another column = another section, within a column = the
     order (POST /api/app/tasks/{id}/move { sectionId, ids }: the section, then the order of that column). With the keyboard: Space or Enter on the handle
     picks the card up, the arrow keys move it (left/right: the next column), Space or Enter puts it down, Escape takes it back; a live region says where it is.
     On the board of all tasks a column is a project (data-board-project, POST /api/app/tasks/{id}/project) and the order is the one of the sorting.
   - Calendar: a task is dragged onto a day (a mouse at once, a finger after holding it still for a moment) – POST /api/app/tasks/{id}/due: the day changes,
     its time and repetition stay (a repeating task moves only this date) – or onto "No date" (the date goes). The later dates of a repeating task are only
     shown. The number of a day opens the quick add with that day; on a phone the month is compact: a tap chooses the day, whose list stands under it.
   - The pointer (the card in the hand, the menu as a target) is drag.js's: it uses MatDoBoard and MatDoCalendar from here. */
(function () {
  'use strict';

  var board = document.querySelector('[data-board]');
  var cal = document.querySelector('[data-cal]');
  if (!board && !cal) { return; }

  var TEXTS = (function () { try { return JSON.parse(document.getElementById('md-texts').textContent); } catch (e) { return {}; } })();
  function t(key, a, b) { return (TEXTS[key] || key).replace('{0}', a === undefined ? '' : a).replace('{1}', b === undefined ? '' : b); }
  function toast(message, tone) { if (window.MatUi && window.MatUi.toast) { window.MatUi.toast(message, { tone: tone || 'success', timeout: 4000 }); } }
  function toastAfterReload(message) { try { sessionStorage.setItem('md-toast', message); } catch (e) { /* private mode */ } location.reload(); }

  function post(url, body) {
    if (!navigator.onLine) { return Promise.reject(new Error('offline')); }
    return fetch(url, {
      method: 'POST', credentials: 'same-origin',
      headers: { 'X-MatDo-Request': '1', 'X-MatDo-Tab': window.MatDoTab || '', 'Accept': 'application/json', 'Content-Type': 'application/json' },
      body: JSON.stringify(body || {})
    }).then(function (r) {
      if (!r.ok) { throw new Error(r.status); }
      document.dispatchEvent(new CustomEvent('md:changed'));
      return r.json();
    });
  }

  function titleOf(el) { var x = el.querySelector('.md-task__title'); return x ? x.textContent.trim() : ''; }

  // a live region for what the keyboard does
  var live = document.createElement('div');
  live.className = 'mat-sr-only';
  live.setAttribute('aria-live', 'assertive');
  document.body.appendChild(live);
  function say(text) { live.textContent = ''; setTimeout(function () { live.textContent = text; }, 30); }

  // ---- the board ---------------------------------------------------------------------------------------------------
  function cardsOf(list) { return Array.prototype.slice.call(list.querySelectorAll(':scope > [data-drag-task="board"]')); }
  function columnName(list) { var h = list.closest('[data-board-col]').querySelector('.md-board__title'); return h ? (h.querySelector('[data-board-name]') || h.firstChild).textContent.trim() : ''; }
  function counts() {
    Array.prototype.forEach.call(document.querySelectorAll('[data-board-col]'), function (col) {
      var n = col.querySelector('[data-board-count]'), list = col.querySelector('[data-board-list]');
      if (n && list) { n.textContent = cardsOf(list).length; }
    });
  }

  // the card was put down: its section (when it changed) and the order of its column are saved; a failure puts it back
  function commitCard(card, from) {
    var list = card.parentNode;
    card.mdHome = null;
    if (list === from.list && card.nextElementSibling === from.next) { return; }
    counts();
    var project = list.getAttribute('data-board-project');
    if (project) {
      // the board of all tasks: a column is a project, the order is the one of the sorting (the page is drawn anew)
      post(MatDoHost.api('/tasks/') + card.getAttribute('data-task') + '/project', { projectId: parseInt(project, 10) })
        .then(function () { toastAfterReload(t('Js.Board.Moved', titleOf(card))); })
        .catch(function () { restoreCard(card, from); toast(t('Js.Board.Failed'), 'danger'); });
      return;
    }
    var section = list.getAttribute('data-section');
    var ids = cardsOf(list).map(function (c) { return parseInt(c.getAttribute('data-task'), 10); });
    post(MatDoHost.api('/tasks/') + card.getAttribute('data-task') + '/move', { sectionId: section ? parseInt(section, 10) : null, ids: ids })
      .then(function () { if (list !== from.list) { toast(t('Js.Board.Moved', titleOf(card))); } })
      .catch(function () { restoreCard(card, from); toast(t('Js.Board.Failed'), 'danger'); });
  }
  function restoreCard(card, from) { card.mdHome = null; from.list.insertBefore(card, from.next && from.next.parentNode === from.list ? from.next : null); counts(); }

  // where a card dragged to (x, y) goes: the column under the pointer, before the first card whose middle is below it
  function placeCard(card, x, y) {
    var under = document.elementFromPoint(x, y);
    var col = under && under.closest ? under.closest('[data-board-col]') : null;
    var list = col ? col.querySelector('[data-board-list]') : null;
    if (!list) { return; }
    var before = null;
    cardsOf(list).some(function (c) {
      if (c === card) { return false; }
      var r = c.getBoundingClientRect();
      if (y < r.top + r.height / 2) { before = c; return true; }
      return false;
    });
    if (list.hasAttribute('data-board-project')) {
      // within its own project the card stays where the sorting has it
      if (!card.mdHome) { card.mdHome = { list: card.parentNode, next: card.nextElementSibling }; }
      if (list === card.mdHome.list) { before = card.mdHome.next; }
    }
    if (card.parentNode !== list || card.nextElementSibling !== before) { list.insertBefore(card, before); }
  }

  // the keyboard: Space/Enter picks up and puts down, arrows move, Escape takes back
  var picked = null, moving = false;
  function where(card) { var list = card.parentNode; return t('Js.Board.Where', columnName(list), cardsOf(list).indexOf(card) + 1); }
  if (board) {
    board.addEventListener('keydown', function (e) {
      var handle = e.target.closest && e.target.closest('[data-board-handle]');
      if (!handle) { return; }
      var card = handle.closest('[data-drag-task]');
      var key = e.key;
      if (!picked) {
        if (key === ' ' || key === 'Enter') {
          e.preventDefault();
          picked = { card: card, from: { list: card.parentNode, next: card.nextElementSibling } };
          card.classList.add('is-picked');
          say(t('Js.Board.Picked', titleOf(card)) + ' ' + where(card));
        }
        return;
      }
      if (picked.card !== card) { return; }
      // moving the card in the page takes the focus from its handle for a moment: that is no leaving (focusout below)
      moving = true;
      setTimeout(function () { moving = false; }, 0);
      var list = card.parentNode, cards = cardsOf(list), i = cards.indexOf(card);
      if (list.hasAttribute('data-board-project') && (key === 'ArrowUp' || key === 'ArrowDown')) { e.preventDefault(); return; }
      if (key === 'ArrowUp' && i > 0) { list.insertBefore(card, cards[i - 1]); }
      else if (key === 'ArrowDown' && i < cards.length - 1) { list.insertBefore(card, cards[i + 1].nextElementSibling); }
      else if (key === 'ArrowLeft' || key === 'ArrowRight') {
        var lists = Array.prototype.slice.call(board.querySelectorAll('[data-board-list]'));
        var other = lists[lists.indexOf(list) + (key === 'ArrowLeft' ? -1 : 1)];
        if (other) {
          var there = cardsOf(other);
          other.insertBefore(card, there[Math.min(i, there.length)] || null);
          card.closest('[data-board-col]').scrollIntoView({ block: 'nearest', inline: 'nearest', behavior: 'smooth' });
        }
      }
      else if (key === ' ' || key === 'Enter') {
        e.preventDefault();
        var p = picked; picked = null;
        card.classList.remove('is-picked');
        commitCard(card, p.from);
        handle.focus();
        say(where(card));
        return;
      }
      else if (key === 'Escape') {
        e.preventDefault();
        restoreCard(card, picked.from);
        card.classList.remove('is-picked');
        picked = null;
        handle.focus();
        say(t('Js.Board.Cancelled'));
        return;
      }
      else { return; }
      e.preventDefault();
      counts();
      handle.focus();
      say(where(card));
    });
    board.addEventListener('focusout', function (e) {
      if (picked && !moving && e.target.closest && e.target.closest('[data-drag-task]') === picked.card && !picked.card.contains(e.relatedTarget)) {
        // the focus left the card while it was picked up: it goes back
        restoreCard(picked.card, picked.from);
        picked.card.classList.remove('is-picked');
        picked = null;
      }
    });
  }

  // ---- the calendar ------------------------------------------------------------------------------------------------
  var narrow = window.matchMedia ? window.matchMedia('(max-width: 719px)') : { matches: false };

  function addOn(iso) { if (window.MatDoQuick) { window.MatDoQuick.open({ due: iso }); } }

  function chooseDay(iso) {
    Array.prototype.forEach.call(cal.querySelectorAll('[data-day]'), function (d) {
      var on = d.getAttribute('data-day') === iso;
      d.classList.toggle('is-selected', on);
      if (on) { d.setAttribute('aria-selected', 'true'); } else { d.removeAttribute('aria-selected'); }
    });
    Array.prototype.forEach.call(cal.querySelectorAll('[data-cal-list]'), function (l) { l.hidden = l.getAttribute('data-cal-list') !== iso; });
    try { var url = new URL(location.href); url.searchParams.set('day', iso); history.replaceState(null, '', url.pathname + url.search); } catch (e) { /* old browser */ }
  }

  if (cal) {
    cal.addEventListener('click', function (e) {
      var add = e.target.closest('[data-cal-add]');
      if (add) { e.preventDefault(); addOn(add.getAttribute('data-cal-add')); return; }
      var day = e.target.closest('[data-cal-day]');
      if (day) {
        e.preventDefault();
        // a phone shows the month compact: the tap chooses the day (its tasks and "add" stand under the grid), a tap on the chosen day adds a task there
        // (as the iPhone app); elsewhere the day's number adds a task
        var iso = day.getAttribute('data-cal-day');
        var chosen = day.closest('[data-day]') && day.closest('[data-day]').classList.contains('is-selected');
        if (narrow.matches && cal.getAttribute('data-mode') === 'month' && !chosen) { chooseDay(iso); } else { addOn(iso); }
        return;
      }
      // the free room of a day (not a task in it) adds a task too, on a computer
      var cell = e.target.closest('[data-day]');
      if (cell && !narrow.matches && !e.target.closest('.md-cal__task')) { addOn(cell.getAttribute('data-day')); }
    });
  }

  function dropCalendar(el, iso) {
    var current = el.closest('[data-drop-day]');
    if (!current || current.getAttribute('data-drop-day') === iso) { return Promise.resolve(); }
    return post(MatDoHost.api('/tasks/') + el.getAttribute('data-task') + '/due', { date: iso }).then(function (data) {
      // the page is drawn anew: the day, the dots of the month and the later dates of a repeating task follow
      toastAfterReload(data.dueText ? t('Js.Task.Due', data.dueText) : t('Js.NoDate'));
    }, function () { toast(t('Js.Task.Failed'), 'danger'); });
  }

  // ---- for drag.js: the pointer moves a card through the board, puts it down or back, and drops a task of the calendar on a day ----------------
  window.MatDoBoard = { place: placeCard, commit: commitCard, restore: restoreCard };
  window.MatDoCalendar = { drop: dropCalendar };
})();
