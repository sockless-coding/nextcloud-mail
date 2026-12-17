import { showError, showSuccess } from '@nextcloud/dialogs/toast'
import { t } from '@nextcloud/l10n'
import { reactive } from 'vue'
import { accountsState } from './accounts.js'
import { rowIds } from './conversationRows.js'
import { flush, holdDelete } from './deleteHold.js'
import { createFolder, deleteFolder, deleteMessages, loadFolders, loadRawMessage, mailboxState, moveMessages, renameFolder, setFlags, setTags } from './mailbox.js'
import { ruleFromMessage } from './rules.js'

/**
 * User-facing message and folder actions: run the store change, report failures as toasts and
 * drive the shared dialogs (rendered once in App.vue). Message actions take the messages'
 * folder, { accountId, folderId } (see mailbox.js).
 */
export const dialogs = reactive({
	/** Messages waiting for a target folder: { where, messageIds }. */
	move: null,
	/**
	 * Messages waiting for confirmation to delete permanently: { groups: [{ where, ids }], reason },
	 * reason "shift" (Shift+Delete), "trash" (deleting in Trash) or "noTrash" (account without one).
	 */
	confirmPermanent: null,
	/** Folder name prompt: { title, label, value, submit(name) -> Promise } */
	folderName: null,
	/** Account form: { account } (account null for a new one). */
	accountForm: null,
	/** Importing accounts from Nextcloud Mail. */
	mailImport: false,
	/** Account waiting for confirmation to be removed. */
	accountToDelete: null,
	oauthSettings: false,
	/** A sender to add to the address book: { name, address }. */
	addContact: null,
	/** A message to make a task from: { where, message }. */
	createTask: null,
	/** A task made from a message whose due date to change (see store/tasks.js linkedState). */
	changeDue: null,
	/** The keyboard shortcut help. */
	shortcuts: false,
	/** The domains exempt from suspicious-sender warnings. */
	trustedSenders: false,
	/** The senders whose remote images load without asking. */
	imageSenders: false,
	/** The rules dialog: { account, draft } (draft: a new rule to open in the editor, or null). */
	rules: null,
	/** A folder waiting for confirmation to be deleted: { accountId, folder }. */
	folderToDelete: null,
	/** Messages to tag: { rows } (rows as in selection.js). */
	tagPicker: null,
	/** The tag manager. */
	tags: false,
	/** The send later presets. */
	sendLaterPresets: false,
	/** The settings dialog. */
	settings: false,
	/** The account whose colour, badge and "All accounts" choice are being changed. */
	accountAppearance: null,
})

function fail(what, e) {
	showError(t('sockless_mail', '{action} failed: {error}', { action: what, error: e.message }))
}

export async function toggleSeen(where, message) {
	try {
		await setFlags(where, [message.id], { seen: !message.seen })
	} catch (e) {
		fail(message.seen ? t('sockless_mail', 'Marking as unread') : t('sockless_mail', 'Marking as read'), e)
	}
}

export async function toggleFlagged(where, message) {
	try {
		await setFlags(where, [message.id], { flagged: !message.flagged })
	} catch (e) {
		fail(t('sockless_mail', 'Flagging'), e)
	}
}

/**
 * Flags a row, or takes the flag off: a conversation's newest message gets the flag, and every
 * flagged message of it loses it.
 */
export async function toggleFlaggedRow(row) {
	const flagged = !row.message.flagged
	const ids = flagged ? [row.conversation?.newest.id ?? row.message.id] : rowIds(row)
	try {
		await setFlags(row, ids, { flagged })
	} catch (e) {
		fail(flagged ? t('sockless_mail', 'Flagging') : t('sockless_mail', 'Removing the flag'), e)
	}
}

/**
 * Actions on several rows at once ({ accountId, folderId, message }, see selection.js); the
 * rows may come from different folders and accounts, so each folder gets its own request.
 */
function byFolder(rows) {
	const groups = new Map()
	for (const row of rows) {
		const key = `${row.accountId}/${row.folderId}`
		if (!groups.has(key)) {
			groups.set(key, { where: { accountId: row.accountId, folderId: row.folderId }, ids: [] })
		}
		groups.get(key).ids.push(...rowIds(row))
	}
	return [...groups.values()]
}

export async function setSeenRows(rows, seen) {
	try {
		await Promise.all(byFolder(rows).map(({ where, ids }) => setFlags(where, ids, { seen })))
	} catch (e) {
		fail(seen ? t('sockless_mail', 'Marking as read') : t('sockless_mail', 'Marking as unread'), e)
	}
}

export async function setFlaggedRows(rows, flagged) {
	try {
		await Promise.all(byFolder(rows).map(({ where, ids }) => setFlags(where, ids, { flagged })))
	} catch (e) {
		fail(t('sockless_mail', 'Flagging'), e)
	}
}

/** Puts a tag on the rows, or takes it off; rows of several folders get a request each. */
export async function setTagOnRows(rows, tag, on) {
	try {
		await Promise.all(byFolder(rows).map(({ where, ids }) => setTags(where, ids, on ? { add: [tag] } : { remove: [tag] })))
	} catch (e) {
		fail(on ? t('sockless_mail', 'Tagging') : t('sockless_mail', 'Removing the tag'), e)
	}
}

export function askTags(rows) {
	if (rows.length) {
		dialogs.tagPicker = { rows }
	}
}

