import { getLanguage, t } from '@nextcloud/l10n'
import { reactive } from 'vue'
import { apiGet, apiSend } from '../api.js'
import { push } from './push.js'

/**
 * The Nextcloud Assistant (AssistantService.cs): tasks run by the AI provider the admin set up in
 * Nextcloud. Nothing runs unless the user asks. Nextcloud tells the server when a task ends, and
 * the server nudges the browser (push.js); without the push channel the browser asks itself.
 */

const NOTHING = { available: false, summarize: false, write: false, rewrite: [], tones: [], languages: [], checkScam: false, search: false, answer: false }

export const assistantState = reactive({
	/** The admin allows it and Nextcloud has a provider for at least one of the tasks. */
	available: false,
	summarize: false,
	/** Writing messages (the free prompt). */
	write: false,
	/** The rewrites on offer: 'tone', 'fix', 'shorter', 'clearer', 'translate', 'custom'. */
	rewrite: [],
	/** The provider's own tones for rewriting ({ name, value }); empty: the app's (TONES). */
	tones: [],
	/** Translation targets ({ name, value }), also for translating messages (when rewrite has 'translate'). */
	languages: [],
	/** The reader's phishing and scam check. */
	checkScam: false,
	/** Searching in plain language (search.js askAssistant). */
	search: false,
	/** Answering questions from search results (askAboutResults). */
	answer: false,
})

/**
 * A question about the search results shown: { open, question, entry (a request like the
 * composer's, or null), sources (the hits it was asked about, numbered from 1), skipped (numbers
 * of sources left out, such as encrypted ones) }.
 */
export const askState = reactive({ open: false, question: '', entry: null, sources: [], skipped: [] })

/** The answer reads at most this many results, best first (AssistantService.MaxAnswerSources). */
export const MAX_ANSWER_SOURCES = 8

/**
 * Asks the Assistant to answer the question from the first results.
 *
 * @param {string} question what the user wants to know
 * @param {Array<{accountId: string, folderId: string, message: object}>} hits the search results, best first
 */
export function askAboutResults(question, hits) {
	if (askState.entry && isWorking(askState.entry)) {
		cancelRequest(askState.entry)
	}
	const sources = hits.slice(0, MAX_ANSWER_SOURCES)
	const entry = reactive({ taskId: null, status: 'starting', output: null, error: null, startedAt: Date.now() })
	Object.assign(askState, { question, entry, sources, skipped: [] })
	apiSend('POST', '/assistant/answer', {
		question,
		sources: sources.map((h) => ({ accountId: h.accountId, folderId: h.folderId, messageId: h.message.id })),
		timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone,
		language: userLanguageName(),
	}).then((answer) => {
		if (entry.status !== 'starting') {
			apiSend('POST', `/assistant/tasks/${answer.task.id}/cancel`).catch(() => {})
			return
		}
		askState.skipped = answer.skipped ?? []
		apply(entry, answer.task)
		track(entry)
	}, (e) => {
		if (entry.status === 'starting') {
			Object.assign(entry, { status: 'failed', error: errorOf(e) })
		}
	})
}

/** Drops the answer (the results changed); the question stays open to ask again. */
export function resetAnswer() {
	if (askState.entry && isWorking(askState.entry)) {
		cancelRequest(askState.entry)
	}
	Object.assign(askState, { entry: null, sources: [], skipped: [] })
}

/** Closes the question (cancelling an answer still being written). */
export function closeAsk() {
	if (askState.entry && isWorking(askState.entry)) {
		cancelRequest(askState.entry)
	}
	Object.assign(askState, { open: false, entry: null, sources: [], skipped: [] })
}

/** Tones for writing, and for rewriting without the provider's own; the values go to the server (AssistantPrompts.Tones). */
export const TONES = [
	{ value: 'neutral', get name() { return t('sockless_mail', 'Neutral') } },
	{ value: 'friendly', get name() { return t('sockless_mail', 'Friendly') } },
	{ value: 'formal', get name() { return t('sockless_mail', 'Formal') } },
	{ value: 'concise', get name() { return t('sockless_mail', 'Concise') } },
	{ value: 'warm', get name() { return t('sockless_mail', 'Warm') } },
	{ value: 'apologetic', get name() { return t('sockless_mail', 'Apologetic') } },
	{ value: 'confident', get name() { return t('sockless_mail', 'Confident') } },
	{ value: 'enthusiastic', get name() { return t('sockless_mail', 'Enthusiastic') } },
]

/** The tones to rewrite in: the provider's, or the app's without "neutral". */
export const rewriteTones = () => assistantState.tones.length ? assistantState.tones : TONES.filter((tone) => tone.value !== 'neutral')

