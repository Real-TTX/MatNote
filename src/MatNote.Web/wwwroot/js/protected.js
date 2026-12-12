/* MatNote: notes protected with a password (docs/CLOUD-MODULE.md 1.2), opened and saved ONLY in this browser; the password and the text never go to the server.
   The format is ThixNote's (note-crypt-core.js, loaded before this file). [data-protected] (partial _NoteProtected) opens a protected note: GET Notes/Protected
   gives the encrypted bytes, the password opens them here; the edit page saves (the same salt and iterations = the same password, a fresh nonce, and the result is
   decrypted once more before it leaves the page), sets a new password (#protect-dialog in mode "password") or removes the protection (the owner, on purpose).
   [data-protect-open] on the edit page of a Markdown or plain text note opens #protect-dialog in mode "protect": the text of the page is encrypted with the new
   password and sent; the note is then a protected note. Every change carries the stamp of the state the page opened: a newer save elsewhere answers 409. */
(function () {
  'use strict';

  var core = window.NoteCryptCore;
  var root = document.querySelector('[data-protected]');
  var dialog = document.querySelector('[data-protect-dialog]');
  if (!core || (!root && !dialog)) { return; }

  var state = null; // after the unlock: { key, salt, iterations }
  var dialogMode = 'protect';

  function toast(message, tone) {
    if (window.MatUi && window.MatUi.toast) { window.MatUi.toast(message, { tone: tone || 'success' }); }
  }

  function token() {
    var field = document.querySelector('input[name="__RequestVerificationToken"]');
    return field ? field.value : '';
  }

  function canCrypt() {
    if (window.crypto && crypto.subtle) { return true; }
    toast('This browser cannot encrypt or decrypt here (the page needs HTTPS).', 'danger');
    return false;
  }

  function post(url, handler, fields) {
    var body = new FormData();
    body.append('__RequestVerificationToken', token());
    Object.keys(fields).forEach(function (k) { body.append(k, fields[k]); });
    return fetch(url + '?handler=' + handler + '&id=' + encodeURIComponent(fields.id), { method: 'POST', credentials: 'same-origin', body: body })
      .then(function (r) { return r.json().catch(function () { return { ok: false, error: 'The server did not answer (' + r.status + ').' }; }); });
  }

  // encrypts, and decrypts the result once more before anything leaves the page: a wrong file would reach every device
  function seal(key, iterations, salt, text) {
    return core.encrypt(key, iterations, salt, text).then(function (file) {
      return core.decrypt(key, core.parse(file)).then(function (check) {
        if (check !== text) { throw new Error('check'); }
        return core.toBase64(file);
      });
    });
  }

  // ---- a protected note: open, read, save, new password, remove the protection ----
  if (root) {
    var url = root.getAttribute('data-url');
    var id = root.getAttribute('data-note-id');
    var editing = root.getAttribute('data-mode') === 'edit';
    var unlock = root.querySelector('[data-protected-unlock]');
    var opened = root.querySelector('[data-protected-opened]');
    var password = root.querySelector('[data-protected-password]');
    var error = root.querySelector('[data-protected-error]');
    var text = root.querySelector('[data-protected-text]');
    var saved = '';

    var showError = function (message) { error.textContent = message; error.hidden = !message; };
    // the edit page's form keeps the stamp too (autosave.js moves it on with every save of the title): both are the same state
    var formStamp = document.querySelector('#note-form [name="Stamp"]');
    var stamp = function () { return formStamp ? formStamp.value : root.getAttribute('data-stamp'); };
    var setStamp = function (value) { root.setAttribute('data-stamp', value); if (formStamp) { formStamp.value = value; } };

    var open = function () {
      showError('');
      if (!password.value) { showError('Please enter the password.'); password.focus(); return; }
      if (!canCrypt()) { return; }
      var button = root.querySelector('[data-protected-open-button]');
      button.disabled = true;
      fetch(url + '?id=' + encodeURIComponent(id), { credentials: 'same-origin', headers: { Accept: 'application/json' } })
        .then(function (r) { if (!r.ok) { throw new Error('http'); } return r.json(); })
        .then(function (answer) {
          var file;
          try { file = core.parse(core.fromBase64(answer.bytes)); } catch (x) { showError('This note is no valid protected note.'); return null; }
          setStamp(answer.stamp);
          return core.deriveKey(password.value, file.salt, file.iterations).then(function (key) {
            return core.decrypt(key, file).then(function (plain) {
              state = { key: key, salt: file.salt, iterations: file.iterations };
              password.value = '';
              if (editing) { text.value = plain; } else { text.textContent = plain; }
              saved = plain;
              unlock.hidden = true;
              opened.hidden = false;
              if (editing) { text.focus(); }
            }, function () { showError('The password is not right.'); password.select(); });
          });
        })
        .catch(function () { showError('The note could not be loaded.'); })
        .then(function () { button.disabled = false; });
    };

    var lock = function () {
      state = null;
      if (editing) { text.value = ''; } else { text.textContent = ''; }
      opened.hidden = true;
      unlock.hidden = false;
      password.focus();
    };

    var save = function (key, iterations, salt, done) {
      var plain = text.value.replace(/\r\n/g, '\n');
      seal(key, iterations, salt, plain)
        .then(function (bytes) { return post(url, 'Save', { id: id, bytes: bytes, stamp: stamp() }); })
        .then(function (answer) {
          if (!answer.ok) { toast(answer.error || 'The note could not be saved.', 'danger'); return; }
          setStamp(answer.stamp);
          saved = plain;
          state = { key: key, salt: salt, iterations: iterations };
          toast(done);
        })
        .catch(function () { toast('The note could not be encrypted; nothing was saved.', 'danger'); });
    };

    password.addEventListener('keydown', function (e) { if (e.key === 'Enter') { e.preventDefault(); open(); } });
    root.addEventListener('click', function (e) {
      var target = e.target.closest ? e.target.closest('button') : null;
      if (!target) { return; }
      if (target.hasAttribute('data-protected-open-button')) { open(); }
      else if (target.hasAttribute('data-protected-lock')) { lock(); }
      else if (target.hasAttribute('data-protected-copy') && navigator.clipboard) {
        navigator.clipboard.writeText(text.textContent).then(function () { toast('Copied.'); });
      }
      else if (target.hasAttribute('data-protected-save') && state) { save(state.key, state.iterations, state.salt, 'The protected text is saved.'); }
      else if (target.hasAttribute('data-protected-unprotect') && state) {
        post(url, 'Unprotect', { id: id, text: text.value.replace(/\r\n/g, '\n'), stamp: stamp() }).then(function (answer) {
          if (!answer.ok) { toast(answer.error || 'The protection could not be removed.', 'danger'); return; }
          location.href = answer.url + (document.body.getAttribute('data-embed') === 'true' ? '&embed=1' : '');
        });
      }
    });

    // the text of an open note is never left behind unsaved without a word
    window.addEventListener('beforeunload', function (e) {
      if (editing && state && text.value.replace(/\r\n/g, '\n') !== saved) { e.preventDefault(); e.returnValue = ''; }
    });

    root.protectedSave = function (key, salt, iterations) { save(key, iterations, salt, 'The note has a new password.'); };
  }

  // ---- the dialog of a new password: protect a note, or a new password for a protected one ----
  if (dialog) {
    var first = dialog.querySelector('[data-protect-password]');
    var repeat = dialog.querySelector('[data-protect-repeat]');
    var problem = dialog.querySelector('[data-protect-error]');
    var title = dialog.querySelector('#protect-title');
    var confirm = dialog.querySelector('[data-protect-confirm]');

    document.addEventListener('click', function (e) {
      var opener = e.target.closest ? e.target.closest('[data-dialog-open="protect-dialog"]') : null;
      if (!opener) { return; }
      dialogMode = opener.getAttribute('data-protect-mode') || 'protect';
      title.textContent = dialogMode === 'password' ? 'A new password' : 'Protect with a password';
      confirm.querySelector('span').textContent = dialogMode === 'password' ? 'Set the new password' : 'Protect';
      first.value = '';
      repeat.value = '';
      problem.hidden = true;
    }, true);

    confirm.addEventListener('click', function () {
      var fail = function (message) { problem.textContent = message; problem.hidden = false; };
      problem.hidden = true;
      if (first.value.length < 4) { fail('The password needs at least 4 characters.'); first.focus(); return; }
      if (first.value !== repeat.value) { fail('The two passwords are not the same.'); repeat.focus(); return; }
      if (!canCrypt()) { return; }
      confirm.disabled = true;
      var secret = first.value;
      core.newKey(secret).then(function (fresh) {
        first.value = '';
        repeat.value = '';
        if (dialogMode === 'password') {
          if (!root || !state) { throw new Error('locked'); }
          if (dialog.close) { dialog.close(); }
          root.protectedSave(fresh.key, fresh.salt, fresh.iterations);
          return null;
        }

        // protect: what the page holds is saved first (autosave.js), then the text of the editor's field is encrypted with the new password
        var form = document.getElementById('note-form');
        var field = document.getElementById('TextContent');
        var plain = '';
        return Promise.resolve(window.mnSaveNow ? window.mnSaveNow() : null).then(function () {
          plain = (field ? field.value : '').replace(/\r\n/g, '\n');
          return seal(fresh.key, fresh.iterations, fresh.salt, plain);
        }).then(function (bytes) {
          var protectUrl = dialog.getAttribute('data-url');
          return post(protectUrl, 'Protect', { id: dialog.getAttribute('data-note-id'), bytes: bytes, stamp: form ? (form.querySelector('[name="Stamp"]') || {}).value || '' : '' });
        }).then(function (answer) {
          if (!answer.ok) { fail(answer.error || 'The note could not be protected.'); return; }
          location.href = answer.url + (document.body.getAttribute('data-embed') === 'true' ? '&embed=1' : '');
        });
      })
        .catch(function () { fail('The note could not be encrypted; nothing was saved.'); })
        .then(function () { confirm.disabled = false; });
    });
  }
}());
