// Searching by meaning (phase 29c) with an embedding endpoint (dev/ai-stub.mjs: words of a few
// concepts land close together, so "travel" is near "flight"): the admin turns it on and tests
// the endpoint, the user turns it on for Alice's account, and the search across all accounts
// finds a message by meaning, best match first. Leaves it off again for the admin and Alice.
// Needs: dev/dev.sh up, dev/dev.sh ai (the stub), the app deployed, and an account for
// alice@example.test (node mail.mjs). The admin user is Alice's owner in the dev stack.
import { execSync } from 'node:child_process'
import { check, openInbox, start } from './lib.mjs'

const suffix = Date.now().toString().slice(-6)
const subject = `Weekend plans ${suffix}`
const date = new Date().toUTCString().replace('GMT', '+0000')
execSync('curl -s --url smtp://127.0.0.1:3025 --mail-from dana@example.test --mail-rcpt alice@example.test --upload-file -',
	{ input: `From: Dana <dana@example.test>\r\nTo: alice@example.test\r\nDate: ${date}\r\nSubject: ${subject}\r\nContent-Type: text/plain; charset=utf-8\r\n\r\nYour flight leaves Friday, the boarding pass is attached.\r\n` })

const { page, step, finish } = await start()

async function until(condition, timeout = 60000) {
	for (const end = Date.now() + timeout; Date.now() < end;) {
		if (await condition()) {
			return true
		}
		await page.waitForTimeout(500)
	}
	return false
}

async function closeDialog(dialog) {
	await page.keyboard.press('Escape')
	await dialog.waitFor({ state: 'detached' })
	await page.waitForTimeout(400)
}

await openInbox(page, /^Alice/)

step('admin: searching by meaning with the endpoint')
await page.getByRole('button', { name: 'Administration' }).click()
const admin = page.getByRole('dialog', { name: 'Administration' })
await admin.waitFor()
const offer = admin.locator('.semantic-admin').getByText('Offer searching by meaning', { exact: true })
await offer.scrollIntoViewIfNeeded()
const offerSwitch = admin.getByRole('switch', { name: 'Offer searching by meaning' })
if (!(await offerSwitch.isChecked())) {
	await offer.click()
}
check(await until(async () => (await admin.getByText('Embedding endpoint (OpenAI-compatible)').count()) > 0), 'the sources are offered once it is on')
await admin.getByText('Embedding endpoint (OpenAI-compatible)').click()
await admin.getByLabel('Address').fill('http://ai-stub:8000/v1')
await admin.getByLabel('Model', { exact: true }).fill('stub-embed')
await admin.getByRole('button', { name: 'Test' }).click()
check(await until(async () => (await admin.getByText(/The endpoint works \(32 dimensions\)/).count()) > 0), 'the endpoint test says it works')
await admin.getByRole('button', { name: 'Save endpoint' }).click()
check(await until(async () => (await admin.getByText(/of \d+ indexed messages have embeddings/).count()) > 0), 'the admin sees how far embedding got')
await closeDialog(admin)

step('user: Alice turns it on')
await page.getByRole('button', { name: 'Settings', exact: true }).click()
const settings = page.getByRole('dialog', { name: 'Settings' })
await settings.waitFor()
const alice = settings.locator('.search-index').filter({ hasText: 'Alice' }).first()
await alice.scrollIntoViewIfNeeded()
check(await until(async () => (await alice.innerText()).includes('is sent to ai-stub')), 'the switch says where the text goes')
await alice.locator('.search-index__semantic').getByText('Search by meaning', { exact: true }).click()
// The new message must be indexed (a pass follows the change) and embedded (the embedder is poked).
check(await until(async () => {
	const text = await alice.innerText()
	const m = text.match(/(\d+) of (\d+) messages ready/)
	return !!m && m[1] === m[2] && Number(m[2]) > 0
}, 180000), 'all of Alice\'s indexed messages get embeddings')
await closeDialog(settings)

step('search by meaning')
await page.getByLabel('Search scope').selectOption('all')
const searchBox = page.getByRole('searchbox')
await searchBox.fill('travel')
await searchBox.press('Enter')
const list = page.locator('.message-list')
check(await until(async () => (await list.innerText()).includes(subject), 20000), '"travel" finds the flight message, which does not have the word')
check((await list.innerText()).includes('Finds words and meaning'), 'the hint says meaning was searched')
check(await page.getByRole('button', { name: 'Best match' }).getAttribute('aria-pressed') === 'true', 'best matches come first')
await page.getByRole('button', { name: 'Newest' }).click()
check(await until(async () => await page.getByRole('button', { name: 'Newest' }).getAttribute('aria-pressed') === 'true'), 'the order can be switched to newest first')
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
