/* MatDo: the attachments of a task (Pages/Tasks/Edit, section #attachments; ThixDo docs/ATTACHMENTS.md).
   Files chosen with the button, dropped anywhere on the page or pasted (files copied in Explorer / Finder, a screenshot) go one by one to
   POST /api/app/tasks/{id}/attachments (the bytes as the body, the name in the query); then the page is drawn anew at the section. What did not fit is named
   in a toast. Without the script the form posts the chosen files to the page (handler Attach). */
(function () {
  'use strict';

  var section = document.querySelector('[data-attach-task]');
  if (!section || !window.MatDoHost) { return; }
  var taskId = section.getAttribute('data-attach-task');
  var form = section.querySelector('[data-attach-form]');
  var input = section.querySelector('[data-attach-input]');

  var TEXTS = (function () { try { return JSON.parse(document.getElementById('md-texts').textContent); } catch (e) { return {}; } })();
  function t(key, a, b) { return (TEXTS[key] || key).replace('{0}', a === undefined ? '' : a).replace('{1}', b === undefined ? '' : b); }
  function toast(message, tone) { if (window.MatUi && window.MatUi.toast) { window.MatUi.toast(message, { tone: tone || 'success', timeout: 6000 }); } }

  function send(file) {
    return fetch(MatDoHost.api('/tasks/' + taskId + '/attachments?name=' + encodeURIComponent(file.name || 'Bild.png')), {
      method: 'POST', credentials: 'same-origin',
      headers: { 'X-MatDo-Request': '1', 'X-MatDo-Tab': window.MatDoTab || '', 'Accept': 'application/json', 'Content-Type': 'application/octet-stream' },
      body: file
    }).then(function (r) {
      if (r.ok) { return null; }
      return r.json().then(function (j) { return t('Js.Attachments.Failed', file.name, j && j.error ? j.error : r.status); },
        function () { return t('Js.Attachments.Failed', file.name, r.status); });
    }, function () { return t('Js.Attachments.Failed', file.name, t('Js.Attachments.Offline')); });
  }

  function attach(files) {
    files = Array.prototype.slice.call(files || []).filter(function (f) { return f && f.size !== undefined; });
    if (!files.length) { return; }
    if (!navigator.onLine) { toast(t('Js.Attachments.Offline'), 'danger'); return; }
    toast(t('Js.Attachments.Uploading', files.length === 1 ? files[0].name : files.length));
    var problems = [];
    files.reduce(function (chain, file) {
      return chain.then(function () { return send(file).then(function (problem) { if (problem) { problems.push(problem); } }); });
    }, Promise.resolve()).then(function () {
      if (problems.length) { try { sessionStorage.setItem('md-toast-error', problems.join(' ')); } catch (e) { /* private mode */ } }
      location.hash = 'attachments';
      location.reload();
    });
  }

  // a message of the round before the reload
  (function () {
    try {
      var m = sessionStorage.getItem('md-toast-error');
      if (m) { sessionStorage.removeItem('md-toast-error'); setTimeout(function () { toast(m, 'danger'); }, 50); }
    } catch (e) { /* private mode */ }
  })();

  if (input) {
    input.addEventListener('change', function () { attach(input.files); input.value = ''; });
  }
  if (form) {
    form.addEventListener('submit', function (e) { e.preventDefault(); attach(input && input.files); });
  }

  // dropped anywhere on the page
  function hasFiles(e) { return e.dataTransfer && Array.prototype.indexOf.call(e.dataTransfer.types || [], 'Files') >= 0; }
  document.addEventListener('dragover', function (e) {
    if (!hasFiles(e)) { return; }
    e.preventDefault();
    e.dataTransfer.dropEffect = 'copy';
    section.classList.add('is-drop');
  });
  document.addEventListener('dragleave', function (e) { if (!e.relatedTarget) { section.classList.remove('is-drop'); } });
  document.addEventListener('drop', function (e) {
    if (!hasFiles(e)) { return; }
    e.preventDefault();
    section.classList.remove('is-drop');
    attach(e.dataTransfer.files);
  });

  // pasted outside a text field: files or a picture of the clipboard
  document.addEventListener('paste', function (e) {
    var target = e.target;
    if (target && (target.closest('input, textarea, [contenteditable="true"]'))) { return; }
    var data = e.clipboardData;
    if (!data) { return; }
    var files = Array.prototype.slice.call(data.files || []);
    if (!files.length && data.items) {
      Array.prototype.forEach.call(data.items, function (item) { if (item.kind === 'file') { var f = item.getAsFile(); if (f) { files.push(f); } } });
    }
    if (!files.length) { return; }
    e.preventDefault();
    attach(files);
  });
})();