/**
 * Deletes the rows: into the Trash, held back a few seconds with Undo (store/deleteHold.js); in
 * the Trash, without one, or with permanent (Shift+Delete), permanently after asking.
 */
export async function removeRows(rows, { permanent = false } = {}) {
	await removeGroups(byFolder(rows), permanent)
}

/** Moving needs one source folder: the target is chosen among that account's folders. */
export function canMoveRows(rows) {
	return rows.length > 0 && byFolder(rows).length === 1
}

export async function askMoveRows(rows) {
	const [{ where, ids }] = byFolder(rows)
	await askMove(where, ids)
}

export async function askMove(where, messageIds) {
	// In a unified view the account's folders may not have been loaded yet.
	if (!mailboxState.folders[where.accountId]?.list.length) {
		await loadFolders(where.accountId)
	}
	dialogs.move = { where: { accountId: where.accountId, folderId: where.folderId }, messageIds }
}

export async function moveTo({ where, messageIds }, targetFolderId) {
	try {
		await moveMessages(where, messageIds, targetFolderId)
	} catch (e) {
		fail(t('sockless_mail', 'Moving'), e)
	}
}

/** removeRows for messages of one folder. */
export async function remove(where, messageIds, { permanent = false } = {}) {
	await removeGroups([{ where, ids: messageIds }], permanent)
}

async function removeGroups(groups, permanent) {
	if (!groups.length) {
		return
	}
	if (permanent) {
		dialogs.confirmPermanent = { groups, reason: 'shift' }
		return
	}
	const kinds = await Promise.all(groups.map((g) => trashOf(g.where)))
	const hold = groups.filter((_, i) => kinds[i] === 'elsewhere' || kinds[i] === 'unknown')
	const ask = groups.filter((_, i) => kinds[i] === 'here' || kinds[i] === 'none')
	if (hold.length) {
		holdDelete(hold, ({ where, ids }, e) => {
			if (e.code === 'no_trash') {
				dialogs.confirmPermanent = { groups: [{ where, ids }], reason: 'noTrash' }
			} else {
				fail(t('sockless_mail', 'Deleting'), e)
			}
		})
	}
	if (ask.length) {
		dialogs.confirmPermanent = { groups: ask, reason: kinds.includes('none') ? 'noTrash' : 'trash' }
	}
}

/**
 * Where the account's Trash is from the folder's point of view: here (the folder is the Trash),
 * elsewhere, none, or unknown (the folders could not be listed; the server decides then).
 */
async function trashOf({ accountId, folderId }) {
	if (!mailboxState.folders[accountId]?.list.length) {
		try {
			await loadFolders(accountId, true)
		} catch {
			return 'unknown'
		}
	}
	const list = mailboxState.folders[accountId]?.list ?? []
	if (!list.length) {
		return 'unknown'
	}
	const trash = list.find((f) => f.specialUse === 'trash' && f.selectable !== false)
	return !trash ? 'none' : trash.id === folderId ? 'here' : 'elsewhere'
}

export async function removePermanently({ groups }) {
	flush()
	try {
		await Promise.all(groups.map(({ where, ids }) => deleteMessages(where, ids, true)))
	} catch (e) {
		fail(t('sockless_mail', 'Deleting'), e)
	}
}

/** Errors of the name prompt are shown in the dialog itself, so these rethrow. */
export function askNewFolder(accountId, parent = null) {
	dialogs.folderName = {
		title: parent ? t('sockless_mail', 'New subfolder of {name}', { name: parent.name }) : t('sockless_mail', 'New folder'),
		value: '',
		submitLabel: t('sockless_mail', 'Create'),
		submit: async (name) => {
			await createFolder(accountId, name, parent?.id ?? null)
			showSuccess(t('sockless_mail', 'Folder {name} created', { name }))
		},
	}
}

export function askRenameFolder(accountId, folder) {
	dialogs.folderName = {
		title: t('sockless_mail', 'Rename {name}', { name: folder.name }),
		value: folder.name,
		submitLabel: t('sockless_mail', 'Rename'),
		submit: (name) => renameFolder(accountId, folder.id, name),
	}
}

/** Opens the rules dialog with a new rule for mail like this message. */
export async function createRuleFrom(where, message) {
	const account = accountsState.accounts.find((a) => a.id === where.accountId)
	if (!account) {
		return
	}
	let headers = ''
	try {
		headers = (await loadRawMessage(where, message.id, 'headers')).headers
	} catch {
		// Without the headers the rule goes by the sender, which the summary has.
	}
	dialogs.rules = { account, draft: ruleFromMessage(message, headers) }
}

export function askDeleteFolder(accountId, folder) {
	dialogs.folderToDelete = { accountId, folder }
}

export async function removeFolder({ accountId, folder }) {
	try {
		await deleteFolder(accountId, folder.id)
		showSuccess(t('sockless_mail', 'Folder {name} deleted', { name: folder.name }))
	} catch (e) {
		fail(t('sockless_mail', 'Deleting the folder'), e)
	}
}

/** Folders of the messages' account they can be moved to: selectable, not their own, with their path. */
export function moveTargets({ accountId, folderId }) {
	const folders = mailboxState.folders[accountId]?.list ?? []
	const byId = new Map(folders.map((f) => [f.id, f]))
	const path = (f) => (f.parentId && byId.has(f.parentId) ? `${path(byId.get(f.parentId))} / ${f.name}` : f.name)
	return folders
		.filter((f) => f.selectable && f.id !== folderId)
		.map((f) => ({ ...f, path: path(f) }))
}
