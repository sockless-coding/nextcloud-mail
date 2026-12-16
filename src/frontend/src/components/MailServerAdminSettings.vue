<template>
	<!-- Mail servers users connect to: local addresses, extra trusted certificate authorities,
	     revocation and BIMI's trusted servers. The env variables of info.xml still win where set. -->
	<div class="mail-servers">
		<NcNoteCard v-if="loadError" type="error" :text="loadError" />
		<template v-else-if="settings">
			<NcCheckboxRadioSwitch :model-value="settings.allowLocalServers"
				:loading="saving === 'allowLocalServers'"
				:disabled="settings.allowLocalServersFromEnvironment"
				type="switch"
				@update:model-value="(value) => save({ allowLocalServers: value }, 'allowLocalServers')">
				{{ t('sockless_mail', 'Allow mail servers on local networks') }}
			</NcCheckboxRadioSwitch>
			<p class="mail-servers__hint">
				{{ settings.allowLocalServersFromEnvironment
					? t('sockless_mail', 'Turned on by SOCKLESS_MAIL_ALLOW_LOCAL_SERVERS in the app’s deploy options.')
					: t('sockless_mail', 'Lets users connect to mail servers on private, loopback or carrier-grade NAT addresses, such as an internal mail server. Off, users cannot use the app to probe the network it runs in. Never applies to what messages link to.') }}
			</p>

			<h3>{{ t('sockless_mail', 'Trusted certificate authorities') }}</h3>
			<p class="mail-servers__hint">
				{{ t('sockless_mail', 'Mail server certificates issued by these are trusted, in addition to the public authorities, e.g. for an internal mail server with your organization’s own CA. The host name must still match. A self-signed server certificate can be added here as well.') }}
			</p>
			<ul v-if="settings.trustedCas.length" class="mail-servers__cas">
				<li v-for="ca in settings.trustedCas" :key="ca.id">
					<div class="mail-servers__ca">
						<strong>{{ ca.subject }}</strong>
						<span class="mail-servers__hint">
							{{ ca.subject === ca.issuer ? t('sockless_mail', 'Self-signed') : t('sockless_mail', 'Issued by {issuer}', { issuer: ca.issuer }) }}
							·
							<span :class="{ 'mail-servers__expired': expired(ca) }">
								{{ expired(ca)
									? t('sockless_mail', 'Expired {date}', { date: dateText(ca.notAfter) })
									: t('sockless_mail', 'Valid until {date}', { date: dateText(ca.notAfter) }) }}
							</span>
						</span>
					</div>
					<NcButton variant="tertiary"
						:aria-label="t('sockless_mail', 'Stop trusting {name}', { name: ca.subject })"
						:disabled="saving === 'certificates'"
						@click="save({ removeCertificates: [ca.id] }, 'certificates')">
						{{ t('sockless_mail', 'Remove') }}
					</NcButton>
				</li>
			</ul>
			<NcTextArea v-model="pem"
				:label="t('sockless_mail', 'Certificate (PEM)')"
				:error="!!fieldErrors.addCertificates"
				:helper-text="fieldErrors.addCertificates ?? t('sockless_mail', 'Paste the authority’s certificate, starting with -----BEGIN CERTIFICATE-----, or choose its file.')"
				resize="vertical"
				rows="4" />
			<div class="mail-servers__actions">
				<input ref="fileInput"
					type="file"
					accept=".pem,.crt,.cer,.der,application/x-x509-ca-cert,application/pkix-cert"
					hidden
					@change="readFile">
				<NcButton @click="fileInput.click()">
					{{ t('sockless_mail', 'Choose file') }}
				</NcButton>
				<NcButton variant="primary" :disabled="!pem.trim() || saving === 'certificates'" @click="addCertificates">
					<template #icon>
						<NcLoadingIcon v-if="saving === 'certificates'" :size="20" />
					</template>
					{{ t('sockless_mail', 'Trust') }}
				</NcButton>
			</div>

			<NcCheckboxRadioSwitch :model-value="settings.strictRevocation"
				:loading="saving === 'strictRevocation'"
				type="switch"
				@update:model-value="(value) => save({ strictRevocation: value }, 'strictRevocation')">
				{{ t('sockless_mail', 'Reject certificates whose revocation cannot be checked') }}
			</NcCheckboxRadioSwitch>
			<p class="mail-servers__hint">
				{{ t('sockless_mail', 'Off, a revoked certificate is still rejected, but one whose revocation list or OCSP responder cannot be reached is accepted, as browsers do. Internal authorities often publish their lists where this server cannot fetch them (e.g. ldap:// addresses).') }}
			</p>

			<h3>{{ t('sockless_mail', 'Trusted Authentication-Results servers') }}</h3>
			<form class="mail-servers__bimi" @submit.prevent="saveBimi">
				<NcTextField v-model="bimi"
					:label="t('sockless_mail', 'Host names, separated by commas')"
					:disabled="settings.bimiAuthServIdsFromEnvironment"
					:error="!!fieldErrors.bimiAuthServIds"
					:helper-text="fieldErrors.bimiAuthServIds ?? (settings.bimiAuthServIdsFromEnvironment
						? t('sockless_mail', 'Set by SOCKLESS_MAIL_BIMI_AUTHSERV_IDS in the app’s deploy options.')
						: t('sockless_mail', 'Whose Authentication-Results headers decide whether a message shows its sender’s logo and passed DMARC, e.g. mx.example.com. Empty: learnt for each account.'))"
					autocomplete="off" />
				<NcButton v-if="!settings.bimiAuthServIdsFromEnvironment"
					type="submit"
					:disabled="saving === 'bimi' || bimi === settings.bimiAuthServIds.join(', ')">
					{{ t('sockless_mail', 'Save') }}
				</NcButton>
			</form>
		</template>
		<div v-else class="mail-servers__center">
			<NcLoadingIcon :size="32" />
		</div>
	</div>
