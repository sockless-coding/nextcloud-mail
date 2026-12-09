import { t } from '@nextcloud/l10n'
import { reactive, watch } from 'vue'
import { apiGet } from '../api.js'
import { answerRequest, cancelRequest, isWorking, MAX_ANSWER_SOURCES, searchQueryOf, searchRequest } from './assistant.js'
import { tokens } from './searchQuery.js'

/**
 * The chat with the mailbox (the Ask tab of the advanced search). Each question finds its own
 * messages: the Assistant turns it into a search (with the earlier questions, for follow-ups
 * like "and when was it paid?"), the search across all accounts runs it by words and meaning,
 * and the Assistant answers from the best hits, citing them as [1], [2], … A follow-up that
 * finds nothing new still has the previous answer's messages. The chat lasts until it is
 * cleared or the page is reloaded; nothing of it is saved.
 *
 * A turn: { id, question, status ('searching' | 'answering' | 'done' | 'empty' | 'failed'),
 * query, sources (hits, numbered from 1), search (the Assistant's search request), entry (its
 * answer), error }.
 */
export const chatState = reactive({ turns: [] })

/** Hits the search returns for a question; the answer reads the first MAX_ANSWER_SOURCES. */
const SEARCH_LIMIT = 20

let nextId = 1

const key = (h) => `${h.accountId}/${h.folderId}/${h.message.id}`

function errorOf(e) {
	const data = e?.response?.data
	const field = data?.errors ? Object.values(data.errors)[0]?.[0] : null
	return data?.message ?? field ?? String(e?.message ?? e)
}

/** Waits until the request entry has finished. */
function finished(entry) {
	return new Promise((resolve) => {
		const stop = watch(() => entry.status, () => {
			if (!isWorking(entry)) {
				queueMicrotask(() => stop())
				resolve(entry)
			}
		}, { immediate: true })
	})
}

async function search(query, about) {
	const params = new URLSearchParams({ q: query, limit: String(SEARCH_LIMIT), sort: 'relevance', about })
	return (await apiGet(`/search?${params}`)).hits
}

/**
 * The query with its free words as alternatives ("lease end" → "lease OR end"), the rest kept;
 * null when that changes nothing.
 *
 * @param {string} query the Assistant's search
 */
export function looseQuery(query) {
	const list = tokens(query)
	const free = list.filter((tok) => !tok.field && !tok.negated && tok.text !== 'OR' && tok.value.trim())
	if (free.length < 2) {
		return null
	}
	const rest = list.filter((tok) => !free.includes(tok) && tok.text !== 'OR')
	return [free.map((tok) => tok.text).join(' OR '), ...rest.map((tok) => tok.text)].join(' ')
}

export const chatWorking = () => chatState.turns.some((turn) => turn.status === 'searching' || turn.status === 'answering')

/** @param {string} text what the user asks */
export async function askMailbox(text) {
	const question = text.trim()
	if (!question || chatWorking()) {
		return
	}
	const earlier = chatState.turns.filter((turn) => turn.status === 'done')
	const turn = reactive({ id: nextId++, question, status: 'searching', query: '', sources: [], search: null, entry: null, error: null })
	chatState.turns.push(turn)
	const gone = () => !chatState.turns.includes(turn)
	try {
		turn.search = searchRequest(question, earlier.map((e) => e.question))
		await finished(turn.search)
		if (gone()) {
			return
		}
		turn.query = turn.search.status === 'successful' ? searchQueryOf(turn.search.output) : ''
		if (!turn.query) {
			throw new Error(turn.search.error ?? (turn.search.status === 'cancelled' ? t('sockless_mail', 'Cancelled.') : t('sockless_mail', 'The Assistant gave no search.')))
		}
		let hits = await search(turn.query, question)
		// Every word must match; when that is too strict, any of them will do (best matches first).
		const loose = looseQuery(turn.query)
		if (!hits.length && loose && !gone()) {
			hits = await search(loose, question)
		}
		if (gone()) {
			return
		}
		// A follow-up that finds nothing new can still be about the last answer's messages.
		const previous = earlier.at(-1)?.sources ?? []
		const seen = new Set()
		turn.sources = [...hits, ...previous].filter((h) => !seen.has(key(h)) && seen.add(key(h))).slice(0, MAX_ANSWER_SOURCES)
		if (!turn.sources.length) {
			turn.status = 'empty'
			return
		}
		turn.status = 'answering'
		turn.entry = answerRequest(question, turn.sources, earlier.map((e) => ({ question: e.question, answer: e.entry?.output ?? '' })))
		await finished(turn.entry)
		if (gone()) {
			return
		}
		if (turn.entry.status !== 'successful') {
			throw new Error(turn.entry.error ?? t('sockless_mail', 'The Assistant could not answer.'))
		}
		turn.status = 'done'
	} catch (e) {
		if (!gone()) {
			Object.assign(turn, { status: 'failed', error: e instanceof Error && !e.response ? e.message : errorOf(e) })
		}
	}
}

/** Asks the failed or unanswered question again, in its place at the end. */
export function retryTurn(turn) {
	removeTurn(turn)
	askMailbox(turn.question)
}

function stop(turn) {
	for (const entry of [turn.search, turn.entry]) {
		if (entry && isWorking(entry)) {
			cancelRequest(entry)
		}
	}
}

export function removeTurn(turn) {
	stop(turn)
	chatState.turns = chatState.turns.filter((t) => t !== turn)
}

/** Starts over: running requests are cancelled. */
export function clearChat() {
	chatState.turns.forEach(stop)
	chatState.turns = []
}
