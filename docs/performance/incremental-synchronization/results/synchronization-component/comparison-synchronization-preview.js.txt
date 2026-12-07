const { expect } = require('@playwright/test');

function recordPreviewSessions(page, documentId) {
  const sessionPath = `/api/v1/documents/${documentId}/preview/sessions`;
  const responses = [];
  page.on('response', response => {
    const path = new URL(response.url()).pathname;
    if (path !== sessionPath && !path.startsWith(sessionPath + '/')) return;
    const request = response.request();
    const { startTime, responseStart } = request.timing();
    const record = { method: request.method(), path, status: response.status(), responseAt: startTime + responseStart,
      request: request.postDataJSON() };
    responses.push(record);
    if (response.status() === 204) return;
    void response.json().then(body => {
      record.response = response.ok()
        ? { sessionId: body.sessionId, revision: body.preview?.revision, version: body.version }
        : body;
      const { startTime, responseEnd } = request.timing();
      record.completedAt = startTime + responseEnd;
    }).catch(error => { record.bodyError = String(error); });
  });
  return {
    sessionPath, responses,
    async waitForStart(revision, from, timeout) {
      let started;
      await expect.poll(() => {
        const observed = responses.slice(from);
        started = observed.find(record => isSessionStart(record, sessionPath, revision));
        return Boolean(started) && observed.every(record => record.status < 400 || record.response || record.bodyError);
      }, { timeout, message: `Preview session must start at revision ${revision}` }).toBe(true);
      return started;
    }
  };
}

function isSessionStart(record, sessionPath, revision) {
  return record.path === sessionPath && record.method === 'POST' && record.status === 200 &&
    record.request?.revision === revision && record.response?.revision === revision &&
    Number.isFinite(record.completedAt) &&
    typeof record.response.sessionId === 'string' && record.response.sessionId.length > 0;
}

function componentPreviewErrors(sessionPath, previousSession, replacement, responses, errors) {
  const oldPath = `${sessionPath}/${previousSession.response.sessionId}`;
  if (replacement.response.sessionId === previousSession.response.sessionId) throw new Error('Component edit did not replace the Preview session');
  const conflict = responses.findIndex(record =>
    record.method === 'POST' && record.path === oldPath + '/interact' && record.status === 409 &&
    record.request?.operation === 5 && record.request?.revision === replacement.response.revision &&
    record.response?.code === 'PREVIEW_REVISION_CONFLICT' && record.responseAt < replacement.responseAt);
  const closed = conflict >= 0 && responses.slice(conflict + 1).some(record =>
    record.method === 'DELETE' && record.path === oldPath && record.status === 404 &&
    record.response?.code === 'PREVIEW_SESSION_NOT_FOUND');
  const oldErrors = errors.filter(error => error.path === oldPath + '/interact' || error.path === oldPath);
  const singleError = (method, path, status) =>
    oldErrors.filter(error => error.method === method && error.path === path && error.status === status).length === 1;
  const allowedConflict = conflict >= 0 && singleError('POST', oldPath + '/interact', 409);
  const allowedClose = allowedConflict && closed && singleError('DELETE', oldPath, 404);
  return errors.filter(error => {
    if (allowedConflict && error.method === 'POST' && error.path === oldPath + '/interact' && error.status === 409) return false;
    if (allowedClose && error.method === 'DELETE' && error.path === oldPath && error.status === 404) return false;
    return true;
  });
}

module.exports = { componentPreviewErrors, recordPreviewSessions };
