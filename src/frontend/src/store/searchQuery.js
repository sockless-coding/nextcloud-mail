/**
 * The search language (SearchTerms.cs on the server) as a form: the advanced search reads the
 * search box into fields (parseQuery) and writes them back (buildQuery), so both always say the
 * same. Whatever the form has no field for (OR, a second from:, "-from:…") stays in the words
 * as typed. Also the recent searches of this browser.
 */

export const ROLES = ['inbox', 'sent', 'drafts', 'archive', 'junk', 'trash']

/** Date ranges offered, in days back from today; custom has its own dates. */
export const DATE_PRESETS = { week: 7, month: 30, halfYear: 182, year: 365 }

const TOKEN = /(-?)(?:([A-Za-z]+):)?(?:"([^"]*)"?|([^\s"]*))/g

/** The tokens of a query: { text (as typed), negated, field (lower case or null), value, quoted }. */
export function tokens(query) {
	const result = []
	for (const m of (query ?? '').matchAll(TOKEN)) {
		if (!m[0]) {
			continue
		}
		const quoted = m[3] !== undefined
		const value = quoted ? m[3] : (m[4] ?? '')
		if (m[1] && !m[2] && !value) {
			continue
		}
		result.push({ text: m[0], negated: !!m[1], field: m[2]?.toLowerCase() ?? null, value, quoted })
	}
	return result
}

/** A value as the search language needs it: quoted when it has spaces. */
export function quote(value) {
	const v = value.trim().replace(/"/g, '')
	return /\s/.test(v) ? `"${v}"` : v
}

/** YYYY-MM-DD of a local date. */
export function isoDay(date) {
	const pad = (n) => String(n).padStart(2, '0')
	return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`
}

/** The after: day of a preset, from today. */
export function presetAfter(preset, today = new Date()) {
	const day = new Date(today.getFullYear(), today.getMonth(), today.getDate() - DATE_PRESETS[preset])
	return isoDay(day)
}

export function emptyForm() {
	return { words: '', from: '', to: '', subject: '', without: '', date: 'any', after: '', before: '', read: 'any', flagged: false, attachments: false, in: '', account: '' }
}

/**
 * The form's fields for a query. in is a folder role or ''; account the part after account:.
 *
 * @param {string} query what the search box says
 * @param {Date} today for recognizing the date presets
 */
export function parseQuery(query, today = new Date()) {
	const form = emptyForm()
	const words = []
	const without = []
	const list = tokens(query)
	for (let i = 0; i < list.length; i++) {
		const tok = list[i]
		const next = list[i + 1]
		const prev = list[i - 1]
		// Part of an OR: kept as typed with its neighbours.
		const inOr = (next && next.text === 'OR') || (prev && prev.text === 'OR') || tok.text === 'OR'
		const value = tok.value.trim()
		if (!inOr && !tok.negated && value) {
			const field = tok.field
			if (field === 'from' && !form.from) {
				form.from = value
				continue
			}
			if ((field === 'to' || field === 'cc') && !form.to) {
				form.to = value
				continue
			}
			if (field === 'subject' && !form.subject) {
				form.subject = value
				continue
			}
			if ((field === 'after' || field === 'since') && !form.after) {
				form.after = value.replace(/\//g, '-')
				continue
			}
			if (field === 'before' && !form.before) {
				form.before = value.replace(/\//g, '-')
				continue
			}
			const lower = value.toLowerCase()
			if (field === 'has' && (lower === 'attachment' || lower === 'attachments')) {
				form.attachments = true
				continue
			}
			if (field === 'is' && (lower === 'unread' || lower === 'new')) {
				form.read = 'unread'
				continue
			}
			if (field === 'is' && lower === 'read') {
				form.read = 'read'
				continue
			}
			if (field === 'is' && (lower === 'flagged' || lower === 'starred')) {
				form.flagged = true
				continue
			}
			if (field === 'in' && (ROLES.includes(lower) || lower === 'spam') && !form.in) {
				form.in = lower === 'spam' ? 'junk' : lower
				continue
			}
			if (field === 'account' && !form.account) {
				form.account = value
				continue
			}
		}
		if (!inOr && tok.negated && !tok.field && value) {
			without.push(tok.quoted ? `"${value}"` : value)
			continue
		}
		words.push(tok.text)
	}
	form.words = words.join(' ')
	form.without = without.join(' ')
	if (form.after && !form.before) {
		const preset = Object.keys(DATE_PRESETS).find((p) => presetAfter(p, today) === form.after)
		form.date = preset ?? 'custom'
	} else if (form.after || form.before) {
		form.date = 'custom'
	}
	return form
}

/** The query for the form's fields. */
export function buildQuery(form, today = new Date()) {
	const parts = []
	const add = (op, value) => value?.trim() && parts.push(`${op}${quote(value)}`)
	if (form.words.trim()) {
		parts.push(form.words.trim())
	}
	add('from:', form.from)
	add('to:', form.to)
	add('subject:', form.subject)
	for (const tok of tokens(form.without)) {
		if (tok.value.trim()) {
			parts.push(`-${tok.quoted ? `"${tok.value.trim()}"` : tok.value.trim()}`)
		}
	}
	if (form.attachments) {
		parts.push('has:attachment')
	}
	if (form.read !== 'any') {
		parts.push(`is:${form.read}`)
	}
	if (form.flagged) {
		parts.push('is:flagged')
	}
	if (form.in) {
		parts.push(`in:${form.in}`)
	}
	add('account:', form.account)
	if (form.date === 'custom') {
		add('after:', form.after)
		add('before:', form.before)
	} else if (DATE_PRESETS[form.date]) {
		parts.push(`after:${presetAfter(form.date, today)}`)
	}
	return parts.join(' ')
}

/** Whether a query needs the search across all accounts (in: and account: do). */
export const needsAllAccounts = (query) => /(^|\s)(in|account):\S/i.test(query)

const RECENT_KEY = 'sockless-mail-recent-searches'
export const MAX_RECENT = 10

/** Recent searches, newest first: [{ query, described }] (described: what the Assistant was asked). */
export function recentSearches() {
	try {
		const list = JSON.parse(localStorage.getItem(RECENT_KEY) ?? '[]')
		return Array.isArray(list) ? list.filter((r) => typeof r?.query === 'string').slice(0, MAX_RECENT) : []
	} catch {
		return []
	}
}

function saveRecent(list) {
	localStorage.setItem(RECENT_KEY, JSON.stringify(list.slice(0, MAX_RECENT)))
}

/** Remembers a search (a description for the Assistant when described). */
export function rememberSearch(query, described = false) {
	const q = query.trim()
	if (!q) {
		return
	}
	saveRecent([{ query: q, described }, ...recentSearches().filter((r) => !(r.query === q && r.described === described))])
}

export function forgetSearch(entry) {
	saveRecent(recentSearches().filter((r) => !(r.query === entry.query && r.described === entry.described)))
}

export function forgetAllSearches() {
	localStorage.removeItem(RECENT_KEY)
}
