// Create task from a message: from the row menu (due tomorrow, all day, with the message text)
// and from the reader (due at a time, without the text); checks what Nextcloud stored over
// CalDAV and that "open in Tasks" shows the task; the link both ways (chip, banner, done, due
// date, changes and deletion in Tasks); makes a task list through the API. Removes the tasks and
// lists it made.
// Needs: dev/dev.sh up with the Tasks app enabled, the app deployed, and an account for
// alice@example.test (node mail.mjs creates one).
import { execSync } from 'node:child_process'
import { base, check, messageRows, openInbox, rowMenuAction, start, toastSelector } from './lib.mjs'

const user = process.env.NC_USER ?? 'admin'
const auth = `Basic ${Buffer.from(`${user}:${process.env.NC_PASSWORD ?? 'admin'}`).toString('base64')}`
const suffix = Date.now().toString().slice(-6)
const [first, second] = ['invoice', 'call'].map((what) => `Task ${what} ${suffix}`)
const messageId = (subject) => `${subject.replace(/ /g, '.')}@example.test`
for (const subject of [second, first]) {
	execSync('curl -s --url smtp://127.0.0.1:3025 --mail-from tasks@example.test --mail-rcpt alice@example.test --upload-file -',
		{ input: `From: Task Sender <tasks@example.test>\r\nTo: alice@example.test\r\nMessage-ID: <${messageId(subject)}>\r\nSubject: ${subject}\r\n\r\nPlease pay by Friday.\r\n` })
}

const { page, step, finish } = await start()
const item = (subject) => messageRows(page).filter({ hasText: subject }).first()
const created = []

async function stored({ calendarId, name }) {
	const response = await fetch(`${base}/remote.php/dav/calendars/${user}/${encodeURIComponent(calendarId)}/${encodeURIComponent(name)}`, { headers: { Authorization: auth } })
	return response.ok ? (await response.text()).replace(/\r\n /g, '') : null
}

const line = (ics, name) => ics.split('\r\n').find((l) => l.startsWith(`${name}:`) || l.startsWith(`${name};`)) ?? null
const pad = (v) => String(v).padStart(2, '0')

/** Fills the open dialog and creates the task; returns where the server stored it. */
async function createIn(dialog, setUp) {
	await setUp(dialog)
	const answer = page.waitForResponse((r) => r.url().endsWith('/task') && r.request().method() === 'POST')
	await dialog.getByRole('button', { name: 'Create task' }).click()
	const response = await answer
	check(response.ok(), `task saved (HTTP ${response.status()})`)
	const task = await response.json()
	created.push(task)
	await dialog.waitFor({ state: 'detached' })
	return task
}

await openInbox(page, /^Alice/)
await item(first).waitFor({ timeout: 30000 })

step('from the row menu')
await rowMenuAction(item(first), 'Create task…', { rightClick: true })
let dialog = page.getByRole('dialog', { name: 'Create task' })
await dialog.waitFor()
check(await dialog.getByLabel('Title').inputValue() === first, 'title is the subject')
const task1 = await createIn(dialog, async (d) => {
	await d.getByRole('button', { name: /^Tomorrow / }).click()
	check(await d.getByLabel('Time', { exact: true }).inputValue() === '09:00', 'Tomorrow picks 09:00')
	// Dropping the time makes it due on the day.
	await d.getByText('At a time').click()
})
const tomorrow = new Date(Date.now() + 24 * 60 * 60 * 1000)
let ics = await stored(task1)
check(!!ics, 'the task is in the task list')
check(line(ics, 'SUMMARY') === `SUMMARY:${first}`, line(ics, 'SUMMARY'))
check(line(ics, 'DUE') === `DUE;VALUE=DATE:${tomorrow.getFullYear()}${pad(tomorrow.getMonth() + 1)}${pad(tomorrow.getDate())}`, `${line(ics, 'DUE')} (tomorrow, all day)`)
check(/From: Task Sender <tasks@example\.test>.*Please pay by Friday/.test(line(ics, 'DESCRIPTION') ?? ''), 'notes have the sender and the text')
check(line(ics, 'X-SOCKLESS-MAIL-MESSAGE-ID') === `X-SOCKLESS-MAIL-MESSAGE-ID:${messageId(first)}`, 'the Message-ID is kept')
const toast = page.locator(toastSelector('success'), { hasText: 'Task created' })
check(await toast.first().waitFor().then(() => true, () => false), 'a toast says it was created')

step('open in Tasks')
const opened = page.waitForEvent('popup')
await toast.first().click()
const tasksPage = await opened
check(tasksPage.url().includes(`/apps/tasks/#/calendars/${task1.calendarId}/tasks/${task1.name}`), `clicking the toast opens ${tasksPage.url()}`)
const shown = await tasksPage.getByText(first).first().waitFor({ timeout: 20000 }).then(() => true, () => false)
check(shown, 'the Tasks app shows the task')
await tasksPage.close()

