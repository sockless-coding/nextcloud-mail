import { reactive } from 'vue'
import { apiGet, apiSend } from '../api.js'

/**
 * Nextcloud Tasks: whether the user has the app and a task list to write to, and tasks made
 * from messages. The server writes them as VTODOs over CalDAV.
 */

const LAST_LIST = 'sockless_mail.lastTaskList'

export const tasksState = reactive({
	/** The Tasks app is enabled for the user ("Create task" shows; the dialog can make a list). */
	available: false,
	/** The Tasks app's path on this Nextcloud ("/apps/tasks/"). */
	appUrl: null,
	/** Task lists ({ id, name, color, writable }); Deck boards are read-only ones. */
	lists: [],
})

/** Waits before asking again after a failure: 30 s, doubling up to 10 minutes. */
const RETRY_FIRST = 30 * 1000
const RETRY_MAX = 10 * 60 * 1000
let retryDelay = RETRY_FIRST
let retryTimer = null

/**
 * Asks the server again; "Create task" shows only when this says so. When Nextcloud could not
 * say (or the request failed) it stays as it was and asks again later on its own.
 */
export async function loadTasks() {
	clearTimeout(retryTimer)
	retryTimer = null
	try {
		Object.assign(tasksState, await apiGet('/tasks'))
		retryDelay = RETRY_FIRST
	} catch {
		retryTimer = setTimeout(loadTasks, retryDelay)
		retryDelay = Math.min(retryDelay * 2, RETRY_MAX)
	}
	return tasksState
}

/**
 * Makes a task list for a user who has none to write to.
 * @param {string} name its name
 * @return {Promise<{id: string, name: string, color: string, writable: boolean}>} the new list
 */
export async function createTaskList(name) {
	const list = await apiSend('POST', '/tasks/lists', { name })
	tasksState.lists = [...tasksState.lists, list]
	return list
}

/** The task list used last time, if it is still there and writable. */
export function preferredList(lists) {
	const writable = lists.filter((l) => l.writable)
	return writable.find((l) => l.id === localStorage.getItem(LAST_LIST)) ?? writable[0] ?? null
}

/**
 * @param {{accountId: string, folderId: string}} where the message's folder
 * @param {string} messageId the message
 * @param {{calendarId: string, title: string, due: string|null, includeText: boolean}} input the task
 * @return {Promise<{calendarId: string, name: string, uid: string}>} where it was stored
 */
export async function createTask(where, messageId, input) {
	const created = await apiSend('POST', `/accounts/${where.accountId}/folders/${where.folderId}/messages/${messageId}/task`, {
		...input,
		timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone,
	})
	localStorage.setItem(LAST_LIST, input.calendarId)
	return created
}

/** The task in the Tasks app. */
export function taskUrl({ calendarId, name }) {
	return `${window.location.origin}${tasksState.appUrl ?? '/apps/tasks/'}#/calendars/${encodeURIComponent(calendarId)}/tasks/${encodeURIComponent(name)}`
}
