// Import from Nextcloud Mail: the dialog lists the user's Mail accounts with what can be imported,
// imports the chosen ones (testing both logins), and the imported accounts join the list.
// Needs: dev/dev.sh up, the app deployed, the companion enabled, Nextcloud Mail installed with
// accounts for the user, e.g.
//   dev/dev.sh occ mail:account:create admin "Bob Builder" bob@example.test greenmail 3143 none bob@example.test bob greenmail 3025 none bob@example.test bob
//   dev/dev.sh occ mail:account:create admin "Alice Relay" alice@example.test greenmail 3143 none alice@example.test alice greenmail 3025 none bob@example.test bob
// Accounts it imports are deleted again at the end. SCREENSHOT=<prefix> saves the dialog.
import { accountAction, accountNames, start } from './lib.mjs'

const { page, step, finish } = await start()

// The account list must be loaded before it is remembered: cleaning up deletes only accounts
// this run imported, and an empty "before" would make every account look new.
await page.locator('.account-rail__account').first().or(page.getByText('No mail accounts yet')).first().waitFor({ timeout: 60000 })
const before = await accountNames(page)
await page.getByRole('button', { name: 'Add account' }).first().click()
await page.getByRole('dialog').getByRole('button', { name: 'Import from Nextcloud Mail' }).click()

const dialog = page.getByRole('dialog', { name: 'Import from Nextcloud Mail' })
await dialog.locator('.mail-import__list, .notecard, .empty-content').first().waitFor({ timeout: 30000 })
const rows = async () => (await dialog.locator('.mail-import__item').allInnerTexts()).map((r) => r.replace(/\s+/g, ' ').trim())
for (const row of await rows()) {
	step(`listed: ${row}`)
}
if (process.env.SCREENSHOT) {
	await dialog.screenshot({ path: `${process.env.SCREENSHOT}-list.png` })
}

/** Addresses the dialog shows as imported in this run; imported accounts are named by their address. */
const importedHere = []
const importButton = dialog.getByRole('button', { name: /^Import \d+ accounts?$/ })
if (await importButton.count()) {
	step(`button: ${await importButton.innerText()}`)
	await importButton.click()
	await dialog.getByText('Imported').first().waitFor({ timeout: 60000 }).catch(() => {})
	await page.waitForTimeout(500)
	for (const row of await rows()) {
		step(`after import: ${row}`)
	}
	for (const item of await dialog.locator('.mail-import__item').all()) {
		if ((await item.locator('.mail-import__status').innerText()).trim() === 'Imported') {
			importedHere.push((await item.locator('.mail-import__address').innerText()).trim())
		}
	}
	if (process.env.SCREENSHOT) {
		await dialog.screenshot({ path: `${process.env.SCREENSHOT}-result.png` })
	}
}

await dialog.locator('.dialog__actions').getByRole('button', { name: /^(Close|Cancel)$/ }).click()
await dialog.waitFor({ state: 'detached' })
const after = await accountNames(page)
// Both conditions: shown as imported by the dialog, and not in the list before this run.
const imported = after.filter((name) => importedHere.includes(name) && !before.includes(name))
step(`imported in this run: ${importedHere.join(', ') || 'none'}; new in the list: ${imported.join(', ') || 'none'}`)

for (const name of imported) {
	await accountAction(page, name, 'Delete account')
	await page.getByRole('dialog').getByRole('button', { name: 'Delete' }).click()
	await page.getByRole('dialog').waitFor({ state: 'detached' })
}
step(`cleaned up ${imported.length} imported accounts`)
await finish()
