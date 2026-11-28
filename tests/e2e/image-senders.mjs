// Image senders: "Always show images" on the remote images notice, automatic loading for the next
// message from that domain, the notice with Stop, a forged sender (DMARC fail) that stays blocked,
// and the Image senders dialog.
// Needs: dev/dev.sh up, the app deployed, and an account for alice@example.test (node mail.mjs creates one).
import { execSync } from 'node:child_process'
import { check, messageRows, openInbox, start } from './lib.mjs'

const suffix = Date.now().toString().slice(-6)
const domain = `shop${suffix}.example`
const first = `Spring deals ${suffix}`
const second = `Summer deals ${suffix}`
const forged = `Urgent deals ${suffix}`
const html = '<p>Our offers</p><p><img src="https://picsum.photos/seed/sockless/200/80" alt="remote image"></p>'
const send = (from, subject, extra = '') => execSync('curl -s --url smtp://127.0.0.1:3025 --mail-from images@example.test --mail-rcpt alice@example.test --upload-file -',
	{ input: `${extra}From: ${from}\r\nTo: alice@example.test\r\nSubject: ${subject}\r\nMIME-Version: 1.0\r\nContent-Type: text/html; charset=utf-8\r\n\r\n${html}\r\n` })
send(`Shop <news@${domain}>`, first)
send(`Shop <offers@mail.${domain}>`, second)
send(`Shop <news@${domain}>`, forged, `Authentication-Results: mx.example.test; dmarc=fail header.from=${domain}\r\n`)

const { page, step, finish } = await start()
const items = messageRows(page)
const item = (subject) => items.filter({ hasText: subject }).first()
const notice = page.locator('.message-view__notice')
const remoteSrc = () => page.locator('iframe.message-body').evaluate((f) => f.contentDocument?.querySelector('img[alt="remote image"]')?.getAttribute('src') ?? null).catch(() => null)

async function until(condition, timeoutMs = 15000) {
	for (let waited = 0; waited < timeoutMs; waited += 250) {
		if (await condition()) {
			return true
		}
		await page.waitForTimeout(250)
	}
	return false
}

async function openRow(subject) {
	const shown = async () => (await page.locator('.message-view h2').innerText().catch(() => '')) === subject
	await until(async () => {
		if (!(await shown())) {
			await item(subject).click()
		}
		await page.waitForTimeout(1000)
		return await shown()
	})
}

await openInbox(page, /^Alice/)
await item(forged).waitFor({ timeout: 20000 })

step('blocked, with the menu')
await openRow(first)
check(await until(async () => (await notice.innerText().catch(() => '')).includes('Remote images are blocked to protect your privacy.')), 'images are blocked at first')
check(await remoteSrc() === null, 'no remote source in the body')
await notice.getByRole('button', { name: 'Always show images' }).click()
check(await until(async () => await page.getByRole('menuitem', { name: `Always from news@${domain}` }).count() === 1), 'the menu offers the address')
await page.getByRole('menuitem', { name: `Always from anyone at ${domain}` }).click()
check(await until(async () => (await remoteSrc())?.includes('image-proxy?token=')), 'the images load through the proxy at once')
check(await until(async () => (await notice.innerText()).includes(`Images from ${domain} are shown automatically.`)), 'the notice names the entry')

step('the next message from a subdomain')
await openRow(second)
check(await until(async () => (await remoteSrc())?.includes('image-proxy?token=')), 'images load without asking')
check((await notice.innerText()).includes(`Images from ${domain} are shown automatically.`), 'and say why')

step('a forged sender')
await openRow(forged)
check(await until(async () => (await notice.innerText().catch(() => '')).includes('the sender could not be verified')), 'DMARC failed: the list does not apply')
check(await remoteSrc() === null, 'no remote source in the body')
check(await notice.getByRole('button', { name: 'Always show images' }).count() === 0, 'no menu to add it again')

step('the dialog')
await page.getByRole('button', { name: 'View settings' }).click()
await page.getByRole('menuitem', { name: 'Image senders' }).click()
const dialog = page.getByRole('dialog', { name: 'Image senders' })
check(await until(async () => await dialog.getByText(domain, { exact: true }).count() === 1), 'lists the domain')
await dialog.getByLabel('Email address or domain').fill(`Someone@Other${suffix}.example`)
await dialog.getByRole('button', { name: 'Add' }).click()
check(await until(async () => await dialog.getByText(`someone@other${suffix}.example`, { exact: true }).count() === 1), 'adds an address, normalized')
await dialog.getByRole('button', { name: `Remove someone@other${suffix}.example` }).click()
check(await until(async () => await dialog.getByText(`someone@other${suffix}.example`, { exact: true }).count() === 0), 'removes it')
await dialog.getByRole('button', { name: 'Close' }).click()

step('Stop')
await openRow(second)
await until(async () => (await notice.innerText().catch(() => '')).includes('shown automatically'))
await notice.getByRole('button', { name: 'Stop' }).click()
check(await until(async () => (await notice.innerText().catch(() => '')).includes('Remote images are blocked to protect your privacy.')), 'blocked again')
check(await remoteSrc() === null, 'the remote source is gone')

await finish()
