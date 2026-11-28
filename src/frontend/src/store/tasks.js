import { getCanonicalLocale, t } from '@nextcloud/l10n'
import { computed, reactive } from 'vue'
import { apiGet, apiSend } from '../api.js'

/**
 * Nextcloud Tasks: whether the user has the app and a task list to write to, and tasks made
 * from messages. The server writes them as VTODOs over CalDAV.
 */

const LAST_LIST = 'sockless_mail.lastTaskList'
const LAST_REMIND = 'sockless_mail.lastTaskReminder'

/** What the server keeps for reminders: the user's zone, and this page's address to link to. */
function reminderContext() {
	return {
		timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone,
		appLink: `${window.location.origin}${window.location.pathname}`,
	}
}

/** The reminder chosen last time ("none", or minutes before as a string); at the due time at first. */
export function preferredRemind() {
	try {
		return localStorage.getItem(LAST_REMIND) ?? '0'
	} catch {
		return '0'
	}
}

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
		...reminderContext(),
	})
	localStorage.setItem(LAST_LIST, input.calendarId)
	if (input.due && input.remind) {
		localStorage.setItem(LAST_REMIND, input.remind)
	}
	return created
}

/** The task in the Tasks app. */
export function taskUrl({ calendarId, name }) {
	return `${window.location.origin}${tasksState.appUrl ?? '/apps/tasks/'}#/calendars/${encodeURIComponent(calendarId)}/tasks/${encodeURIComponent(name)}`
}

/**
 * Tasks made from messages (server: TaskLinks), so the list and the reader can show them. A
 * message's task is found by its Message-ID in the same account (it follows moves), else by the
 * place the message had when the task was made.
 */
export const linkedState = reactive({
	/** { id, accountId, folderId, messageId, messageIdHeader, calendarId, name, title, due, completed } */
	list: [],
	loaded: false,
})

const byHeader = computed(() => {
	const map = new Map()
	for (const task of linkedState.list) {
		if (task.messageIdHeader) {
			const key = `${task.accountId}|${task.messageIdHeader}`
			map.set(key, [...(map.get(key) ?? []), task])
		}
	}
	return map
})

const byPlace = computed(() => {
	const map = new Map()
	for (const task of linkedState.list) {
		const key = `${task.accountId}|${task.folderId}|${task.messageId}`
		map.set(key, [...(map.get(key) ?? []), task])
	}
	return map
})

let linkedLoad = null

/** Reads the links again (the server first reads changes made in Tasks). Failures keep what is shown. */
export function loadLinkedTasks() {
	linkedLoad ??= apiGet('/tasks/linked')
		.then((list) => {
			linkedState.list = list
			linkedState.loaded = true
		})
		.catch(() => {})
		.finally(() => {
			linkedLoad = null
		})
	return linkedLoad
}

/** The reminder setting of a task as DuePicker takes it. */
export function remindOf(task) {
	return task.remindBefore === null || task.remindBefore === undefined ? 'none' : String(task.remindBefore)
}

/** How a task's reminder reads; null for none. */
export function remindText(task) {
	switch (task.remindBefore) {
	case 0: return /^\d{4}-\d{2}-\d{2}$/.test(task.due ?? '') ? t('sockless_mail', 'Reminder on the day') : t('sockless_mail', 'Reminder at the due time')
	case 15: return t('sockless_mail', 'Reminder 15 minutes before')
	case 60: return t('sockless_mail', 'Reminder 1 hour before')
	case 1440: return t('sockless_mail', 'Reminder 1 day before')
	default: return null
	}
}

/** Open tasks, of one account or all. */
export function openTasks(accountId = null) {
	return linkedState.list.filter((task) => !task.completed && (!accountId || task.accountId === accountId))
}

/** Open tasks that need attention now: overdue or due today (the Due folder's count). */
export function dueNowCount(accountId = null, now = new Date()) {
	const endOfToday = new Date(now.getFullYear(), now.getMonth(), now.getDate() + 1).getTime()
	return openTasks(accountId).filter((task) => task.due && dueTime(task.due) < endOfToday).length
}

/** The Due folder's heading for a task: Overdue, Today, Tomorrow, Later or No due date. */
export function dueGroup(task, now = new Date()) {
	if (!task?.due) {
		return t('sockless_mail', 'No due date')
	}
	const info = dueInfo(task.due, now)
	if (info.level === 'overdue') {
		return t('sockless_mail', 'Overdue')
	}
	const at = dueTime(task.due)
	const startOfToday = new Date(now.getFullYear(), now.getMonth(), now.getDate()).getTime()
	const days = Math.floor((at - startOfToday) / DAY)
	return days <= 0 ? t('sockless_mail', 'Today') : days === 1 ? t('sockless_mail', 'Tomorrow') : t('sockless_mail', 'Later')
}

