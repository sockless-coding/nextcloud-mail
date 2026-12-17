import axios from '@nextcloud/axios'
import { loadState } from '@nextcloud/initial-state'
import { getLanguage } from '@nextcloud/l10n'
import { generateUrl, getRootUrl } from '@nextcloud/router'

export const EX_APP_ID = 'sockless_mail'

// Provided by the ExApp when it is enabled (UiRegistration.cs). AppAPI serves top-menu
// initial state under its own app id, and stores the value JSON-encoded, so it arrives
// as a JSON string (observed on AppAPI 35) rather than as an object. The companion app at
// /apps/socklessmail/ passes the same value on under its own id.
const rawConfig = loadState('socklessmail', 'sockless_mail_config', null) ?? loadState('app_api', 'sockless_mail_config', '{}')
const config = typeof rawConfig === 'string' ? JSON.parse(rawConfig) : rawConfig

/**
 * HaRP serves ExApps directly under <webroot>/exapps/<appid>; the PHP proxy route
 * works for every daemon type and is the fallback.
 */
export const apiMode = config.apiMode === 'harp' ? 'harp' : 'proxy'
export const apiBase = apiMode === 'harp'
	? `${getRootUrl()}/exapps/${EX_APP_ID}/api`
	: generateUrl(`/apps/app_api/proxy/${EX_APP_ID}/api`)

// The ExApp rejects state-changing requests without X-Sockless-Request (CSRF guard,
// ApiRequestGuard.cs); X-Sockless-Language picks the language of its messages (ServerText.cs).
const headers = { 'X-Sockless-Request': '1', 'X-Sockless-Language': getLanguage() }

/**
 * @param {string} path API path, e.g. "/me"
 */
export async function apiGet(path) {
	const { data } = await axios.get(apiBase + path, { headers })
	return data
}

/**
 * @param {string} method HTTP method; PATCH is not available through the PHP proxy
 * @param {string} path API path
 * @param {object} [body] JSON body
 */
export async function apiSend(method, path, body) {
	const { data } = await axios.request({ method, url: apiBase + path, data: body, headers })
	return data
}

/**
 * Sends a request that outlives the page (keepalive), for work left when the tab closes. Nothing
 * comes back. The request token is the one Nextcloud puts on the head element (as axios uses).
 *
 * @param {string} method HTTP method
 * @param {string} path API path
 * @param {object} body JSON body
 */
export function apiSendOnExit(method, path, body) {
	fetch(apiBase + path, {
		method,
		keepalive: true,
		credentials: 'same-origin',
		headers: { ...headers, 'Content-Type': 'application/json', requesttoken: document.head?.dataset.requesttoken ?? '' },
		body: JSON.stringify(body),
	}).catch(() => {})
}

/**
 * @param {string} url full URL of an API resource, e.g. from partUrl()
 * @return {Promise<Blob>} its content
 */
export async function apiGetBlob(url) {
	const { data } = await axios.get(url, { headers, responseType: 'blob' })
	return data
}

/**
 * Uploads one file as multipart form data.
 *
 * @param {string} path API path
 * @param {File} file the file
 * @param {(fraction: number) => void} [onProgress] upload progress 0..1
 */
export async function apiUpload(path, file, onProgress) {
	const form = new FormData()
	form.append('file', file, file.name)
	const { data } = await axios.post(apiBase + path, form, {
		headers,
		onUploadProgress: (e) => onProgress?.(e.total ? e.loaded / e.total : 0),
	})
	return data
}
