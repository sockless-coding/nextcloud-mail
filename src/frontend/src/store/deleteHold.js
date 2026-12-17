import { showUndo } from '@nextcloud/dialogs/toast'
import { n } from '@nextcloud/l10n'
import { reactive } from 'vue'
import { hideMessages, sendDelete, sendDeleteOnExit } from './mailbox.js'

/**
 * Deletes into the Trash wait a few seconds before they are sent, with an Undo toast: the
 * messages leave the lists at once, and Undo puts them back without asking the server. One batch
 * waits at a time; a new delete sends the waiting one first. When the page closes, waiting
 * deletes go out with keepalive requests.
 *
 * While a batch waits, the server still lists its messages: isHeld() keeps them out of the list
 * (MessageList.vue) when a refresh brings them back.
 */
export const HOLD_MS = 7000

/** Keys "accountId/folderId/messageId" of messages waiting or just sent. */
const held = reactive(new Set())

/** { groups: [{ where, ids, undo }], timer, toast } */
let batch = null

/**
 * @param {string} accountId account
 * @param {string} folderId folder
 * @param {string} messageId message
 */
export function isHeld(accountId, folderId, messageId) {
	return held.size > 0 && held.has(`${accountId}/${folderId}/${messageId}`)
}

function keys({ where, ids }) {
	return ids.map((id) => `${where.accountId}/${where.folderId}/${id}`)
}

/**
 * Takes the messages out of the lists and sends their delete (to the Trash) after HOLD_MS.
 *
 * @param {{ where: {accountId: string, folderId: string}, ids: string[] }[]} groups by folder
 * @param {(group: object, error: Error) => void} onError when the delete fails once sent
 *     (the messages are back in the lists then)
 */
export function holdDelete(groups, onError) {
	flush()
	const own = {
		groups: groups.map(({ where, ids }) => ({ where, ids, undo: hideMessages(where, ids) })),
		onError,
		timer: null,
		toast: null,
	}
	for (const group of own.groups) {
		keys(group).forEach((k) => held.add(k))
	}
	const count = own.groups.reduce((sum, g) => sum + g.ids.length, 0)
	own.timer = setTimeout(() => commit(own), HOLD_MS)
	own.toast = showUndo(
		n('sockless_mail', 'Moved to Trash', '{count} messages moved to Trash', count, { count }),
		() => undo(own),
		{ timeout: HOLD_MS },
	)
	batch = own
}

/** Sends the waiting batch now. */
export function flush() {
	if (batch) {
		commit(batch)
	}
}

function settle(own) {
	clearTimeout(own.timer)
	own.toast?.hideToast()
	if (batch === own) {
		batch = null
	}
}

function commit(own) {
	settle(own)
	for (const group of own.groups) {
		sendDelete(group.where, group.ids, false, group.undo)
			.catch((e) => own.onError(group, e))
			// A refresh that started before the delete may still list the messages: keep them
			// hidden a little longer.
			.finally(() => setTimeout(() => keys(group).forEach((k) => held.delete(k)), 3000))
	}
}

function undo(own) {
	if (batch !== own) {
		return
	}
	settle(own)
	for (const group of own.groups) {
		keys(group).forEach((k) => held.delete(k))
		group.undo()
	}
}

/** Closing or reloading the page: what waits is sent anyway. */
window.addEventListener('pagehide', () => {
	if (!batch) {
		return
	}
	const own = batch
	settle(own)
	for (const group of own.groups) {
		sendDeleteOnExit(group.where, group.ids)
	}
})