step('from the reader')
await item(second).click()
await page.locator('.message-view h2', { hasText: second }).waitFor()
await page.locator('.message-view').getByRole('button', { name: 'More actions' }).click()
await page.getByRole('menuitem', { name: 'Create task…' }).click()
dialog = page.getByRole('dialog', { name: 'Create task' })
await dialog.waitFor()
const task2 = await createIn(dialog, async (d) => {
	await d.getByLabel('Title').fill(`Call back ${suffix}`)
	await d.getByRole('button', { name: /^Today / }).click()
	check(await d.getByLabel('Time', { exact: true }).inputValue() === '17:00', 'Today picks 17:00')
	await d.getByLabel('Time', { exact: true }).fill('14:30')
	await d.getByText('Include the message text in the notes').click()
})
ics = await stored(task2)
const today = new Date()
const at = new Date(today.getFullYear(), today.getMonth(), today.getDate(), 14, 30)
const utc = `${at.getUTCFullYear()}${pad(at.getUTCMonth() + 1)}${pad(at.getUTCDate())}T${pad(at.getUTCHours())}${pad(at.getUTCMinutes())}00Z`
check(line(ics, 'SUMMARY') === `SUMMARY:Call back ${suffix}`, line(ics, 'SUMMARY'))
check(line(ics, 'DUE') === `DUE:${utc}`, `${line(ics, 'DUE')} (today 14:30 local)`)
check(!(line(ics, 'DESCRIPTION') ?? '').includes('Please pay'), 'notes without the text')

step('the task on the message')
const chip = (subject) => item(subject).locator('.due-chip')
const banner = page.locator('.message-view .task-banner')
check(await chip(first).waitFor({ timeout: 10000 }).then(() => true, () => false), 'the row has a due chip')
check((await chip(first).textContent()).includes('Tomorrow'), `the chip says ${await chip(first).textContent()}`)
await item(first).click()
await page.locator('.message-view h2', { hasText: first }).waitFor()
await banner.waitFor()
check((await banner.textContent()).includes(first), 'the reader shows the task')

step('done in mail')
await banner.getByRole('button', { name: 'Mark done' }).click()
await banner.getByRole('button', { name: 'Reopen' }).waitFor()
ics = await stored(task1)
check(line(ics, 'STATUS') === 'STATUS:COMPLETED' && !!line(ics, 'COMPLETED'), `${line(ics, 'STATUS')} in Tasks`)
check(await chip(first).count() === 0, 'a done task has no chip')
await banner.getByRole('button', { name: 'Reopen' }).click()
await banner.getByRole('button', { name: 'Mark done' }).waitFor()
ics = await stored(task1)
check(line(ics, 'STATUS') === 'STATUS:NEEDS-ACTION' && !line(ics, 'COMPLETED'), `${line(ics, 'STATUS')} in Tasks after reopening`)

step('change the due date in mail')
await banner.getByRole('button', { name: 'Task actions' }).click()
await page.getByRole('menuitem', { name: 'Change due date…' }).click()
dialog = page.getByRole('dialog', { name: 'Change due date' })
await dialog.waitFor()
check(await dialog.getByLabel('Date').inputValue() === `${tomorrow.getFullYear()}-${pad(tomorrow.getMonth() + 1)}-${pad(tomorrow.getDate())}`, 'the dialog starts at the current due date')
await dialog.getByRole('button', { name: /^Next week/ }).click()
await dialog.getByLabel('Time', { exact: true }).fill('10:00')
await dialog.getByRole('button', { name: 'Save' }).click()
await dialog.waitFor({ state: 'detached' })
ics = await stored(task1)
const due = line(ics, 'DUE')
check(/^DUE:\d{8}T\d{6}Z$/.test(due ?? ''), `${due} (next week 10:00 local, in UTC)`)
check(!!line(ics, 'LAST-MODIFIED') && line(ics, 'SUMMARY') === `SUMMARY:${first}`, 'the rest of the task is kept')

step('changes made in Tasks come back')
// The server reads tasks back at most every 10 s; a visible tab asks when it becomes visible.
const refresh = async () => {
	await page.waitForTimeout(11000)
	const read = page.waitForResponse((r) => r.url().includes('/tasks/linked') && r.request().method() === 'GET')
	await page.evaluate(() => document.dispatchEvent(new Event('visibilitychange')))
	await read
	await page.waitForTimeout(300)
}
const yesterday = new Date(Date.now() - 24 * 60 * 60 * 1000)
const overdueIcs = (await stored(task1)).replace(/\r\nDUE[^\r]*/, `\r\nDUE;VALUE=DATE:${yesterday.getFullYear()}${pad(yesterday.getMonth() + 1)}${pad(yesterday.getDate())}`)
	.replace(/\r\nSUMMARY:[^\r]*/, `\r\nSUMMARY:Renamed ${suffix}`)
