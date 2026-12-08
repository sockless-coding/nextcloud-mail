// Asking about search results (phase 29d): search, "Ask about these results", the Assistant's
// answer (dev/ai-stub.mjs cites the first source as [1]), a citation opening its message, and a
// new search dropping the answer.
// Needs: dev/dev.sh up, dev/dev.sh ai, the app deployed, and an account for alice@example.test (node mail.mjs).
import { execSync } from 'node:child_process'
import { check, messageRows, openInbox, start } from './lib.mjs'

const suffix = Date.now().toString().slice(-6)
const word = `tenancy${suffix}`
const subject = `Lease renewal ${word}`
const date = new Date().toUTCString().replace('GMT', '+0000')
execSync('curl -s --url smtp://127.0.0.1:3025 --mail-from landlord@example.test --mail-rcpt alice@example.test --upload-file -',
	{ input: `From: Landlord <landlord@example.test>\r\nTo: alice@example.test\r\nDate: ${date}\r\nSubject: ${subject}\r\nContent-Type: text/plain; charset=utf-8\r\n\r\nYour lease ends on 31 March 2027.\r\n` })

const { page, step, finish } = await start()
const searchBox = page.getByRole('searchbox')

async function until(condition, timeout = 30000) {
	for (const end = Date.now() + timeout; Date.now() < end;) {
		if (await condition()) {
			return true
		}
		await page.waitForTimeout(250)
	}
	return false
}

await openInbox(page, /^Alice/)
await messageRows(page).filter({ hasText: subject }).first().waitFor({ timeout: 30000 })

step('search, then ask')
// Describing would turn the words into a search first; this test types a search.
const describe = page.getByRole('button', { name: 'Describe what you are looking for (Assistant)' })
if (await describe.getAttribute('aria-pressed') === 'true') {
	await describe.click()
}
await searchBox.fill(word)
await searchBox.press('Enter')
check(await until(async () => (await page.locator('.message-list').innerText()).includes('1 result')), 'the search finds the lease')
await page.getByRole('button', { name: 'Ask about these results' }).click()
const card = page.getByRole('region', { name: 'Ask about these results' })
const question = card.getByRole('textbox', { name: 'Your question' })
check(await question.inputValue() === word, 'the question starts with the search')
check((await card.innerText()).includes('The answer comes from the first result'), 'the card says what is sent')
await question.fill('When does my lease end?')
await card.getByRole('button', { name: 'Ask', exact: true }).click()
check(await until(async () => (await card.innerText()).includes('Stub answer from 1 emails')), 'the answer arrives')
const cite = card.getByRole('button', { name: `Open source 1: ${subject}` })
check(await cite.count() === 1, 'the citation [1] is a button naming its message')
check((await card.locator('.ask-card__sources').innerText()).includes(subject), 'the sources are listed')

step('a citation opens its message')
await cite.click()
check(await until(async () => (await page.locator('.message-view').innerText().catch(() => '')).includes(subject)), 'the cited message opens')

step('a new search drops the answer')
await searchBox.fill(`${word} lease`)
await searchBox.press('Enter')
check(await until(async () => (await card.locator('.assistant-card').count()) === 0), 'the answer is gone, the question stays to ask again')
await card.getByRole('button', { name: 'Close' }).click()
check(await until(async () => (await page.getByRole('button', { name: 'Ask about these results' }).count()) === 1), 'closed, the button is back')
await page.getByRole('button', { name: 'Clear search' }).click()
await finish()
