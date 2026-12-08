// The search index (phase 29b): Settings → Search per account (status, how far back, folders left
// out), and the search across all accounts finding a word only in a message's text.
// Needs: dev/dev.sh up, the app deployed, and an account for alice@example.test (node mail.mjs).
// Leaves Alice's index settings as they were (the default).
import { execSync } from 'node:child_process'
import { check, openInbox, start } from './lib.mjs'

const suffix = Date.now().toString().slice(-6)
const word = `persimmon${suffix}`
const subject = `Market day ${suffix}`
const date = new Date().toUTCString().replace('GMT', '+0000')
execSync('curl -s --url smtp://127.0.0.1:3025 --mail-from fruit@example.test --mail-rcpt alice@example.test --upload-file -',
	{ input: `From: Fruit <fruit@example.test>\r\nTo: alice@example.test\r\nDate: ${date}\r\nSubject: ${subject}\r\nContent-Type: text/plain; charset=utf-8\r\n\r\nThe ${word} stall opens at nine.\r\n` })

const { page, step, finish } = await start()
const settings = page.getByRole('dialog', { name: 'Settings' })
const searchBox = page.getByRole('searchbox')

async function until(condition, timeout = 60000) {
	for (const end = Date.now() + timeout; Date.now() < end;) {
		if (await condition()) {
			return true
		}
		await page.waitForTimeout(500)
	}
	return false
}

await openInbox(page, /^Alice/)
await page.getByRole('button', { name: 'Settings', exact: true }).click()
await settings.waitFor()
const alice = settings.locator('.search-index').filter({ hasText: /^Alice|Alice/ }).first()
await alice.scrollIntoViewIfNeeded()
check(await until(async () => /messages? indexed/.test(await alice.innerText())), 'Settings → Search shows the account\'s index')
check(await alice.getByRole('checkbox', { name: 'Trash' }).isChecked(), 'Trash is left out by default')
check(await alice.getByRole('checkbox', { name: 'Junk' }).isChecked(), 'Junk is left out by default')

step('a change starts a pass')
const range = alice.getByRole('combobox')
await range.selectOption({ label: 'The last year' })
check(await until(async () => (await alice.innerText()).includes('up to date'), 180000), 'the account is indexed up to date after the change (a fresh index fills in steps)')
await range.selectOption({ index: 0 })
check(await until(async () => (await range.inputValue()) === ''), 'back to the default range')

await alice.locator('.search-index__uses').getByText('Archive', { exact: true }).click()
check(await until(async () => await alice.getByRole('checkbox', { name: 'Archive' }).isChecked()), 'a kind of folder can be left out')
await alice.getByRole('button', { name: 'Back to the default' }).click()
check(await until(async () => !(await alice.getByRole('checkbox', { name: 'Archive' }).isChecked())), '"Back to the default" restores the defaults')
await page.keyboard.press('Escape')
await settings.waitFor({ state: 'detached' })
await page.waitForTimeout(400)

step('search across accounts')
await page.getByLabel('Search scope').selectOption('all')
await searchBox.fill(word.slice(0, -2))
await searchBox.press('Enter')
const list = page.locator('.message-list')
check(await until(async () => (await list.innerText()).includes(subject), 20000), 'a word only in the text is found, by its beginning')
check((await list.innerText()).includes('Finds words in the text of indexed mail'), 'the hint says message text was searched')

await page.getByRole('button', { name: 'Clear search' }).click()
await finish()