/**
 * What the Assistant did for messages in this tab, by message key ("accountId/folderId/messageId").
 * Each entry is { taskId, status ('starting', 'scheduled', 'running', 'successful', 'failed',
 * 'cancelled', 'unknown'), output, error, startedAt (ms) } plus its own fields: a summary's scope
 * ('conversation' | 'message') and messageCount, a translation's language and truncated.
 */
export const summaries = reactive({})
export const translations = reactive({})
export const scamChecks = reactive({})

/**
 * The language to translate into: the user's Nextcloud language when the provider offers it (by
 * code, or by English name in the app's own list), else the browser's, else the first one.
 */
export function preferredLanguage() {
	const languages = assistantState.languages
	for (const tag of [getLanguage(), navigator.language]) {
		const code = tag?.split(/[-_]/)[0]
		const english = code && new Intl.DisplayNames(['en'], { type: 'language' }).of(code)
		const found = languages.find((l) => l.value === tag || l.value === code || l.value === english)
		if (found) {
			return found.value
		}
	}
	return languages[0]?.value ?? null
}

/** The user's language by its English name ("German"), for answers the model writes itself. */
export function userLanguageName() {
	const code = getLanguage()?.split(/[-_]/)[0] || 'en'
	try {
		return new Intl.DisplayNames(['en'], { type: 'language' }).of(code) ?? 'English'
	} catch {
		return 'English'
	}
}

/** Waiting without the push channel: often at first, then less. */
const POLL_FAST_MS = 3000
const POLL_SLOW_MS = 10_000
const FAST_FOR_MS = 30_000
/** With the push channel the nudge usually comes first; this only catches a missed one. */
const POLL_PUSHED_MS = 20_000

const FINISHED = new Set(['successful', 'failed', 'cancelled', 'unknown'])

let pollTimer = null

/** Asks the server again; the Assistant's buttons show only when this says so. Failures leave them hidden. */
export async function loadAssistant() {
	try {
		Object.assign(assistantState, await apiGet('/assistant'))
	} catch {
		Object.assign(assistantState, NOTHING)
	}
	return assistantState
}

export const summaryKey = (where, messageId) => `${where.accountId}/${where.folderId}/${messageId}`

/** Whether the entry is still waiting for its task. */
export const isWorking = (entry) => !!entry && !FINISHED.has(entry.status)

function errorOf(e) {
	const data = e?.response?.data
	return data?.message ?? (e?.response ? `HTTP ${e.response.status}` : String(e?.message ?? e))
}

/**
 * Starts a task for a message, kept in map under the message's key. One running before for the
 * same message is cancelled.
 *
 * @param {object} map summaries, translations or scamChecks
 * @param {{accountId: string, folderId: string}} where the message's folder
 * @param {string} messageId the message
 * @param {string} action the endpoint under the message ('summary', 'translation', 'scam-check')
 * @param {object} body the request
 * @param {object} fields the entry's own fields from the start
 */
async function runForMessage(map, where, messageId, action, body, fields = {}) {
	const key = summaryKey(where, messageId)
	if (isWorking(map[key])) {
		cancelRequest(map[key])
	}
	map[key] = { taskId: null, status: 'starting', output: null, error: null, startedAt: Date.now(), ...fields }
	const entry = map[key]
	try {
		const answer = await apiSend('POST', `/accounts/${where.accountId}/folders/${where.folderId}/messages/${messageId}/${action}`, body)
		const { task, ...rest } = answer.task ? answer : { task: answer }
		// Dismissed or asked again meanwhile: this answer is no longer wanted.
		if (map[key] !== entry || entry.status !== 'starting') {
			apiSend('POST', `/assistant/tasks/${task.id}/cancel`).catch(() => {})
			return
		}
		Object.assign(entry, rest)
		apply(entry, task)
		track(entry)
	} catch (e) {
		if (entry.status === 'starting') {
			Object.assign(entry, { status: 'failed', error: errorOf(e) })
		}
	}
}

/**
 * Asks for a summary of the message, or of its whole conversation (the default).
 *
 * @param {{accountId: string, folderId: string}} where the message's folder
 * @param {string} messageId the message
 * @param {'conversation'|'message'} scope what to summarize
 */
export function summarize(where, messageId, scope = 'conversation') {
	const messageCount = summaries[summaryKey(where, messageId)]?.messageCount ?? 0
	return runForMessage(summaries, where, messageId, 'summary',
		{ scope, timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone }, { scope, messageCount })
}

/**
 * Translates the message (subject and text) into one of assistantState.languages.
 *
 * @param {{accountId: string, folderId: string}} where the message's folder
 * @param {string} messageId the message
 * @param {string} language a language's value
 */
export function translateMessage(where, messageId, language = preferredLanguage()) {
	return runForMessage(translations, where, messageId, 'translation', { language }, { language, truncated: false })
}

