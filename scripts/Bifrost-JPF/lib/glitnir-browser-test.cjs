const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { chromium } = require(path.resolve(__dirname, '../../../artifacts/login-browser/node_modules/playwright-core'));
const { frontend, loginTeacher } = require('./browser-login-test.cjs');

const screenshots = path.resolve(__dirname, '../../../.tmp/aspire-cleanup/browser');

function responseFor(page, method, pathname) {
  return page.waitForResponse(response =>
    response.request().method() === method && new URL(response.url()).pathname === pathname);
}

async function main() {
  fs.mkdirSync(screenshots, { recursive: true });
  const browser = await chromium.launch({ channel: 'chrome', headless: true });
  const teacherContext = await browser.newContext({ viewport: { width: 1440, height: 900 } });
  const studentContext = await browser.newContext({ viewport: { width: 1440, height: 900 } });
  const teacher = await teacherContext.newPage();
  const student = await studentContext.newPage();
  teacher.setDefaultTimeout(30000);
  student.setDefaultTimeout(30000);
  const browserErrors = [];
  for (const page of [teacher, student]) {
    page.on('pageerror', error => browserErrors.push(error.message));
  }
  let sessionId;
  let deleted = false;

  try {
    await student.goto(frontend, { waitUntil: 'domcontentloaded' });
    await student.getByRole('button', { name: 'Det er forstået', exact: true }).click();
    await student.getByRole('heading', { name: 'Dine sessioner', exact: true }).waitFor();
    let response = await studentContext.request.get(frontend + '/api/students/me');
    assert.equal(response.status(), 200);
    const identity = await response.json();
    assert.ok(identity.userId);
    assert.ok(identity.roles.includes('Student'));
    const studentCookie = (await studentContext.cookies()).find(cookie => cookie.name === 'bifrost-anonymous-user');
    assert.ok(studentCookie?.httpOnly, 'The anonymous student cookie must be HttpOnly');
    response = await studentContext.request.get(frontend + '/api/teachers/me');
    assert.equal(response.status(), 401, 'Anonymous students must not access the Teacher API');

    await loginTeacher(teacher);
    const title = 'Browser smoke ' + Date.now();
    await teacher.getByRole('button', { name: /Opret session/ }).click();
    await teacher.getByPlaceholder('Navn på session...', { exact: true }).fill(title);
    const createdResponse = responseFor(teacher, 'POST', '/api/teachers/sessions');
    await teacher.locator('dialog[open]').getByRole('button', { name: 'Opret', exact: true }).click();
    response = await createdResponse;
    assert.equal(response.status(), 201, 'Creating a session must succeed');
    const session = await response.json();
    sessionId = session.id;
    assert.ok(sessionId);
    assert.ok(session.code);
    await teacher.locator('dialog[open]').getByRole('button', { name: 'OK', exact: true }).click();
    await teacher.getByRole('button', { name: title, exact: true }).click();
    await teacher.waitForURL(frontend + '/teacher/sessions/' + sessionId);
    await teacher.getByRole('heading', { name: 'Kø', exact: true }).waitFor();

    await student.locator('bifrost-session-join-form:visible').getByPlaceholder('Kode til session...', { exact: true }).fill(session.code);
    const joinedResponse = responseFor(student, 'POST', '/api/students/sessions/join');
    await student.getByRole('button', { name: 'Tilmeld', exact: true }).click();
    assert.equal((await joinedResponse).status(), 200);
    await student.getByRole('button', { name: title, exact: true }).click();
    await student.waitForURL(frontend + '/sessions/' + sessionId);
    await student.getByRole('button', { name: 'Digitalt', exact: true }).click();
    const question = 'Browser smoke: hvordan verificerer vi den opdaterede applikation?';
    await student.getByPlaceholder('Beskriv kort hvad du har brug for hjælp til, eller hvad du vil spørge om...', { exact: true }).fill(question);
    const questionResponse = responseFor(student, 'POST', `/api/students/sessions/${sessionId}/requests`);
    await student.getByRole('button', { name: 'Stil dig i kø', exact: true }).click();
    response = await questionResponse;
    assert.equal(response.status(), 201);
    const helpRequest = await response.json();
    assert.ok(helpRequest.id);
    await student.waitForURL(frontend + '/sessions/' + sessionId + '/queue');
    await student.getByText('\u201d' + question + '\u201d', { exact: true }).waitFor();

    // Both clients stay open: the queue and answer must arrive through realtime updates.
    const nextResponse = responseFor(teacher, 'POST', `/api/teachers/sessions/${sessionId}/queue/take-next`);
    await teacher.getByRole('button', { name: 'Tag næste i køen', exact: true }).click();
    response = await nextResponse;
    assert.equal(response.status(), 200);
    assert.equal((await response.json()).id, helpRequest.id);
    await teacher.waitForURL(frontend + '/teacher/sessions/' + sessionId + '/answer/' + helpRequest.id);
    await teacher.getByText(question, { exact: true }).waitFor();
    const answer = 'Login, sessioner, kø, beskeder og sletning verificeres fra begge browserklienter.';
    await teacher.locator('textarea[placeholder="Skriv dit svar..."]').fill(answer);
    const answerResponse = responseFor(teacher, 'POST', `/api/teachers/requests/${helpRequest.id}/messages`);
    await teacher.getByRole('button', { name: 'Send og afslut', exact: true }).click();
    assert.equal((await answerResponse).status(), 200);
    await teacher.waitForURL(frontend + '/teacher/sessions/' + sessionId);
    await student.getByText(answer, { exact: true }).waitFor();
    await student.screenshot({ path: path.join(screenshots, 'student-answer.png'), fullPage: true });

    await student.reload({ waitUntil: 'domcontentloaded' });
    await student.waitForURL(frontend + '/sessions/' + sessionId);
    response = await studentContext.request.get(frontend + '/api/students/me');
    assert.equal((await response.json()).userId, identity.userId, 'Reload must retain the anonymous identity');
    assert.equal((await studentContext.cookies()).find(cookie => cookie.name === 'bifrost-anonymous-user').value, studentCookie.value);

    await teacher.getByRole('button', { name: title, exact: true }).click();
    await teacher.locator('dialog[open]').getByRole('button', { name: 'Slet session', exact: true }).click();
    const deleteResponse = responseFor(teacher, 'DELETE', `/api/teachers/sessions/${sessionId}`);
    await teacher.locator('dialog[open]').getByRole('button', { name: 'Slet session', exact: true }).click();
    assert.equal((await deleteResponse).status(), 204);
    deleted = true;
    await teacher.waitForURL(frontend + '/teacher');
    response = await teacherContext.request.get(frontend + '/api/teachers/sessions/' + sessionId);
    assert.equal(response.status(), 404, 'Deleted sessions must disappear from the Teacher API');
    response = await studentContext.request.get(frontend + '/api/students/sessions/' + sessionId);
    assert.equal(response.status(), 404, 'Deleted sessions must disappear from the Student API');

    await teacher.getByRole('button', { name: 'Log ud', exact: true }).click();
    await teacher.locator('[name="Input.Username"]').waitFor();
    response = await teacherContext.request.get(frontend + '/api/teachers/me');
    assert.equal(response.status(), 401, 'Teacher API must reject access after logout');
    const cookies = await teacherContext.cookies();
    assert.ok(!cookies.some(cookie => /^bifrost-teacher(?:C\d+)?$/.test(cookie.name)), 'Gateway session must end');
    assert.ok(!cookies.some(cookie => cookie.name.startsWith('.AspNetCore.Identity.Application')), 'VarService session must end');
    assert.deepEqual(browserErrors, [], 'Neither browser client may throw unhandled JavaScript errors');
    console.log('PASS: Glitnir login, student identity, session create/join, realtime digital question/answer, reload, delete and logout.');
  } catch (error) {
    await Promise.allSettled([
      teacher.screenshot({ path: path.join(screenshots, 'teacher-failure.png'), fullPage: true }),
      student.screenshot({ path: path.join(screenshots, 'student-failure.png'), fullPage: true }),
    ]);
    throw error;
  } finally {
    if (sessionId && !deleted) {
      try {
        const response = await teacherContext.request.delete(frontend + '/api/teachers/sessions/' + sessionId);
        if (![204, 404].includes(response.status())) console.error('Test session cleanup returned HTTP ' + response.status());
      } catch (error) {
        console.error('Could not clean up test session: ' + error.message);
      }
    }
    await browser.close();
  }
}

main().catch(error => { console.error(error.message); process.exitCode = 1; });
