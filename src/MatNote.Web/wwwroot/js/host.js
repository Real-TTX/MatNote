/* MatNote: where its pages live. The host draws #mn-shell with data-matnote-base ("" in the standalone MatNote, "/Note" in MatCloud); every address a script
   builds goes through MatNoteHost.page('/Notes/View?id=5'). Links stored in a note's text keep their own form (/Notes/View?id=5): that is data, not an address. */
(function () {
  'use strict';
  var shell = document.getElementById('mn-shell');
  var base = (shell && shell.getAttribute('data-matnote-base')) || '';
  window.MatNoteHost = {
    base: base,
    live: (shell && shell.getAttribute('data-matnote-live')) || '',
    page: function (path) { return base + path; }
  };
}());
