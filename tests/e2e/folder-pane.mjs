// The folder pane's view settings: a compact folder list, and the tags kept visible at the bottom
// while the folders scroll. Creates a tag of its own and deletes it again; puts the view
// settings back as they were.
// Needs: dev/dev.sh up, the app deployed, and an account for alice@example.test (node mail.mjs creates one).
import { check, folderRow, openAccount, start } from './lib.mjs'

const suffix = Date.now().toString().slice(-6)
const tagNames = [1, 2, 3, 4, 5, 6].map((i) => `Pinned ${i} ${suffix}`)
const tagName = tagNames[0]

const { page, step, finish } = await start()

async function viewSetting(name) {
	await page.getByRole('button', { name: 'View settings' }).click()
	await page.getByRole('menuitemcheckbox', { name, exact: true }).click()
	await page.keyboard.press('Escape')
}

async function tagsDialog() {
	await page.getByRole('button', { name: 'View settings' }).click()
	await page.getByRole('menuitem', { name: 'Tags', exact: true }).click()
	const dialog = page.getByRole('dialog', { name: 'Tags' })
	await dialog.waitFor()
	return dialog
}

const layout = () => page.evaluate(() => JSON.parse(localStorage.getItem(Object.keys(localStorage).find((k) => k.startsWith('sockless_mail.layout.'))) ?? '{}'))
const before = await layout()

await openAccount(page, /^Alice/)
const inbox = folderRow(page, 'Inbox')
await inbox.waitFor()

step('compact folder list')
const comfortable = (await inbox.boundingBox()).height
// The Folder list radios come after the message list's Density ones, with the same labels.
await page.getByRole('button', { name: 'View settings' }).click()
await page.getByRole('menuitemradio', { name: 'Compact', exact: true }).nth(1).click()
await page.keyboard.press('Escape')
await page.locator('.folder-pane--compact').waitFor()
const compact = (await inbox.boundingBox()).height
check(compact < comfortable && compact <= 28, `rows are smaller (${comfortable}px -> ${compact}px)`)
check(!(await page.locator('.folder-pane__account-address').isVisible()), 'the account address is hidden')

step('tags pinned at the bottom')
let dialog = await tagsDialog()
for (const name of tagNames) {
	await dialog.getByRole('textbox', { name: 'New tag' }).fill(name)
	await dialog.getByRole('button', { name: 'Add', exact: true }).click()
	await dialog.locator('.tags__row', { hasText: name }).waitFor()
}
await dialog.getByRole('button', { name: 'Done' }).click()
await dialog.waitFor({ state: 'detached' })

await page.setViewportSize({ width: 1400, height: 420 })
const pinned = page.locator('.folder-pane__pinned')
await pinned.waitFor()
const tag = pinned.getByRole('button', { name: new RegExp(tagName) })
check(await tag.isVisible(), 'the tag is in the pinned area')
const scroll = page.locator('.folder-pane__scroll')
const overflow = await scroll.evaluate((e) => e.scrollHeight > e.clientHeight)
await scroll.evaluate((e) => { e.scrollTop = 0 })
const pane = await page.locator('.folder-pane').boundingBox()
const tagBox = await tag.boundingBox()
check(tagBox.y + tagBox.height <= pane.y + pane.height + 1, `it stays in view at the bottom${overflow ? ' while the folders scroll' : ''}`)

step('resize the tags')
const splitter = page.getByRole('separator', { name: 'Resize the tags' })
const line = await splitter.boundingBox()
await page.mouse.move(line.x + line.width / 2, line.y)
await page.mouse.down()
await page.mouse.move(line.x + line.width / 2, pane.y + pane.height - 80, { steps: 5 })
await page.mouse.up()
const small = (await pinned.boundingBox()).height
check(Math.abs(small - 80) <= 3, `dragging the line sets their height (${Math.round(small)}px)`)
check(await pinned.evaluate((e) => e.scrollHeight > e.clientHeight), 'and the tags scroll inside it')
await pinned.evaluate((e) => { e.scrollTop = e.scrollHeight })
check(await pinned.getByRole('button', { name: new RegExp(tagNames.at(-1)) }).isVisible(), 'the last tag can be scrolled to')
await splitter.dblclick()
check(Math.abs((await pinned.boundingBox()).height - small) > 3, 'double-click resets it')

step('not pinned')
await viewSetting('Keep tags visible')
await pinned.waitFor({ state: 'detached' })
check(await scroll.locator('.tag-folder', { hasText: tagName }).count() === 1, 'the tags are back in the folder list')

step('clean up')
await page.setViewportSize({ width: 1400, height: 900 })
dialog = await tagsDialog()
for (const name of tagNames) {
	const row = dialog.locator('.tags__row', { hasText: name })
	await row.getByRole('button', { name: 'Actions' }).click()
	await page.getByRole('menuitem', { name: 'Delete' }).click()
	const confirm = page.getByRole('dialog', { name: `Delete ${name}?` })
	await confirm.getByRole('button', { name: 'Delete' }).click()
	await row.waitFor({ state: 'detached' })
}
await dialog.getByRole('button', { name: 'Done' }).click()
await page.evaluate((saved) => {
	const key = Object.keys(localStorage).find((k) => k.startsWith('sockless_mail.layout.'))
	if (key) {
		localStorage.setItem(key, JSON.stringify({ ...JSON.parse(localStorage.getItem(key)), folderDensity: saved.folderDensity ?? 'comfortable', pinTags: saved.pinTags ?? true, tagsHeight: saved.tagsHeight ?? null }))
	}
}, before)
check(true, 'tags deleted, view settings restored')

await finish()