/** Moments sort by time; a due day counts from its start, no due date last. */
export function dueTime(due) {
	if (!due) {
		return Infinity
	}
	return /^\d{4}-\d{2}-\d{2}$/.test(due) ? new Date(`${due}T00:00:00`).getTime() : new Date(due).getTime()
}

/**
 * The task of a message to show: the open one due first, else the last one done; null for none.
 * @param {string} accountId the message's account
 * @param {string} folderId its folder
 * @param {{id: string, messageIdHeader?: string}} message the message
 * @return {object|null} the task (see linkedState.list)
 */
export function taskOf(accountId, folderId, message) {
	if (!message || !linkedState.list.length) {
		return null
	}
	const tasks = [
		...(message.messageIdHeader ? byHeader.value.get(`${accountId}|${message.messageIdHeader}`) ?? [] : []),
		...(byPlace.value.get(`${accountId}|${folderId}|${message.id}`) ?? []),
	]
	if (!tasks.length) {
		return null
	}
	const open = tasks.filter((task) => !task.completed).sort((a, b) => dueTime(a.due) - dueTime(b.due))
	return open[0] ?? tasks.at(-1)
}

/** Takes a task the server sent back (made or changed) into the list at once. */
export function rememberLinked(task) {
	linkedState.list = [...linkedState.list.filter((t) => t.id !== task.id), task]
}

/**
 * @param {string} id the link
 * @param {{due?: string|null, clearDue?: boolean, completed?: boolean, remind?: string}} change what to change
 * @return {Promise<object>} the task as it is now
 */
export async function updateLinkedTask(id, change) {
	try {
		const task = await apiSend('PATCH', `/tasks/linked/${id}`, { ...change, ...reminderContext() })
		rememberLinked(task)
		return task
	} catch (e) {
		// Deleted in Tasks: the server dropped the link.
		if (e?.response?.data?.error === 'task_gone') {
			linkedState.list = linkedState.list.filter((t) => t.id !== id)
		}
		throw e
	}
}

/** Deletes the task in Nextcloud Tasks too. */
export async function deleteLinkedTask(id) {
	await apiSend('DELETE', `/tasks/linked/${id}`)
	linkedState.list = linkedState.list.filter((t) => t.id !== id)
}

const DAY = 24 * 60 * 60 * 1000

/**
 * How a due date reads and how urgent it is.
 * @param {string|null} due "yyyy-MM-dd", or a moment ("…Z", or a local time without offset)
 * @param {Date} now the time to compare with
 * @return {{short: string, long: string, level: 'overdue'|'soon'|'later', allDay: boolean}|null} null for no due date
 */
export function dueInfo(due, now = new Date()) {
	if (!due) {
		return null
	}
	const locale = getCanonicalLocale()
	const allDay = /^\d{4}-\d{2}-\d{2}$/.test(due)
	const at = allDay ? new Date(`${due}T00:00:00`) : new Date(due)
	const startOfToday = new Date(now.getFullYear(), now.getMonth(), now.getDate())
	const days = Math.round((new Date(at.getFullYear(), at.getMonth(), at.getDate()) - startOfToday) / DAY)
	const time = allDay ? '' : new Intl.DateTimeFormat(locale, { hour: 'numeric', minute: '2-digit' }).format(at)
	let day
	if (days === 0) {
		day = t('sockless_mail', 'Today')
	} else if (days === 1) {
		day = t('sockless_mail', 'Tomorrow')
	} else if (days === -1) {
		day = t('sockless_mail', 'Yesterday')
	} else if (days > 1 && days < 7) {
		day = new Intl.DateTimeFormat(locale, { weekday: 'short' }).format(at)
	} else {
		day = new Intl.DateTimeFormat(locale, { day: 'numeric', month: 'short', ...(at.getFullYear() !== now.getFullYear() ? { year: 'numeric' } : {}) }).format(at)
	}
	const short = days === 0 && time ? time : [day, time].filter(Boolean).join(' ')
	const full = new Intl.DateTimeFormat(locale, { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric', ...(allDay ? {} : { hour: 'numeric', minute: '2-digit' }) }).format(at)
	// A due day is over at its end.
	const end = allDay ? at.getTime() + DAY : at.getTime()
	const level = end <= now.getTime() ? 'overdue' : end - now.getTime() <= DAY ? 'soon' : 'later'
	return { short, long: full, level, allDay }
}
