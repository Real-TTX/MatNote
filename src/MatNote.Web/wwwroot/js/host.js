/* MatNote: where its pages live, and the texts of its scripts. The host draws #mn-shell with data-matnote-base ("" in the standalone MatNote, "/Note" in MatCloud);
   every address a script builds goes through MatNoteHost.page('/Notes/View?id=5'). Links stored in a note's text keep their own form (/Notes/View?id=5): that is
   data, not an address. The texts come from #mn-texts (the catalog's Js.* keys in the language of the request, written by _NoteScripts):
   MatNoteHost.t(key), or MatNoteHost.t(key, 3) for a text with {0}. A key that is missing comes back as the key. */
(function () {
  'use strict';
  var shell = document.getElementById('mn-shell');
  var base = (shell && shell.getAttribute('data-matnote-base')) || '';
  var texts = (function () {
    try { return JSON.parse(document.getElementById('mn-texts').textContent); } catch (e) { return {}; }
  }());
  window.MatNoteHost = {
    base: base,
    live: (shell && shell.getAttribute('data-matnote-live')) || '',
    page: function (path) { return base + path; },
    t: function (key) {
      var text = Object.prototype.hasOwnProperty.call(texts, key) ? texts[key] : key;
      var args = Array.prototype.slice.call(arguments, 1);
      return args.length === 0 ? text : text.replace(/\{(\d+)\}/g, function (m, i) { return i < args.length ? String(args[i]) : m; });
    }
  };
}());
