/* MatDo: a task in the hand – every drag of a task with a pointer (the rows of a list, the cards of a board, the tasks of a calendar, the timeline of a day).

   - A card of the task (the circle of its priority, its title, its sub-tasks counted; straight, with a shadow) follows the pointer below and right of it, so
     what lies under the pointer stays in sight, and names where the task would go (→ Planung, → Morgen, → Arbeit). The place it left stays faded; in a list in
     manual order a line shows where it lands. Escape (or leaving the window) puts it back.
   - Onto the menu: the inbox or a project (data-drop-project; POST /api/app/tasks/{id}/project, the sub-tasks along) or Today (data-drop-today;
     POST /api/app/tasks/{id}/due, time and repetition stay). Its own project and a task already due today are no targets.
   - A row of a list (data-drag-task="list"): within its group = the order (a list with data-reorder: the rows move, mat:reorder, tasks.js saves it), under
     another section (data-drop-group with data-group-section; POST /api/app/tasks/{id}/move) = that section, under another day (data-group-day: Upcoming,
     Today) = that day. A group begins where its section begins, so an empty day takes what is dropped under its heading.
   - A card of the board (views.js: MatDoBoard) moves between the columns and within one as it is dragged; a task of the calendar goes onto a day (MatDoCalendar).
   - A task of the timeline (day.js: MatDoDay) goes to a time of the day, or out of it beside the timeline.
   - The pointer: a mouse drags a row or a card by any place but its buttons (a mouse swipe of the toolkit gives way), a finger by the handle (the toolkit's
     reordering by the pointer gives way, its keyboard stays) and a task of the calendar or the timeline after holding it still for a moment. While a task is in the hand
     <body data-md-dragging>: live.js waits with a reload. */
