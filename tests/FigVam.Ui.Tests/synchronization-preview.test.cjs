const assert = require('node:assert/strict');
const { test } = require('node:test');
const { componentPreviewErrors } = require('./synchronization-preview');

const sessionPath = '/api/v1/documents/example/preview/sessions';
const oldPath = sessionPath + '/old';
const previous = { response: { sessionId: 'old', revision: 2 } };
const replacement = { responseAt: 20, response: { sessionId: 'new', revision: 3 } };
const conflict = { method: 'POST', path: oldPath + '/interact', status: 409, responseAt: 10,
  request: { operation: 5, revision: 3 }, response: { code: 'PREVIEW_REVISION_CONFLICT' } };
const close = { method: 'DELETE', path: oldPath, status: 404, responseAt: 15,
  response: { code: 'PREVIEW_SESSION_NOT_FOUND' } };
const classify = (responses, errors) => componentPreviewErrors(sessionPath, previous, replacement, responses, errors);

test('a replaced Preview session accounts for the exact revision conflict and missing old session', () => {
  const unexpected = { method: 'POST', path: sessionPath + '/new/interact', status: 409 };
  assert.deepEqual(classify([conflict, close], [conflict, close, unexpected]), [unexpected]);
  assert.deepEqual(classify([conflict], [conflict]), []);
  assert.deepEqual(classify([], []), []);
});

test('other Preview errors fail the component operation', () => {
  const wrongConflicts = [
    { ...conflict, response: { code: 'PREVIEW_VERSION_CONFLICT' } },
    { ...conflict, request: { operation: 0 } },
    { ...conflict, request: { operation: 5, revision: 2 } },
    { ...conflict, responseAt: 21 }
  ];
  for (const wrong of wrongConflicts) {
    assert.deepEqual(classify([wrong, close], [wrong, close]), [wrong, close]);
  }
  assert.deepEqual(classify([conflict, close], [conflict, conflict, close]), [conflict, conflict, close]);
  assert.deepEqual(classify([close], [close]), [close]);
  assert.throws(() => componentPreviewErrors(sessionPath, previous, previous, [], []), /did not replace/);
});