</template>

<script setup>
import { showError } from '@nextcloud/dialogs/toast'
import { t } from '@nextcloud/l10n'
import NcButton from '@nextcloud/vue/components/NcButton'
import NcCheckboxRadioSwitch from '@nextcloud/vue/components/NcCheckboxRadioSwitch'
import NcLoadingIcon from '@nextcloud/vue/components/NcLoadingIcon'
import NcNoteCard from '@nextcloud/vue/components/NcNoteCard'
import NcTextArea from '@nextcloud/vue/components/NcTextArea'
import NcTextField from '@nextcloud/vue/components/NcTextField'
import { onMounted, ref } from 'vue'
import { loadMailServerSettings, saveMailServerSettings } from '../store/oauth.js'

const settings = ref(null)
const loadError = ref('')
/** Which part is being saved: 'allowLocalServers', 'certificates', 'strictRevocation' or 'bimi'. */
const saving = ref(null)
/** field -> message from the server */
const fieldErrors = ref({})
const pem = ref('')
const bimi = ref('')
const fileInput = ref(null)

function apply(loaded) {
	settings.value = loaded
	bimi.value = loaded.bimiAuthServIds.join(', ')
}

async function save(input, part) {
	saving.value = part
	fieldErrors.value = {}
	try {
		apply(await saveMailServerSettings(input))
		return true
	} catch (e) {
		if (Object.keys(e.fieldErrors ?? {}).length) {
			fieldErrors.value = e.fieldErrors
		} else {
			showError(t('sockless_mail', 'Could not save: {error}', { error: e.message }))
		}
		return false
	} finally {
		saving.value = null
	}
}

async function addCertificates() {
	if (await save({ addCertificates: pem.value }, 'certificates')) {
		pem.value = ''
	}
}

function saveBimi() {
	save({ bimiAuthServIds: bimi.value.split(',').map((s) => s.trim()).filter(Boolean) }, 'bimi')
}

/** Reads a PEM file as it is, and a binary (DER) one as PEM. */
async function readFile(event) {
	const file = event.target.files?.[0]
	event.target.value = ''
	if (!file) {
		return
	}
	const bytes = new Uint8Array(await file.arrayBuffer())
	const text = new TextDecoder().decode(bytes)
	if (text.includes('-----BEGIN')) {
		pem.value = text
		return
	}
	let binary = ''
	for (const byte of bytes) {
		binary += String.fromCharCode(byte)
	}
	const base64 = btoa(binary).replace(/(.{64})/g, '$1\n')
	pem.value = `-----BEGIN CERTIFICATE-----\n${base64.trim()}\n-----END CERTIFICATE-----\n`
}

function expired(ca) {
	return new Date(ca.notAfter) < new Date()
}

function dateText(iso) {
	return new Date(iso).toLocaleDateString()
}

onMounted(async () => {
	try {
		apply(await loadMailServerSettings())
	} catch (e) {
		loadError.value = e.message
	}
})
</script>

<style scoped>
.mail-servers {
	display: flex;
	flex-direction: column;
	gap: 8px;
}

.mail-servers h3 {
	margin: 8px 0 0;
	font-size: 1.1em;
}

.mail-servers__hint {
	color: var(--color-text-maxcontrast);
}

.mail-servers__expired {
	color: var(--color-error-text);
}

.mail-servers__cas {
	display: flex;
	flex-direction: column;
	gap: 4px;
}

.mail-servers__cas li {
	display: flex;
	align-items: center;
	justify-content: space-between;
	gap: 8px;
}

.mail-servers__ca {
	display: flex;
	flex-direction: column;
	min-width: 0;
	overflow-wrap: anywhere;
}

.mail-servers__actions {
	display: flex;
	justify-content: flex-end;
	gap: 8px;
}

.mail-servers__bimi {
	display: flex;
	align-items: flex-start;
	gap: 8px;
}

.mail-servers__center {
	display: flex;
	justify-content: center;
	padding: 16px;
}
</style>