(function () {
  'use strict';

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

  var THRESHOLD = 6, HOLD = 350, AWAY_X = 16, AWAY_Y = 14;

  function pad(n) { return (n < 10 ? '0' : '') + n; }
  function todayIso() { var d = new Date(); return d.getFullYear() + '-' + pad(d.getMonth() + 1) + '-' + pad(d.getDate()); }
  function titleOf(el) { var x = el.querySelector('.md-task__title'); return x ? x.textContent.trim() : ''; }
  function nameOf(el) {
    if (el.hasAttribute('data-drop-name')) { return el.getAttribute('data-drop-name'); }
    var span = el.querySelector(':scope > span');
    return span ? span.textContent.trim() : el.textContent.trim();
  }
  function icon(name) {
    var ns = 'http://www.w3.org/2000/svg';
    var svg = document.createElementNS(ns, 'svg');
    svg.setAttribute('class', 'mat-icon');
    svg.setAttribute('aria-hidden', 'true');
    svg.setAttribute('focusable', 'false');
    var use = document.createElementNS(ns, 'use');
    use.setAttribute('href', '#mat-i-' + name);
    svg.appendChild(use);
    return svg;
  }
  function span(cls, text) { var s = document.createElement('span'); s.className = cls; if (text !== undefined) { s.textContent = text; } return s; }

  // ---- the card in the hand and the line of its place ---------------------------------------------------------------
  function ghostOf(el) {
    var g = document.createElement('div');
    g.className = 'md-drag-ghost';
    g.setAttribute('aria-hidden', 'true');
    var row = span('md-drag-ghost__row');
    var check = span('md-check md-check--sm md-p' + (el.getAttribute('data-priority') || '4'));
    row.appendChild(check);
    row.appendChild(span('md-drag-ghost__title', titleOf(el)));
    g.appendChild(row);
    var subs = parseInt(el.getAttribute('data-subtasks') || '0', 10);
    if (subs > 0) { g.appendChild(span('md-drag-ghost__sub', t('Js.Drag.SubTasks', subs))); }
    var hint = span('md-drag-ghost__hint');
    hint.appendChild(icon('arrow-right'));
    hint.appendChild(span('md-drag-ghost__where'));
    hint.hidden = true;
    g.appendChild(hint);
    return g;
  }

  var line = null;
  function showLine(top, left, width) {
    if (!line) { line = document.createElement('div'); line.className = 'md-drag-line'; line.setAttribute('aria-hidden', 'true'); }
    if (!line.parentNode) { document.body.appendChild(line); }
    line.style.transform = 'translate(' + left + 'px,' + (top - 1.5) + 'px)';
    line.style.width = width + 'px';
  }
  function hideLine() { if (line && line.parentNode) { line.remove(); } }

  // ---- the targets ----------------------------------------------------------------------------------------------------
  // a target: { el (shown as the place), name (the hint), run (what the drop does), line? { top, left, width } }

  // the inbox, a project or Today of the menu
  function menuTarget(link, task) {
    if (link.hasAttribute('data-drop-today')) {
      var today = todayIso();
      if (task.getAttribute('data-due') === today) { return null; }
      return { el: link, name: nameOf(link), run: function () { return due(task, today); } };
    }
    var project = link.getAttribute('data-drop-project');
    if (!project || project === task.getAttribute('data-project')) { return null; }
    return {
      el: link, name: nameOf(link),
      run: function () {
        return post(MatDoHost.api('/tasks/') + task.getAttribute('data-task') + '/project', { projectId: parseInt(project, 10) })
          .then(function (data) { toastAfterReload(t('Js.Drag.Moved', titleOf(task), data.project)); });
      }
    };
  }

  function due(task, iso) {
    return post(MatDoHost.api('/tasks/') + task.getAttribute('data-task') + '/due', { date: iso })
      .then(function (data) { toastAfterReload(data.dueText ? t('Js.Task.Due', data.dueText) : t('Js.NoDate')); });
  }

  // the rows of a list: the task, its sub-tasks under it (data-depth) come along
  function blockOf(row) {
    var depth = parseInt(row.getAttribute('data-depth') || '0', 10), rows = [row], next = row.nextElementSibling;
    while (next && parseInt(next.getAttribute('data-depth') || '0', 10) > depth) { rows.push(next); next = next.nextElementSibling; }
    return rows;
  }
  function siblingsOf(row) {
    var parent = row.getAttribute('data-parent') || '';
    return Array.prototype.slice.call(row.parentNode.querySelectorAll(':scope > [data-task]'))
      .filter(function (r) { return (r.getAttribute('data-parent') || '') === parent && !r.classList.contains('is-done'); });
  }

  // a row over its own list, another section or another day
  function listTarget(d, under, y) {
    var group = under && under.closest ? under.closest('[data-drop-group]') : null;
    if (!group) { return null; }
    var task = d.el;
    if (group !== d.group) {
      if (group.hasAttribute('data-group-day')) {
        var iso = group.getAttribute('data-group-day');
        if (iso === task.getAttribute('data-due')) { return null; }
        return { el: group, name: nameOf(group), run: function () { return due(task, iso); } };
      }
      if (group.hasAttribute('data-group-section')) {
        var section = group.getAttribute('data-group-section');
        return {
          el: group, name: nameOf(group),
          run: function () {
            return post(MatDoHost.api('/tasks/') + task.getAttribute('data-task') + '/move', { sectionId: section ? parseInt(section, 10) : null })
              .then(function () { toastAfterReload(t('Js.Drag.Moved', titleOf(task), nameOf(group))); });
          }
        };
      }
      return null;
    }
    // its own group: the order, where the list is in manual order (among the tasks of its level; the sub-tasks come along)
    var list = task.parentNode;
    if (!list.hasAttribute('data-reorder')) { return null; }
    var sibs = siblingsOf(task), at = sibs.indexOf(task);
    var before = null;
    sibs.some(function (r) {
      if (r === task) { return false; }
      var b = r.getBoundingClientRect();
      if (y < b.top + b.height / 2) { before = r; return true; }
      return false;
    });
    if (before ? sibs.indexOf(before) === at + 1 : at === sibs.length - 1) { return null; }
    var end = null;
    if (!before) { var others = blockOf(sibs[sibs.length - 1]); end = others[others.length - 1]; }
    var lr = list.getBoundingClientRect();
    return {
      el: null, name: null, line: { top: before ? before.getBoundingClientRect().top : end.getBoundingClientRect().bottom, left: lr.left, width: lr.width },
      run: function () {
        var anchor = before || end.nextElementSibling;
        blockOf(task).forEach(function (r) { list.insertBefore(r, anchor); });
        var order = Array.prototype.map.call(list.querySelectorAll(':scope > .mat-item'), function (r) { return r.getAttribute('data-item-key'); });
        task.dispatchEvent(new CustomEvent('mat:reorder', { bubbles: true, detail: { list: list, item: task, order: order } }));
        return Promise.resolve();
      }
    };
  }

  // ---- the drag -------------------------------------------------------------------------------------------------------
  var drag = null;
  var suppressClick = false;
  var cancelling = false;

  function begin(d) {
    d.started = true;
    clearTimeout(d.timer);
    // a swipe of the toolkit that this press began gives way
    if (d.mouse && d.kind === 'list') {
      cancelling = true;
      try { document.dispatchEvent(new PointerEvent('pointercancel', { pointerId: d.pointerId, bubbles: true })); } catch (e) { /* old browser */ }
      cancelling = false;
    }
    if (window.getSelection) { window.getSelection().removeAllRanges(); }
    if (document.activeElement && d.el.contains(document.activeElement) && document.activeElement.blur) { document.activeElement.blur(); }
    d.from = { list: d.el.parentNode, next: d.el.nextElementSibling };
    d.group = d.el.closest('[data-drop-group]');
    d.column = d.el.closest('[data-board-col]');
    d.day = d.el.closest('[data-drop-day]');
    // a block of the timeline keeps the place it is held by: its start moves, not the pointer
    d.grab = d.kind === 'day' && d.el.hasAttribute('data-start') ? d.sy - d.el.getBoundingClientRect().top : 0;
    d.ghost = ghostOf(d.el);
    document.body.appendChild(d.ghost);
    d.source = d.kind === 'list' ? blockOf(d.el) : [d.el];
    d.source.forEach(function (r) { r.classList.add('is-drag-source'); });
    document.body.setAttribute('data-md-dragging', '');
    if (navigator.vibrate && !d.mouse) { navigator.vibrate(10); }
    follow(d.x, d.y);
    tick();
  }

  function setHint(name) {
    var hint = drag.ghost.querySelector('.md-drag-ghost__hint');
    hint.hidden = !name;
    if (name) { hint.querySelector('.md-drag-ghost__where').textContent = name; }
  }

  function setTarget(target) {
    var el = target ? target.el : null;
    if (drag.over !== el) {
      if (drag.over) { drag.over.classList.remove('is-drop'); }
      drag.over = el;
      if (el) { el.classList.add('is-drop'); }
    }
    drag.target = target;
    if (target && target.line) { showLine(target.line.top, target.line.left, target.line.width); } else { hideLine(); }
  }

  function follow(x, y) {
    drag.x = x; drag.y = y;
    var gw = drag.ghost.offsetWidth, gh = drag.ghost.offsetHeight;
    var gx = Math.min(x + AWAY_X, window.innerWidth - gw - 4), gy = Math.min(y + AWAY_Y, window.innerHeight - gh - 4);
    drag.ghost.style.transform = 'translate(' + Math.max(4, gx) + 'px,' + Math.max(4, gy) + 'px)';
    var under = document.elementFromPoint(x, y);
    var link = under && under.closest ? under.closest('[data-drop-project], [data-drop-today]') : null;
    var target = null, name = null;
    if (drag.kind === 'day') { window.MatDoDay.clear(); }
    if (link) {
      target = menuTarget(link, drag.el);
      name = target ? target.name : null;
    } else if (drag.kind === 'board' && window.MatDoBoard) {
      window.MatDoBoard.place(drag.el, x, y);
      var col = drag.el.closest('[data-board-col]');
      target = { el: col && col !== drag.column ? col : null, board: true };
      name = col && col !== drag.column ? nameOf(col) : null;
    } else if (drag.kind === 'calendar') {
      var day = under && under.closest ? under.closest('[data-drop-day]') : null;
      if (day && day !== drag.day && day.getAttribute('data-drop-day') !== (drag.day ? drag.day.getAttribute('data-drop-day') : null)) {
        var moving = drag.el;
        target = { el: day, name: nameOf(day), run: function () { return window.MatDoCalendar.drop(moving, day.getAttribute('data-drop-day')); } };
        name = target.name;
      }
    } else if (drag.kind === 'day') {
      target = window.MatDoDay.target(drag.el, under, y - drag.grab);
      name = target ? target.name : null;
    } else if (drag.kind === 'list') {
      target = listTarget(drag, under, y);
      name = target ? target.name : null;
    }
    setTarget(target);
    setHint(name);
  }

  // near an edge the board scrolls sideways and the page up or down
  function tick() {
    if (!drag || !drag.started) { return; }
    var edge = 48, step = 12, moved = false;
    var board = drag.kind === 'board' ? drag.el.closest('[data-board]') : null;
    if (board) {
      var b = board.getBoundingClientRect();
      if (drag.x < b.left + edge) { board.scrollLeft -= step; moved = true; } else if (drag.x > b.right - edge) { board.scrollLeft += step; moved = true; }
    }
    if (drag.y < edge) { window.scrollBy(0, -step); moved = true; } else if (drag.y > window.innerHeight - edge) { window.scrollBy(0, step); moved = true; }
    if (moved) { follow(drag.x, drag.y); }
    requestAnimationFrame(tick);
  }

  function finish(cancel) {
    var d = drag;
    drag = null;
    clearTimeout(d.timer);
    document.removeEventListener('touchmove', stopScroll, { passive: false });
    if (!d.started) { return; }
    d.ghost.remove();
    hideLine();
    d.source.forEach(function (r) { r.classList.remove('is-drag-source'); });
    document.body.removeAttribute('data-md-dragging');
    if (d.over) { d.over.classList.remove('is-drop'); }
    // the click that ends a drag does not open the task
    suppressClick = true;
    setTimeout(function () { suppressClick = false; }, 0);
    var target = cancel ? null : d.target;
    if (d.kind === 'board' && window.MatDoBoard) {
      if (target && target.board) { window.MatDoBoard.commit(d.el, d.from); return; }
      window.MatDoBoard.restore(d.el, d.from);
    }
    if (d.kind === 'day' && !(target && target.run)) { window.MatDoDay.clear(); }
    if (!target || !target.run) { return; }
    target.run().catch(function () { if (d.kind === 'day') { window.MatDoDay.clear(); } toast(t('Js.Task.Failed'), 'danger'); });
  }

  function stopScroll(e) { if (drag && drag.started) { e.preventDefault(); } }

  // the capture phase: this runs before the toolkit's own pointer handling (swipes, reordering)
  document.addEventListener('pointerdown', function (e) {
    if (drag || e.button !== 0 || !e.target.closest) { return; }
    var el = e.target.closest('[data-drag-task]');
    if (!el || e.target.closest('form, input, textarea, .md-task__fold, .mat-item__options, .mat-item__more, [data-day-length]')) { return; }
    var kind = el.getAttribute('data-drag-task');
    if (kind !== 'board' && kind !== 'calendar' && kind !== 'list' && !(kind === 'day' && window.MatDoDay)) { return; }
    var handle = e.target.closest('.mat-item__handle, [data-board-handle]');
    var mouse = e.pointerType === 'mouse';
    // a finger on a row or a card scrolls, swipes and opens the menu by a long press: it moves them by the handle
    var held = (kind === 'calendar' || kind === 'day') && !handle && !mouse;
    if (!held && !handle && !mouse) { return; }
    if (handle) {
      e.preventDefault();
      // the toolkit does not reorder this row by the pointer: this drag does (Space on the handle still picks it up with the keyboard)
      if (kind === 'list') { e.stopPropagation(); }
    }
    drag = { el: el, kind: kind, pointerId: e.pointerId, x: e.clientX, y: e.clientY, sx: e.clientX, sy: e.clientY, started: false, mouse: mouse, held: held };
    if (held) {
      drag.timer = setTimeout(function () { if (drag && !drag.started) { begin(drag); } }, HOLD);
    }
    if (!mouse) { document.addEventListener('touchmove', stopScroll, { passive: false }); }
  }, true);

  document.addEventListener('pointermove', function (e) {
    if (!drag || e.pointerId !== drag.pointerId) { return; }
    if (!drag.started) {
      if (Math.abs(e.clientX - drag.sx) < THRESHOLD && Math.abs(e.clientY - drag.sy) < THRESHOLD) { return; }
      // a finger that moves before the hold is up scrolls the page
      if (drag.held) { finish(true); return; }
      drag.x = e.clientX; drag.y = e.clientY;
      begin(drag);
      e.stopPropagation();
      return;
    }
    e.preventDefault();
    e.stopPropagation();
    follow(e.clientX, e.clientY);
  }, true);

  document.addEventListener('pointerup', function (e) { if (drag && e.pointerId === drag.pointerId) { var started = drag.started; finish(false); if (started) { e.stopPropagation(); } } }, true);
  document.addEventListener('pointercancel', function (e) { if (!cancelling && drag && e.pointerId === drag.pointerId) { finish(true); } }, true);
  document.addEventListener('keydown', function (e) { if (drag && drag.started && e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); finish(true); } }, true);
  window.addEventListener('blur', function () { if (drag) { finish(true); } });
  document.addEventListener('click', function (e) { if (suppressClick) { e.preventDefault(); e.stopPropagation(); } }, true);
  // the browser's own dragging of a link or a picture never starts
  document.addEventListener('dragstart', function (e) { if (e.target.closest && e.target.closest('[data-drag-task]')) { e.preventDefault(); } });
})();
