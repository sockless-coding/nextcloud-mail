// Searching by description (phase 29a): the Assistant's button in the search box, a plain
// description turned into a search with operators (dev/ai-stub.mjs: "from <name>" becomes
// from:<name>), the search box showing that search, "Change the description" going back; and
// operators typed by hand.
// Needs: dev/dev.sh up, dev/dev.sh ai, the app deployed, and an account for alice@example.test (node mail.mjs).
import { execSync } from 'node:child_process'
import { check, messageRows, openInbox, start } from './lib.mjs'

const suffix = Date.now().toString().slice(-6)
const word = `harvest${suffix}`
const wanted = `Orchard ${word}`
const other = `Orchard news ${word}`
// With a Date header: after: and before: go by it (IMAP SENTSINCE), and GreenMail adds none.
const date = new Date().toUTCString().replace('GMT', '+0000')
const send = (from, subject) => execSync('curl -s --url smtp://127.0.0.1:3025 --mail-from sender@example.test --mail-rcpt alice@example.test --upload-file -',
	{ input: `From: ${from}\r\nTo: alice@example.test\r\nDate: ${date}\r\nSubject: ${subject}\r\nContent-Type: text/plain; charset=utf-8\r\n\r\nApples.\r\n` })
send('Quince <quince@example.test>', wanted)
send('Pear <pear@example.test>', other)

const { page, step, finish } = await start()
const items = messageRows(page)
const searchBox = page.getByRole('searchbox')
const describe = page.getByRole('button', { name: 'Describe what you are looking for (Assistant)' })
const subjects = async () => (await items.allInnerTexts()).join('\n')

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
await items.filter({ hasText: other }).first().waitFor({ timeout: 30000 })
step('inbox shown')

check(await describe.getAttribute('aria-pressed') === 'false', 'describing is off at first')
await describe.click()
check(await describe.getAttribute('aria-pressed') === 'true', 'the button switches describing on')
check(await searchBox.getAttribute('placeholder') === 'Describe the email you are looking for', 'the box asks for a description')

await searchBox.fill(`the mail from Quince about ${word}`)
await searchBox.press('Enter')
check(await until(async () => await searchBox.inputValue() === `from:quince ${word}`), 'the box shows the search the Assistant worked out')
check(await until(async () => (await subjects()).includes(wanted) && !(await subjects()).includes(other)), 'only the message from Quince is found')
const hint = page.locator('.message-list__described')
check((await hint.innerText()).includes(`the mail from Quince about ${word}`), 'the description is shown above the results')
check(await describe.getAttribute('aria-pressed') === 'false', 'while the box shows the search, describing is off')

await page.getByRole('button', { name: 'Change the description' }).click()
check(await searchBox.inputValue() === `the mail from Quince about ${word}`, '"Change the description" puts the description back')
check(await describe.getAttribute('aria-pressed') === 'true', 'and switches describing on again')

await page.getByRole('button', { name: 'Clear search' }).click()
await describe.click()
check(await describe.getAttribute('aria-pressed') === 'false', 'describing can be switched off')

await searchBox.fill(`${word} -from:quince`)
await searchBox.press('Enter')
check(await until(async () => (await subjects()).includes(other) && !(await subjects()).includes(wanted)), 'typed operators work: -from: leaves Quince out')

await searchBox.fill(`${word} after:2000-01-01 from:pear OR from:quince`)
await searchBox.press('Enter')
check(await until(async () => (await subjects()).includes(other) && (await subjects()).includes(wanted)), 'OR finds both senders')

await searchBox.fill('after:tomorrow')
await searchBox.press('Enter')
check(await until(async () => (await page.getByText('Write the date for after: as YYYY-MM-DD.').count()) > 0), 'a wrong date says how to write it')

await page.getByRole('button', { name: 'Clear search' }).click()
await finish()
