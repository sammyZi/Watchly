// The QR encoder against the standard's worked example and its format table.
const test = require('node:test');
const assert = require('node:assert');
const QR = require('../app/qr.js');

test('error correction matches HELLO WORLD at 1-M', () => {
  const data = [32, 91, 11, 120, 209, 114, 220, 77, 67, 64, 236, 17, 236, 17, 236, 17];
  assert.deepStrictEqual(QR._rs(data, 10), [196, 35, 39, 119, 235, 215, 231, 226, 93, 23]);
});

test('format bits for level M, mask 0', () => {
  assert.strictEqual(QR._format(0).toString(2).padStart(15, '0'), '101010000010010');
});

test('sizes grow with the text and stop past version 10', () => {
  assert.strictEqual(QR.encode('hi').length, 21);
  assert.strictEqual(QR.encode('x'.repeat(100)).length, 4 * 6 + 17); // 100 bytes: version 6 holds 106
  assert.strictEqual(QR.encode('x'.repeat(214)), null);
});
