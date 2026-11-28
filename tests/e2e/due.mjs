// The Due folder and task reminders (phase 27c): tasks made from messages listed by due date
// under Overdue / Today / Tomorrow headings, the folder's count, a reminder as a Nextcloud
// notification that links to the Due folder, and done tasks leaving the folder. Removes the
// tasks and notifications it made.
// Needs: dev/dev.sh up with the Tasks and notifications apps enabled, the app deployed, and an
// account for alice@example.test (node mail.mjs creates one).
import { execSync } from 'node:child_process'
import { base, check, messageRows, openInbox, rowMenuAction, start } from './lib.mjs'

const user = process.env.NC_USER ?? 'admin'
const auth = `Basic ${Buffer.from(`${user}:${process.env.NC_PASSWORD ?? 'admin'}`).toString('base64')}`
const proxy = `${base}/index.php/apps/app_api/proxy/sockless_mail/api`
const apiHeaders = { Authorization: auth, 'X-Sockless-Request': '1', 'Content-Type': 'application/json' }
const ocs = (path, init = {}) => fetch(`${base}/ocs/v2.php/${path}${path.includes('?') ? '&' : '?'}format=json`,
	{ ...init, headers: { Authorization: auth, 'OCS-APIRequest': 'true', Accept: 'application/json', ...init.headers } })
const suffix = Date.now().toString().slice(-6)
const [later, overdue, now] = ['later', 'overdue', 'now'].map((what) => `Due ${what} ${suffix}`)
for (const subject of [now, overdue, later]) {
	execSync('curl -s --url smtp://127.0.0.1:3025 --mail-from due@example.test --mail-rcpt alice@example.test --upload-file -',
		{ input: `From: Due Sender <due@example.test>\r\nTo: alice@example.test\r\nMessage-ID: <${subject.replace(/ /g, '.')}@example.test>\r\nSubject: ${subject}\r\n\r\nDo it.\r\n` })
}

const { page, step, finish } = await start()
const item = (subject) => messageRows(page).filter({ hasText: subject }).first()
const pad = (v) => String(v).padStart(2, '0')
const created = []

/** Makes a task from a row; setUp fills the dialog. */
async function makeTask(subject, setUp) {
	await rowMenuAction(item(subject), 'Create task…', { rightClick: true })
	const dialog = page.getByRole('dialog', { name: 'Create task' })
	await dialog.waitFor()
	await setUp(dialog)
	const answer = page.waitForResponse((r) => r.url().endsWith('/task') && r.request().method() === 'POST')
	await dialog.getByRole('button', { name: 'Create task' }).click()
	const task = await (await answer).json()
	created.push(task)
	await dialog.waitFor({ state: 'detached' })
	return task
}

await openInbox(page, /^Alice/)
await item(later).waitFor({ timeout: 30000 })

// Notifications from earlier runs would confuse the reminder check.
const before = new Set(((await (await ocs('apps/notifications/api/v2/notifications')).json()).ocs?.data ?? []).map((n) => n.notification_id))

step('tasks with due dates and a reminder')
await makeTask(later, async (d) => {
	await d.getByRole('button', { name: /^Tomorrow / }).click()
	await d.getByRole('combobox', { name: 'Remind me' }).click()
	await page.getByRole('option').filter({ hasText: 'No reminder' }).click()
})
const yesterday = new Date(Date.now() - 24 * 60 * 60 * 1000)
await makeTask(overdue, async (d) => {
	await d.getByRole('button', { name: 'Pick a date' }).click()
	await d.getByLabel('Date').fill(`${yesterday.getFullYear()}-${pad(yesterday.getMonth() + 1)}-${pad(yesterday.getDate())}`)
	await d.getByText('At a time').click()
	await d.getByRole('combobox', { name: 'Remind me' }).click()
	await page.getByRole('option').filter({ hasText: 'No reminder' }).click()
})
// Due this very minute, reminded at the due time: the reminder goes out at once.
const at = new Date()
const reminded = await makeTask(now, async (d) => {
	await d.getByRole('button', { name: /^Today / }).click()
	await d.getByLabel('Time', { exact: true }).fill(`${pad(at.getHours())}:${pad(at.getMinutes())}`)
	await d.getByRole('combobox', { name: 'Remind me' }).click()
	await page.getByRole('option').filter({ hasText: 'At the due time' }).click()
})
check(reminded.link?.remindBefore === 0, `the task has a reminder (${reminded.link?.remindBefore})`)

step('the Due folder')
const dueRow = page.locator('.folder-pane [data-view^="due"]')
check(await dueRow.waitFor({ timeout: 10000 }).then(() => true, () => false), 'the folder pane lists Due')
const count = Number(await dueRow.locator('.due-folder__count').textContent())
check(count >= 2, `its count says ${count} (overdue and due today)`)
await dueRow.click()
await page.locator('.message-list h2', { hasText: 'Due' }).waitFor()
await Promise.all([later, overdue, now].map((subject) => item(subject).waitFor({ timeout: 15000 }).catch(() => {})))
const listed = await messageRows(page).allTextContents()
const position = (subject) => listed.findIndex((text) => text.includes(subject))
check(position(overdue) >= 0 && position(now) >= 0 && position(later) >= 0, 'it lists the three messages')
check(position(overdue) < position(now) && position(now) < position(later), 'by due date: yesterday, this minute, tomorrow')
// "This minute" is Today until the minute is over, then Overdue too.
const headings = (await page.locator('.message-list').getByText(/^(Overdue|Today|Tomorrow)$/).allTextContents()).join(', ')
check(headings === 'Overdue, Tomorrow' || headings === 'Overdue, Today, Tomorrow', `headings ${headings}`)

step('the reminder')
let notification = null
for (let i = 0; i < 20 && !notification; i++) {
	const list = (await (await ocs('apps/notifications/api/v2/notifications')).json()).ocs?.data ?? []
	notification = list.find((n) => !before.has(n.notification_id) && n.app === 'sockless_mail' && n.subject.includes(now))
	if (!notification) {
		await page.waitForTimeout(1000)
	}
}
check(!!notification, `a notification came: ${notification?.subject}`)
check(notification?.subject === `Due now: ${now}`, 'it says the task is due now')
check(/From the message "Due now \d+" from Due Sender/.test(notification?.message ?? ''), notification?.message)
check(notification?.link?.endsWith('?view=due'), `it links to the Due folder (${notification?.link})`)

step('the link opens the Due folder')
await page.goto(notification.link)
await page.locator('.message-list h2', { hasText: 'Due' }).waitFor({ timeout: 30000 })
check(!page.url().includes('view=due'), 'the address is cleaned up')
check(await page.locator('.folder-pane [data-view^="due"][aria-current="page"]').count() === 1, 'Due is the open folder')

step('done leaves the folder')
await item(later).waitFor({ timeout: 15000 })
await item(later).click()
const banner = page.locator('.message-view .task-banner')
await banner.getByRole('button', { name: 'Mark done' }).click()
await banner.getByRole('button', { name: 'Reopen' }).waitFor()
await page.waitForTimeout(1000)
check(await item(later).count() === 0, 'the message left the Due folder')

for (const task of created) {
	if (task.link) {
		await fetch(`${proxy}/tasks/linked/${task.link.id}`, { method: 'DELETE', headers: apiHeaders })
	}
}
if (notification) {
	await ocs(`apps/notifications/api/v2/notifications/${notification.notification_id}`, { method: 'DELETE' })
}

await finish()