const put = await fetch(`${base}/remote.php/dav/calendars/${user}/${encodeURIComponent(task1.calendarId)}/${encodeURIComponent(task1.name)}`,
	{ method: 'PUT', headers: { Authorization: auth, 'Content-Type': 'text/calendar' }, body: overdueIcs })
check(put.ok, `changed in Tasks (HTTP ${put.status})`)
await refresh()
check(await chip(first).getAttribute('class').then((c) => c.includes('due-chip--overdue')), 'the chip says overdue')
check((await banner.textContent()).includes(`Renamed ${suffix}`), 'the banner has the new title')
check((await banner.textContent()).includes('Overdue'), 'the banner says overdue')

await fetch(`${base}/remote.php/dav/calendars/${user}/${encodeURIComponent(task1.calendarId)}/${encodeURIComponent(task1.name)}`,
	{ method: 'PUT', headers: { Authorization: auth, 'Content-Type': 'text/calendar' }, body: overdueIcs.replace('STATUS:NEEDS-ACTION', 'STATUS:COMPLETED') })
await refresh()
check(await chip(first).count() === 0, 'done in Tasks: no chip')
check(await banner.getByRole('button', { name: 'Reopen' }).count() === 1, 'done in Tasks: the banner says done')

await fetch(`${base}/remote.php/dav/calendars/${user}/${encodeURIComponent(task1.calendarId)}/${encodeURIComponent(task1.name)}`, { method: 'DELETE', headers: { Authorization: auth } })
await refresh()
check(await banner.count() === 0, 'deleted in Tasks: the message has no task')

step('delete from mail')
await item(second).click()
await page.locator('.message-view h2', { hasText: second }).waitFor()
await banner.waitFor()
check(await chip(second).count() === 1, 'the second message has a chip')
await banner.getByRole('button', { name: 'Task actions' }).click()
await page.getByRole('menuitem', { name: 'Delete task' }).click()
await banner.waitFor({ state: 'detached' })
check(await stored(task2) === null, 'the task is gone from Tasks')
check(await chip(second).count() === 0, 'and its chip')

step('validation')
await rowMenuAction(item(first), 'Create task…')
dialog = page.getByRole('dialog', { name: 'Create task' })
await dialog.getByLabel('Title').fill('')
check(await dialog.getByRole('button', { name: 'Create task' }).isDisabled(), 'no title: Create task is disabled')
await dialog.getByRole('button', { name: 'Cancel' }).click()
await dialog.waitFor({ state: 'detached' })

step('a new task list')
const proxy = `${base}/index.php/apps/app_api/proxy/sockless_mail/api`
const apiHeaders = { Authorization: auth, 'X-Sockless-Request': '1', 'Content-Type': 'application/json' }
const before = await (await fetch(`${proxy}/tasks`, { headers: apiHeaders })).json()
check(before.available, 'the Tasks app is offered')
const made = await fetch(`${proxy}/tasks/lists`, { method: 'POST', headers: apiHeaders, body: JSON.stringify({ name: `E2E list ${suffix}` }) })
check(made.ok, `list created (HTTP ${made.status})`)
const newList = await made.json()
check(newList.writable && newList.id.startsWith('tasks'), `new list ${newList.id}`)
const after = await (await fetch(`${proxy}/tasks`, { headers: apiHeaders })).json()
check(after.lists.some((l) => l.id === newList.id && l.name === `E2E list ${suffix}`), 'the new list is a task list')
const events = await fetch(`${base}/remote.php/dav/calendars/${user}/${encodeURIComponent(newList.id)}/`, {
	method: 'PROPFIND',
	headers: { Authorization: auth, Depth: '0', 'Content-Type': 'text/xml' },
	body: '<d:propfind xmlns:d="DAV:" xmlns:c="urn:ietf:params:xml:ns:caldav"><d:prop><c:supported-calendar-component-set/></d:prop></d:propfind>',
})
const components = await events.text()
check(components.includes('VTODO') && !components.includes('VEVENT'), 'it holds tasks only')
// To the trash bin; the next run picks another id (MKCALENDAR refuses ids in the trash).
await fetch(`${base}/remote.php/dav/calendars/${user}/${encodeURIComponent(newList.id)}/`, { method: 'DELETE', headers: { Authorization: auth } })


for (const task of created) {
	await fetch(`${base}/remote.php/dav/calendars/${user}/${encodeURIComponent(task.calendarId)}/${encodeURIComponent(task.name)}`, { method: 'DELETE', headers: { Authorization: auth } })
}

await finish()
