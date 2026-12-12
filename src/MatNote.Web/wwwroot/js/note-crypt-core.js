/* MatNote: the format of a protected note (.txts) in the browser – ThixNote's (ThixNote.Domain NoteEncryption): "QNSEC1" | iterations (int32, little
   endian) | salt (16) | nonce (12) | tag (16) | ciphertext. Key: PBKDF2-SHA256 of the password (UTF-8) with the salt and the iterations, 32 bytes. Cipher: AES-256-GCM
   with the nonce, the magic as additional data. No page in here (protected.js is the page): MatNote's tests run this file in Node against the fixtures of the
   package ThixNote.Domain (fixtures/encryption.json), which the C# code passes too (docs/CLOUD-MODULE.md 1.1). It came from MatCloud's module Note, whose copy
   goes with that module; this is then the one browser implementation of the format. */
(function (scope) {
  'use strict';

  var MAGIC = new TextEncoder().encode('QNSEC1');
  var HEADER = MAGIC.length + 4 + 16 + 12 + 16;

  function fromBase64(text) {
    var raw = atob(text);
    var bytes = new Uint8Array(raw.length);
    for (var i = 0; i < raw.length; i++) { bytes[i] = raw.charCodeAt(i); }
    return bytes;
  }

  function toBase64(bytes) {
    var raw = '';
    for (var i = 0; i < bytes.length; i += 0x8000) { raw += String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000)); }
    return btoa(raw);
  }

  function parse(bytes) {
    if (bytes.length < HEADER) { throw new Error('format'); }
    for (var i = 0; i < MAGIC.length; i++) { if (bytes[i] !== MAGIC[i]) { throw new Error('format'); } }
    var view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
    var offset = MAGIC.length;
    var iterations = view.getInt32(offset, true); offset += 4;
    var salt = bytes.slice(offset, offset + 16); offset += 16;
    var nonce = bytes.slice(offset, offset + 12); offset += 12;
    var tag = bytes.slice(offset, offset + 16); offset += 16;
    var cipher = bytes.slice(offset);
    if (iterations <= 0) { throw new Error('format'); }
    return { iterations: iterations, salt: salt, nonce: nonce, tag: tag, cipher: cipher };
  }

  function deriveKey(secret, salt, iterations) {
    return crypto.subtle.importKey('raw', new TextEncoder().encode(secret), 'PBKDF2', false, ['deriveKey']).then(function (base) {
      return crypto.subtle.deriveKey({ name: 'PBKDF2', salt: salt, iterations: iterations, hash: 'SHA-256' }, base,
        { name: 'AES-GCM', length: 256 }, false, ['encrypt', 'decrypt']);
    });
  }

  function decrypt(key, file) {
    // WebCrypto wants the tag after the ciphertext
    var data = new Uint8Array(file.cipher.length + file.tag.length);
    data.set(file.cipher, 0);
    data.set(file.tag, file.cipher.length);
    return crypto.subtle.decrypt({ name: 'AES-GCM', iv: file.nonce, additionalData: MAGIC, tagLength: 128 }, key, data)
      .then(function (result) { return new TextDecoder('utf-8', { fatal: true }).decode(result); });
  }

  function encrypt(key, iterations, salt, text, fixedNonce) {
    var nonce = fixedNonce || crypto.getRandomValues(new Uint8Array(12));
    return crypto.subtle.encrypt({ name: 'AES-GCM', iv: nonce, additionalData: MAGIC, tagLength: 128 }, key, new TextEncoder().encode(text))
      .then(function (result) {
        var sealed = new Uint8Array(result);
        var cipher = sealed.subarray(0, sealed.length - 16);
        var tag = sealed.subarray(sealed.length - 16);
        var file = new Uint8Array(HEADER + cipher.length);
        var view = new DataView(file.buffer);
        var offset = 0;
        file.set(MAGIC, offset); offset += MAGIC.length;
        view.setInt32(offset, iterations, true); offset += 4;
        file.set(salt, offset); offset += 16;
        file.set(nonce, offset); offset += 12;
        file.set(tag, offset); offset += 16;
        file.set(cipher, offset);
        return file;
      });
  }

  // what a new password gets: ThixNote's own (NoteEncryption.CreateKey: a random salt of 16 bytes, 600,000 iterations)
  var NEW_ITERATIONS = 600000;

  function newKey(secret) {
    var salt = crypto.getRandomValues(new Uint8Array(16));
    return deriveKey(secret, salt, NEW_ITERATIONS).then(function (key) { return { key: key, salt: salt, iterations: NEW_ITERATIONS }; });
  }

  scope.NoteCryptCore = { fromBase64: fromBase64, toBase64: toBase64, parse: parse, deriveKey: deriveKey, decrypt: decrypt, encrypt: encrypt, newKey: newKey, iterations: NEW_ITERATIONS };
}(typeof window !== 'undefined' ? window : globalThis));
