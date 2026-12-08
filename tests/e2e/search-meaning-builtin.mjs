// Searching by meaning with the built-in model (phase 29c): the admin chooses it, the app
// downloads it (about 120 MB, once; it stays in the app's storage), and a Swedish search finds
// an English message by meaning. Leaves it off again for the admin and Alice.
// Needs: dev/dev.sh up, the app deployed with internet access, and an account for
// alice@example.test (node mail.mjs).
import { execSync } from 'node:child_process'
import { check, openInbox, start } from './lib.mjs'

const suffix = Date.now().toString().slice(-6)
const subject = `Itinerary ${suffix}`
const date = new Date().toUTCString().replace('GMT', '+0000')
execSync('curl -s --url smtp://127.0.0.1:3025 --mail-from agency@example.test --mail-rcpt alice@example.test --upload-file -',
	{ input: `From: Travel Agency <agency@example.test>\r\nTo: alice@example.test\r\nDate: ${date}\r\nSubject: ${subject}\r\nContent-Type: text/plain; charset=utf-8\r\n\r\nYour flight to Oslo departs Friday at 08:15 from Arlanda. Your boarding pass is attached.\r\n` })

const { page, step, finish } = await start()

async function until(condition, timeout = 60000) {
	for (const end = Date.now() + timeout; Date.now() < end;) {
		if (await condition()) {
			return true
		}
		await page.waitForTimeout(1000)
	}
	return false
}

async function closeDialog(dialog) {
	await page.keyboard.press('Escape')
	await dialog.waitFor({ state: 'detached' })
	await page.waitForTimeout(400)
}

await openInbox(page, /^Alice/)

step('admin: the built-in model')
await page.getByRole('button', { name: 'Administration' }).click()
const admin = page.getByRole('dialog', { name: 'Administration' })
await admin.waitFor()
const offer = admin.locator('.semantic-admin').getByText('Offer searching by meaning', { exact: true })
const offerSwitch = admin.getByRole('switch', { name: 'Offer searching by meaning' })
await offer.scrollIntoViewIfNeeded()
if (!(await offerSwitch.isChecked())) {
	await offer.click()
}
await admin.getByText('Built-in model (text stays on this server)').click()
check(await until(async () => (await admin.getByText('The built-in model is ready.').count()) > 0, 600000), 'the model is downloaded and checked')
await closeDialog(admin)

step('user: Alice turns it on')
await page.getByRole('button', { name: 'Settings', exact: true }).click()
const settings = page.getByRole('dialog', { name: 'Settings' })
await settings.waitFor()
const alice = settings.locator('.search-index').filter({ hasText: 'Alice' }).first()
await alice.scrollIntoViewIfNeeded()
check(await until(async () => (await alice.innerText()).includes('the text does not leave it')), 'the switch says the text stays on the server')
await alice.locator('.search-index__semantic').getByText('Search by meaning', { exact: true }).click()
check(await until(async () => {
	const m = (await alice.innerText()).match(/(\d+) of (\d+) messages ready/)
	return !!m && m[1] === m[2] && Number(m[2]) > 0
}, 300000), 'all of Alice\'s indexed messages get embeddings')
await closeDialog(settings)

step('search by meaning, across languages')
await page.getByLabel('Search scope').selectOption('all')
const searchBox = page.getByRole('searchbox')
await searchBox.fill('flygresa till Norge')
await searchBox.press('Enter')
const list = page.locator('.message-list')
check(await until(async () => (await list.innerText()).includes(subject), 30000), 'a Swedish search finds the English flight message by meaning')
const rows = await page.locator('.message-row').allInnerTexts()
check(rows.slice(0, 3).some((r) => r.includes(subject)), 'it is among the best matches')
await page.getByRole('button', { name: 'Clear search' }).click()

step('off again')
await page.getByRole('button', { name: 'Settings', exact: true }).click()
await settings.waitFor()
await alice.scrollIntoViewIfNeeded()
await alice.locator('.search-index__semantic').getByText('Search by meaning', { exact: true }).click()
check(await until(async () => (await alice.innerText()).includes('Also finds mail about')), 'Alice turned it off')
await closeDialog(settings)
await page.getByRole('button', { name: 'Administration' }).click()
await admin.waitFor()
await offer.scrollIntoViewIfNeeded()
await offer.click()
check(await until(async () => !(await offerSwitch.isChecked())), 'the admin turned it off')
await closeDialog(admin)
await finish()
