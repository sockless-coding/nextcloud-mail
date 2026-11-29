import { apiGet, apiSend } from '../api.js'
import { accountsState } from './accounts.js'

/**
 * Importing accounts from Nextcloud Mail, through the companion app (see MailImport.cs).
 */

function errorOf(e) {
	const data = e?.response?.data
	const field = data?.errors ? Object.values(data.errors)[0]?.[0] : null
	return new Error(data?.message ?? field ?? (e?.response ? `HTTP ${e.response.status}` : String(e?.message ?? e)))
}

/**
 * @return {Promise<{availability: 'available'|'companion_missing'|'mail_missing', accounts: object[]}>}
 */
export async function loadMailImport() {
	try {
		return await apiGet('/import/nextcloud-mail')
	} catch (e) {
		throw errorOf(e)
	}
}

/**
 * Imports the accounts; the ones that were imported join the account list.
 *
 * @param {number[]} ids Nextcloud Mail account ids
 * @return {Promise<object[]|{availability: string}>} a result per id: { id, account } or { id, error, message, test }
 */
export async function importMailAccounts(ids) {
	let results
	try {
		results = await apiSend('POST', '/import/nextcloud-mail', { ids })
	} catch (e) {
		throw errorOf(e)
	}
	if (Array.isArray(results)) {
		for (const result of results) {
			if (result.account) {
				accountsState.accounts.push(result.account)
			}
		}
	}
	return results
}
