/* MatNote: the live list (docs/CLOUD-MODULE.md 1.3). A note written on a device (ThixNote), in another window or by somebody who shares with this person makes the
   server raise the person's number (NoteSignals); this script waits for a higher one (a long poll on MatNoteHost.live + '/revision') and has the list of notes
   brought up to date row by row (the event mn:refresh-list of app.js) – only on a page with that list, never while the window is hidden. */
(function () {
  'use strict';

  if (!window.MatNoteHost || !MatNoteHost.live || !document.querySelector('[data-split-rows]') || !window.fetch) { return; }

  var known = 0;
  var waiting = false;
  var failures = 0;

  function ask() {
    if (waiting || document.hidden) { return; }
    waiting = true;
    fetch(MatNoteHost.live + '/revision?since=' + known + '&timeout=25', { credentials: 'same-origin', headers: { Accept: 'application/json' } })
      .then(function (r) { if (!r.ok) { throw new Error('http ' + r.status); } return r.json(); })
      .then(function (answer) {
        failures = 0;
        var latest = answer && answer.latest;
        if (typeof latest === 'number') {
          if (known !== 0 && latest > known) { document.dispatchEvent(new CustomEvent('mn:refresh-list')); }
          known = latest;
        }
      })
      .catch(function () { failures += 1; })
      .then(function () {
        waiting = false;
        // a failure waits longer each time (the server may be restarting); a 401 (signed out) ends after a few tries
        if (failures < 20) { setTimeout(ask, failures === 0 ? 0 : Math.min(30000, 1000 * failures * failures)); }
      });
  }

  document.addEventListener('visibilitychange', function () {
    if (!document.hidden) {
      // back from the background: what changed meanwhile is fetched once, then the waiting goes on
      if (known !== 0) { document.dispatchEvent(new CustomEvent('mn:refresh-list')); }
      ask();
    }
  });

  ask();
}());
