/* MatNote: the page Connections (docs/DRIVE.md section 6) while something is going on – a sign-in at the Drive waits for the person, or a sync runs. It asks every few
   seconds (?handler=State) and loads the page again when the answer is another one than the page was drawn with ([data-drive-watch]). Never while the window is hidden:
   the person is on the page of the Drive then, and coming back asks at once. */
(function () {
  'use strict';

  var card = document.querySelector('[data-drive-watch]');
  var drawn = card && card.getAttribute('data-drive-watch');
  if (!drawn || !window.fetch) { return; }

  var asking = false;
  var timer = 0;

  function next() {
    clearTimeout(timer);
    timer = setTimeout(ask, 3000);
  }

  function ask() {
    if (asking || document.hidden) { return; }
    asking = true;
    fetch(MatNoteHost.page('/Connections?handler=State'), { credentials: 'same-origin', headers: { Accept: 'application/json' } })
      .then(function (r) { if (!r.ok) { throw new Error('http ' + r.status); } return r.json(); })
      .then(function (answer) {
        if (answer.state !== drawn) { location.assign(MatNoteHost.page('/Connections')); return; }
        asking = false;
        next();
      })
      .catch(function () { asking = false; next(); });
  }

  document.addEventListener('visibilitychange', function () { if (!document.hidden) { ask(); } });
  next();
}());