/**
 * Asks whether the message is phishing or a scam; the answer is JSON (see scamVerdict).
 *
 * @param {{accountId: string, folderId: string}} where the message's folder
 * @param {string} messageId the message
 */
export function checkScam(where, messageId) {
	return runForMessage(scamChecks, where, messageId, 'scam-check', { language: userLanguageName() })
}

/**
 * The scam check's answer: { verdict ('safe' | 'suspicious' | 'scam' | null), summary, reasons,
 * advice }. Models wrap JSON in code fences or add words around it, and a provider's output limit
 * can cut the JSON off (see closeJson); an answer that is no JSON at all comes back as its text,
 * without a verdict.
 *
 * @param {string} output the task's output
 */
export function scamVerdict(output) {
	const text = (output ?? '').trim()
	const start = text.indexOf('{')
	const end = text.lastIndexOf('}')
	try {
		const parsed = parseObject(text.slice(start, end + 1)) ?? (start >= 0 ? closeJson(text.slice(start)) : null)
		if (!parsed) {
			throw new Error('no JSON')
		}
		const verdict = ['safe', 'suspicious', 'scam'].includes(parsed.verdict) ? parsed.verdict : null
		const reasons = Array.isArray(parsed.reasons) ? parsed.reasons.filter((r) => typeof r === 'string' && r.trim()).slice(0, 8) : []
		return {
			verdict,
			summary: typeof parsed.summary === 'string' ? parsed.summary : '',
			reasons,
			advice: typeof parsed.advice === 'string' ? parsed.advice : '',
		}
	} catch {
		return { verdict: null, summary: text, reasons: [], advice: '' }
	}
}

/** The JSON object in text, or null. */
function parseObject(text) {
	try {
		const parsed = JSON.parse(text)
		return parsed && typeof parsed === 'object' && !Array.isArray(parsed) ? parsed : null
	} catch {
		return null
	}
}

/**
 * A JSON object that was cut off, closed again: the open string, arrays and objects are closed,
 * and a value cut off in the middle (or a key without its value) is left out rather than shown
 * half-written. Null when nothing can be saved.
 *
 * @param {string} text the JSON from its opening brace on
 */
function closeJson(text) {
	const closers = { '{': '}', '[': ']' }
	const stack = []
	// Where each value ends (before a comma, outside strings) and what was open there.
	const cuts = []
	let inString = false
	let escaped = false
	for (let i = 0; i < text.length; i++) {
		const c = text[i]
		if (inString) {
			if (escaped) {
				escaped = false
			} else if (c === '\\') {
				escaped = true
			} else if (c === '"') {
				inString = false
			}
		} else if (c === '"') {
			inString = true
		} else if (c === '{' || c === '[') {
			stack.push(c)
		} else if (c === '}' || c === ']') {
			stack.pop()
		} else if (c === ',') {
			cuts.push({ at: i, open: [...stack] })
		}
	}

	const close = (open) => open.slice().reverse().map((c) => closers[c]).join('')
	if (!inString) {
		const whole = parseObject(text.replace(/[\s,]*$/, '') + close(stack))
		if (whole) {
			return whole
		}
	}
	for (const cut of cuts.reverse()) {
		const parsed = parseObject(text.slice(0, cut.at) + close(cut.open))
		if (parsed) {
			return parsed
		}
	}
	return null
}

/** Removes what the Assistant did for a message (cancelling it while it runs). */
export function dismiss(map, key) {
	if (isWorking(map[key])) {
		cancelRequest(map[key])
	}
	delete map[key]
}

/**
 * Starts a composer request: a reactive { taskId, status, output, error, startedAt } like a
 * summary's, which follows its task until it ends.
 *
 * @param {string} path '/assistant/write' or '/assistant/rewrite'
 * @param {object} body the request (WriteInput or RewriteInput on the server)
 */
function startRequest(path, body) {
	const entry = reactive({ taskId: null, status: 'starting', output: null, error: null, skipped: [], startedAt: Date.now() })
	apiSend('POST', path, body).then((result) => {
		// An answer comes as { task, skipped }; the rest as the task itself.
		const task = result.task ?? result
		if (result.skipped) {
			entry.skipped = result.skipped
		}
		// Cancelled meanwhile: the task started all the same, so stop it too.
		if (entry.status !== 'starting') {
			apiSend('POST', `/assistant/tasks/${task.id}/cancel`).catch(() => {})
			return
		}
		apply(entry, task)
		track(entry)
	}, (e) => {
		if (entry.status === 'starting') {
			Object.assign(entry, { status: 'failed', error: errorOf(e) })
		}
	})
	return entry
}

