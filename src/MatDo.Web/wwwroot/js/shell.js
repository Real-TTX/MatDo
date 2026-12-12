/* MatDo: where its pages and its API are. The host's shell says it (#md-shell: data-matdo-base = "/" in the standalone MatDo, "/Do" in MatCloud;
   data-matdo-api = the browser API), and every script of MatDo builds its addresses here, never as fixed paths (MatDesign docs/PRODUCT-MODULES.md section 1). */
(function () {
  'use strict';
  var shell = document.getElementById('md-shell');
  var base = ((shell && shell.getAttribute('data-matdo-base')) || '/').replace(/\/+$/, '');
  var api = ((shell && shell.getAttribute('data-matdo-api')) || '/api/app').replace(/\/+$/, '');
  var person = (shell && shell.getAttribute('data-matdo-person')) || '';
  window.MatDoHost = {
    /** The address of a page of MatDo: page('/Today') */
    page: function (path) { return base + path; },
    /** The address of a call of the browser API: api('/tasks/5/complete') */
    api: function (path) { return api + path; },
    /** The person of the page ('' on a page without one, such as the offline page) */
    person: person
  };
})();
