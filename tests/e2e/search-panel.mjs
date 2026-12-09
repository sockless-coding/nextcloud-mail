// The search box (phase 30): its width and the commands giving way, the panel (scope, recent
// searches, search words), the advanced search form both ways, account:, and the chat with the
// mailbox (dev/ai-stub.mjs answers citing the first message as [1]).
// Needs: dev/dev.sh up, dev/dev.sh ai, the app deployed, and an account for alice@example.test (node mail.mjs).
// SHOTS=dir saves screenshots there.
import { execSync } from 'node:child_process'
import { check, messageRows, openInbox, start } from './lib.mjs'

const suffix = Date.now().toString().slice(-6)
const word = `meadow${suffix}`
const subject = `Lease for the ${word} flat`
const date = new Date().toUTCString().replace('GMT', '+0000')
execSync('curl -s --url smtp://127.0.0.1:3025 --mail-from landlord@example.test --mail-rcpt alice@example.test --upload-file -',
	{ input: `From: Landlord <landlord@example.test>\r\nTo: alice@example.test\r\nDate: ${date}\r\nSubject: ${subject}\r\nContent-Type: text/plain; charset=utf-8\r\n\r\nYour lease ends on 31 March 2027.\r\n` })

const { page, step, finish } = await start()
const shots = process.env.SHOTS
const shot = async (name) => shots && page.screenshot({ path: `${shots}/${name}.png` })
const searchBox = page.getByRole('searchbox')
const panel = page.locator('.search-box__panel')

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
const describe = page.getByRole('button', { name: 'Describe what you are looking for (Assistant)' })
if (await describe.count() && await describe.getAttribute('aria-pressed') === 'true') {
	await describe.click()
	await page.locator('.message-list').click({ position: { x: 5, y: 5 } })
}

step('the box keeps its room')
const width = async () => (await page.locator('.search-box__field').boundingBox()).width
check(await width() >= 318, `the search box is at least 320 px wide (${Math.round(await width())})`)
await shot('1-box')
await page.setViewportSize({ width: 1900, height: 900 })
check(await until(async () => !(await page.locator('.command-bar--compact').count())), 'wide: the commands show their labels')
await page.setViewportSize({ width: 1400, height: 900 })
check(await until(async () => (await page.locator('.command-bar--compact').count()) === 1), 'narrower: the commands keep only their icons')
check(await width() >= 318, 'and the box still has its room')

step('the panel')
await searchBox.click()
check(await until(async () => await panel.isVisible()), 'focusing opens the panel')
check(await until(async () => await width() > 500), 'the box widens while in use')
check(await panel.getByRole('button', { name: 'This folder' }).count() === 1, 'the scope is in the panel')
await panel.getByRole('button', { name: /has:attachment/ }).click()
check(await searchBox.inputValue() === 'has:attachment', 'a search word is added to the box')
await shot('2-panel')
await searchBox.fill(word)
await searchBox.press('Enter')
check(await until(async () => (await page.locator('.message-list').innerText()).includes('1 result')), 'Enter searches')
check(!(await panel.isVisible()), 'and closes the panel')

step('recent searches')
await page.getByRole('button', { name: 'Clear search' }).click()
check(await until(async () => (await panel.innerText().catch(() => '')).includes(word)), 'the search is among the recent ones')
await panel.locator('.search-box__item', { hasText: word }).first().click()
check(await until(async () => (await searchBox.inputValue()) === word && (await page.locator('.message-list').innerText()).includes('1 result')), 'a recent search runs again')
await searchBox.press('Escape')
check(await searchBox.inputValue() === word, 'Esc closes the panel and keeps the search')

step('advanced search')
await page.getByRole('button', { name: 'Advanced search' }).first().click()
const form = page.locator('.advanced-search')
await form.waitFor()
check(await form.getByLabel('Has the words').inputValue() === word, 'the form starts from the box')
await form.getByLabel('From', { exact: true }).fill('landlord')
await form.getByLabel('Date').selectOption('week')
await form.getByLabel('Search in').selectOption('all')
check((await form.locator('.advanced-search__preview').innerText()).includes(`${word} from:landlord after:`), 'the form shows the search it makes')
await shot('3-advanced')
await form.getByRole('button', { name: 'Search' }).click()
check(await until(async () => (await searchBox.inputValue()).startsWith(`${word} from:landlord after:`)), 'the box gets the search')
check(await until(async () => (await page.locator('.message-list').innerText()).includes(subject)), 'and finds the message across all accounts')
await page.getByRole('button', { name: 'Advanced search' }).first().click()
check(await form.getByLabel('From', { exact: true }).inputValue() === 'landlord', 'reopened, the form reads the box back')
check(await form.getByLabel('Date').inputValue() === 'week', 'with the date range')
await page.getByRole('button', { name: 'Close' }).first().click()

step('account:')
await searchBox.fill(`${word} account:alice@example.test`)
await searchBox.press('Enter')
check(await until(async () => (await page.locator('.message-list').innerText()).includes(subject)), 'account: with the address finds it')
await searchBox.fill(`${word} account:nobody-at-all`)
await searchBox.press('Enter')
check(await until(async () => !(await page.locator('.message-list').innerText()).includes(subject)), 'another account does not')
await page.getByRole('button', { name: 'Clear search' }).click()
await searchBox.press('Escape')

step('ask your mail')
if (await page.getByRole('tab', { name: 'Ask your mail' }).count() === 0) {
	await page.getByRole('button', { name: 'Advanced search' }).first().click()
}
const askTab = page.getByRole('tab', { name: 'Ask your mail' })
if (await askTab.count() === 0) {
	console.log('  (no Assistant: chat not offered, skipped)')
} else {
	await askTab.click()
	const chat = page.locator('.mail-chat')
	await shot('4-chat-empty')
	const question = chat.getByRole('textbox', { name: 'Your question' })
	await question.fill(`${word} lease?`)
	await question.press('Enter')
	check(await until(async () => (await chat.innerText()).includes('Stub answer from'), 60000), 'the answer arrives')
	check(await chat.getByRole('button', { name: `Open source 1: ${subject}` }).count() === 1, 'it cites the message')
	await question.fill('And the deposit?')
	await question.press('Enter')
	check(await until(async () => (await chat.locator('.mail-chat__turn').count()) === 2 && (await chat.locator('.mail-chat__turn').nth(1).innerText()).includes('Stub answer from'), 60000), 'a follow-up is answered too')
	await shot('5-chat')
	await chat.locator('.mail-chat__turn').first().getByRole('button', { name: 'Show these messages' }).click()
	check(await until(async () => (await page.locator('.message-list').innerText()).includes(subject)), 'the answer\'s messages are listed')
	check(!(await panel.isVisible()), 'and the panel closed')
	await page.getByRole('button', { name: 'Advanced search' }).first().click()
	check((await page.locator('.mail-chat__turn').count()) === 2, 'the chat is still there when reopened')
	await page.getByRole('button', { name: 'New chat' }).click()
	check((await page.locator('.mail-chat__turn').count()) === 0, 'New chat starts over')
	await page.getByRole('tab', { name: 'Search' }).click()
	await page.getByRole('button', { name: 'Close' }).first().click()
	await page.getByRole('button', { name: 'Clear search' }).click().catch(() => {})
}
await finish()