/**
 * A message written from what the user says it should say: a reply (with the conversation),
 * the note for a forward, or a new message.
 *
 * @param {{instruction: string, tone: string, subject?: string, to?: string, senderName?: string, current?: string,
 *   source?: {accountId: string, folderId: string, messageId: string, mode: string}}} input what to write
 */
export const writeMessage = (input) => startRequest('/assistant/write', { ...input, timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone })

/**
 * The text changed as asked.
 *
 * @param {{text: string, action: string, tone?: string, language?: string, instruction?: string}} input what to change
 */
export const rewriteText = (input) => startRequest('/assistant/rewrite', input)

/**
 * A search in the app's search language for what the user describes (AssistantPrompts.Search);
 * see searchQueryOf for the answer.
 *
 * @param {string} text what the user describes
 * @param {string[]} context earlier questions of a chat with the mailbox, oldest first
 */
export const searchRequest = (text, context = []) => startRequest('/assistant/search-query', {
	text,
	context,
	timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone,
	language: userLanguageName(),
})

/**
 * An answer to a question of the chat with the mailbox, from these hits: a request entry, with
 * skipped (numbers of sources left out) once the task is scheduled.
 *
 * @param {string} question what the user asks
 * @param {Array<{accountId: string, folderId: string, message: object}>} sources the messages, numbered from 1
 * @param {Array<{question: string, answer: string}>} history earlier turns, oldest first
 */
export const answerRequest = (question, sources, history) => startRequest('/assistant/answer', {
	question,
	sources: sources.map((h) => ({ accountId: h.accountId, folderId: h.folderId, messageId: h.message.id })),
	history,
	timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone,
	language: userLanguageName(),
})

/**
 * The search query in the Assistant's answer: its first line with text, without the code
 * fences, backticks, "Query:" label or quotation marks models like to add. '' when none.
 *
 * @param {string} output the task's output
 */
export function searchQueryOf(output) {
	const line = (output ?? '').split('\n').map((l) => l.trim()).find((l) => l && !l.startsWith('```')) ?? ''
	let query = line.replace(/^`+|`+$/g, '').trim().replace(/^query\s*:\s*/i, '').trim()
	if (/^(["']).*\1$/.test(query) || /^“.*”$/.test(query)) {
		query = query.slice(1, -1).trim()
	}
	return query.slice(0, 500)
}

/** Stops waiting for a request or summary; its task is cancelled in Nextcloud too. */
export async function cancelRequest(entry) {
	if (!isWorking(entry)) {
		return
	}
	entry.status = 'cancelled'
	if (entry.taskId) {
		try {
			await apiSend('POST', `/assistant/tasks/${entry.taskId}/cancel`)
		} catch {
			// Finished meanwhile, or gone: either way nothing waits for it any more.
		}
	}
}


/** Requests and summaries whose task has not ended yet. */
const tracked = new Set()

function track(entry) {
	if (isWorking(entry)) {
		tracked.add(entry)
	}
	schedulePoll()
}

/** The push channel's nudge: a task ended. */
export function assistantTaskChanged({ id }) {
	if ([...tracked].some((entry) => entry.taskId === id && isWorking(entry))) {
		refresh(id)
	}
}

function apply(entry, task) {
	entry.taskId = task.id
	entry.status = task.status
	if (task.status === 'successful') {
		entry.output = task.output ?? ''
	} else if (task.status === 'failed') {
		entry.error = task.error || t('sockless_mail', 'The Assistant could not do this.')
	}
}

async function refresh(taskId) {
	try {
		const task = await apiGet(`/assistant/tasks/${taskId}`)
		for (const entry of tracked) {
			if (entry.taskId === taskId && isWorking(entry)) {
				apply(entry, task)
			}
		}
	} catch (e) {
		if (e?.response?.status === 404) {
			for (const entry of tracked) {
				if (entry.taskId === taskId && isWorking(entry)) {
					Object.assign(entry, { status: 'failed', error: t('sockless_mail', 'The Assistant task no longer exists.') })
				}
			}
		}
		// Anything else: asked again on the next round.
	}
}

function schedulePoll() {
	window.clearTimeout(pollTimer)
	for (const entry of tracked) {
		if (!isWorking(entry)) {
			tracked.delete(entry)
		}
	}
	const waiting = [...tracked].filter((entry) => entry.taskId)
	if (!waiting.length) {
		pollTimer = null
		return
	}
	const youngest = Math.max(...waiting.map((s) => s.startedAt))
	const delay = push.connected ? POLL_PUSHED_MS : Date.now() - youngest < FAST_FOR_MS ? POLL_FAST_MS : POLL_SLOW_MS
	pollTimer = window.setTimeout(async () => {
		await Promise.all([...new Set(waiting.map((s) => s.taskId))].map(refresh))
		schedulePoll()
	}, delay)
}
