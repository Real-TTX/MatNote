// The browser code of protected notes (src/MatNote.Web/wwwroot/js/note-crypt-core.js) against the fixtures of ThixNote.Domain
// (fixtures/encryption.json of the NuGet package, which ThixNote's C# code passes too). Run by ProtectedNoteFixtureTests:
//   node note-crypt-fixtures.cjs <note-crypt-core.js> <encryption.json>
// Exit code 0: every case as the fixtures say; 1: the failures are printed.
'use strict';
const fs = require('fs');
const [corePath, fixturePath] = process.argv.slice(2);
require(corePath);
const core = globalThis.NoteCryptCore;
const fixtures = JSON.parse(fs.readFileSync(fixturePath, 'utf8'));
const failures = [];

(async () => {
  for (const [index, c] of fixtures.cases.entries()) {
    try {
      const file = core.parse(core.fromBase64(c.file));
      if (file.iterations !== c.iterations) { failures.push(`case ${index}: iterations ${file.iterations}`); }
      const key = await core.deriveKey(c.password, core.fromBase64(c.salt), c.iterations);
      const text = await core.decrypt(key, file);
      if (text !== c.text) { failures.push(`case ${index}: decrypted text differs`); }
      const written = core.toBase64(await core.encrypt(key, c.iterations, core.fromBase64(c.salt), c.text, core.fromBase64(c.nonce)));
      if (written !== c.file) { failures.push(`case ${index}: the file written differs`); }
    } catch (error) {
      failures.push(`case ${index}: ${error && error.message}`);
    }
  }

  for (const [index, r] of fixtures.refused.entries()) {
    let refused = null;
    try {
      const file = core.parse(core.fromBase64(r.file));
      const key = await core.deriveKey(r.password, file.salt, file.iterations);
      await core.decrypt(key, file);
    } catch (error) {
      refused = error && error.message === 'format' ? 'format' : 'password';
    }
    if (refused !== r.error) { failures.push(`refused ${index} (${r.why}): ${refused ?? 'opened'}`); }
  }

  if (failures.length > 0) {
    console.error(failures.join('\n'));
    process.exit(1);
  }
  console.log(`${fixtures.cases.length} cases, ${fixtures.refused.length} refusals: as the fixtures say`);
})();
