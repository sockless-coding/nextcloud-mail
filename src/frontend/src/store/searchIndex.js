import { t } from '@nextcloud/l10n'
import { reactive } from 'vue'
import { apiGet, apiSend } from '../api.js'
import { USE_NAMES } from '../folderUses.js'

/**
 * The search index of message text (phase 29b, Search/*.cs on the server): per account, its own
 * choices (indexed or not, how far back, which folders are left out), what applies with the
 * admin's defaults, and how far indexing got.
 */

/** The folder uses that can be left out, in the order they are offered. */
export const INDEX_USES = ['inbox', 'sent', 'drafts', 'archive', 'junk', 'trash']

export const useName = (use) => USE_NAMES[use] ?? use

/** How far back, for the choices: 0 is "all mail". */
export const MONTH_CHOICES = [3, 6, 12, 24, 36, 60, 120, 0]

export function monthsText(months) {
	if (months === 0) {
		return t('sockless_mail', 'All mail')
	}
	return months % 12 === 0
		? n('years', months / 12)
		: n('months', months)
}

function n(unit, count) {
	return unit === 'years'
		? (count === 1 ? t('sockless_mail', 'The last year') : t('sockless_mail', 'The last {count} years', { count }))
		: t('sockless_mail', 'The last {count} months', { count })
}

/** By account id: the server's AccountIndexDto, or { error } when it could not be read. */
export const indexStates = reactive({})

function toError(e) {
	const data = e?.response?.data
	const field = data?.errors ? Object.values(data.errors)[0]?.[0] : null
	return new Error(field ?? data?.message ?? String(e?.message ?? e))
}

export async function loadIndexState(accountId) {
	try {
		indexStates[accountId] = await apiGet(`/accounts/${accountId}/search-index`)
	} catch (e) {
		indexStates[accountId] = { error: toError(e).message }
	}
	return indexStates[accountId]
}

/**
 * @param {string} accountId the account
 * @param {{enabled: boolean, months: number|null, excludedUses: string[]|null, excludedFolders: string[]}} settings its choices
 */
export async function saveIndexSettings(accountId, settings) {
	try {
		indexStates[accountId] = await apiSend('PUT', `/accounts/${accountId}/search-index`, settings)
	} catch (e) {
		throw toError(e)
	}
	return indexStates[accountId]
}

/** For admins: { messages, folders, bytes } of the whole index. */
export const loadIndexTotals = () => apiGet('/admin/search-index')

/** For admins: searching by meaning ({ enabled, source, endpointUrl, endpointModel, hasEndpointKey, queryPrefix, documentPrefix }). */
export async function loadSemanticSettings() {
	try {
		return await apiGet('/admin/semantic')
	} catch (e) {
		throw toError(e)
	}
}

/** @param {object} input the settings to change; endpointKey: null keeps it, '' removes it */
export async function saveSemanticSettings(input) {
	try {
		return await apiSend('PUT', '/admin/semantic', input)
	} catch (e) {
		throw toError(e)
	}
}

/** For admins: { model ('missing' | 'downloading' | 'ready' | 'failed'), progress, error, ready, vectors, messages }. */
export const loadSemanticStatus = () => apiGet('/admin/semantic/status')

/** Embeds a word with the endpoint as entered; resolves to { dimensions }. */
export async function testSemanticEndpoint(input) {
	try {
		return await apiSend('POST', '/admin/semantic/test', input)
	} catch (e) {
		throw toError(e)
	}
}
