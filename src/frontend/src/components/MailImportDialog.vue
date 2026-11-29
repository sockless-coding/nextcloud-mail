<template>
	<!-- Closing goes through NcDialog's buttons (see AccountDialog.vue for why). -->
	<NcDialog :name="t('sockless_mail', 'Import from Nextcloud Mail')"
		size="normal"
		:buttons="buttons"
		:open="true"
		@update:open="(open) => !open && close()">
		<div class="mail-import">
			<div v-if="loading" class="mail-import__loading">
				<NcLoadingIcon :size="32" />
			</div>
			<NcNoteCard v-else-if="loadError" type="error" :text="loadError" />
			<NcNoteCard v-else-if="availability === 'companion_missing'" type="info">
				<p>{{ t('sockless_mail', 'Importing from Nextcloud Mail needs the Sockless Mail companion app (socklessmail). Nextcloud Mail keeps its passwords encrypted with Nextcloud\'s secret, and only an app inside Nextcloud can read them.') }}</p>
				<p>{{ t('sockless_mail', 'The companion also gives Sockless Mail a short web address and lets the browser install it as an app with an unread count.') }}</p>
				<p v-if="oauthState.isAdmin">
					<a :href="appsUrl" target="_blank" rel="noopener">{{ t('sockless_mail', 'Install it from the Apps page') }}</a>
				</p>
				<p v-else>
					{{ t('sockless_mail', 'Ask your administrator to install it.') }}
				</p>
			</NcNoteCard>
			<NcEmptyContent v-else-if="availability === 'mail_missing'"
				:name="t('sockless_mail', 'Nextcloud Mail is not installed')"
				:description="t('sockless_mail', 'There are no accounts to import.')" />
			<NcEmptyContent v-else-if="candidates.length === 0"
				:name="t('sockless_mail', 'No accounts in Nextcloud Mail')"
				:description="t('sockless_mail', 'You have not added any accounts there.')" />
			<template v-else>
				<p class="mail-import__hint">
					{{ t('sockless_mail', 'Accounts are imported with the passwords stored in Nextcloud Mail, once both logins connect. Nextcloud Mail is not changed.') }}
				</p>
				<ul class="mail-import__list">
					<li v-for="candidate in candidates" :key="candidate.id" class="mail-import__item">
						<div class="mail-import__row">
							<NcCheckboxRadioSwitch v-if="candidate.status === 'ready' && !results[candidate.id]?.account"
								:model-value="selected.includes(candidate.id)"
								:disabled="importing"
								@update:model-value="(on) => toggle(candidate.id, on)">
								<span class="mail-import__address">{{ candidate.emailAddress }}</span>
							</NcCheckboxRadioSwitch>
							<span v-else class="mail-import__address mail-import__address--static">{{ candidate.emailAddress }}</span>
							<span class="mail-import__status">{{ statusText(candidate) }}</span>
							<NcButton v-if="canSignIn(candidate)"
								:disabled="!!signingIn || importing"
								@click="signInFor(candidate)">
								<template #icon>
									<NcLoadingIcon v-if="signingIn === candidate.id" :size="20" />
									<NcIconSvgWrapper v-else :path="mdiLogin" />
								</template>
								{{ t('sockless_mail', 'Sign in with {provider}', { provider: providerName(candidate) }) }}
							</NcButton>
						</div>
						<div class="mail-import__details">
							<span v-if="candidate.imap">{{ candidate.username }} · {{ candidate.imap.host }}</span>
							<span v-if="candidate.status === 'ready' && candidate.smtpUsername && candidate.smtpUsername !== candidate.username">
								{{ t('sockless_mail', 'Outgoing mail logs in as {username}', { username: candidate.smtpUsername }) }}
							</span>
							<span v-if="candidate.reason && candidate.status !== 'signIn'">{{ candidate.reason }}</span>
							<span v-if="candidate.status === 'signIn' && !results[candidate.id]?.account">
								{{ provider(candidate)
									? t('sockless_mail', 'Its sign-in belongs to Nextcloud Mail: sign in again to add it here.')
									: oauthState.isAdmin
										? t('sockless_mail', 'Signing in with this provider is not set up here yet; you can set it up under Administration.')
										: t('sockless_mail', 'Signing in with this provider is not set up here; ask your administrator.') }}
							</span>
							<span v-if="candidate.provisioned && candidate.status === 'ready'">
								{{ t('sockless_mail', 'Set up by your administrator. If it logs in with your Nextcloud password, change the password here too when you change that one.') }}
							</span>
						</div>
						<template v-if="results[candidate.id] && !results[candidate.id].account">
							<ConnectionResult v-if="results[candidate.id].test" :result="results[candidate.id].test" />
							<NcNoteCard v-else type="error" :text="results[candidate.id].message" />
						</template>
					</li>
				</ul>
			</template>
			<NcNoteCard v-if="generalError" type="error" :text="generalError" />
		</div>
	</NcDialog>
</template>

<script setup>
import { mdiLogin } from '@mdi/js'
import { n, t } from '@nextcloud/l10n'
import { generateUrl } from '@nextcloud/router'
import NcButton from '@nextcloud/vue/components/NcButton'
import NcCheckboxRadioSwitch from '@nextcloud/vue/components/NcCheckboxRadioSwitch'
import NcDialog from '@nextcloud/vue/components/NcDialog'
import NcEmptyContent from '@nextcloud/vue/components/NcEmptyContent'
import NcIconSvgWrapper from '@nextcloud/vue/components/NcIconSvgWrapper'
import NcLoadingIcon from '@nextcloud/vue/components/NcLoadingIcon'
import NcNoteCard from '@nextcloud/vue/components/NcNoteCard'
import { computed, onBeforeUnmount, onMounted, reactive, ref } from 'vue'
import { importMailAccounts, loadMailImport } from '../store/mailImport.js'
import { createOAuthAccount, oauthState, signIn } from '../store/oauth.js'
import ConnectionResult from './ConnectionResult.vue'

const emit = defineEmits(['close', 'imported'])

const appsUrl = generateUrl('/settings/apps')

const loading = ref(true)
const loadError = ref('')
const generalError = ref('')
const availability = ref('')
const candidates = ref([])
const selected = ref([])
const importing = ref(false)
/** Per Nextcloud Mail account id: the import's result ({ account } or { error, message, test }). */
const results = reactive({})
/** The accounts added in this dialog, for the parent to open the first one. */
const added = []

const signingIn = ref(null)
const cancelSignIn = new AbortController()
onBeforeUnmount(() => cancelSignIn.abort())

onMounted(async () => {
	try {
		const list = await loadMailImport()
		availability.value = list.availability
		candidates.value = list.accounts
		selected.value = list.accounts.filter((c) => c.status === 'ready').map((c) => c.id)
	} catch (e) {
		loadError.value = e.message
	} finally {
		loading.value = false
	}
})

const importable = computed(() => selected.value.filter((id) => !results[id]?.account))

// NcDialog awaits each callback (showing a spinner); returning false keeps the dialog open.
const buttons = computed(() => {
	const close = { label: added.length || Object.keys(results).length ? t('sockless_mail', 'Close') : t('sockless_mail', 'Cancel') }
	if (availability.value !== 'available' || importable.value.length === 0) {
		return [close]
	}
	return [close, {
		label: n('sockless_mail', 'Import {count} account', 'Import {count} accounts', importable.value.length, { count: importable.value.length }),
		variant: 'primary',
		disabled: importing.value || !!signingIn.value,
		callback: async () => { await runImport(); return false },
	}]
})

function toggle(id, on) {
	selected.value = on ? [...selected.value, id] : selected.value.filter((s) => s !== id)
}

async function runImport() {
	generalError.value = ''
	importing.value = true
	try {
		const response = await importMailAccounts(importable.value)
		if (!Array.isArray(response)) {
			// The companion went away since the list was loaded.
			availability.value = response.availability
			return
		}
		for (const result of response) {
			results[result.id] = result
			if (result.account) {
				added.push(result.account)
			}
		}
	} catch (e) {
		generalError.value = e.message
	} finally {
		importing.value = false
	}
}

function statusText(candidate) {
	if (results[candidate.id]?.account) {
		return t('sockless_mail', 'Imported')
	}
	switch (candidate.status) {
	case 'exists':
		return t('sockless_mail', 'Already added')
	case 'signIn':
		return candidate.reason
	case 'unsupported':
		return t('sockless_mail', 'Cannot be imported')
	default:
		return ''
	}
}

function provider(candidate) {
	return oauthState.providers.find((p) => p.id === candidate.signInProvider)
}

function providerName(candidate) {
	return provider(candidate)?.name ?? candidate.signInProvider
}

function canSignIn(candidate) {
	return candidate.status === 'signIn' && !results[candidate.id]?.account && !!provider(candidate)
}

/** Mail's OAuth tokens belong to Mail's sign-in, so the account is added by signing in again here. */
async function signInFor(candidate) {
	generalError.value = ''
	signingIn.value = candidate.id
	try {
		const { flowId } = await signIn({ provider: candidate.signInProvider }, cancelSignIn.signal)
		const account = await createOAuthAccount(flowId, { senderName: candidate.senderName })
		results[candidate.id] = { id: candidate.id, account }
		added.push(account)
	} catch (e) {
		if (!cancelSignIn.signal.aborted) {
			generalError.value = e.message
		}
	} finally {
		signingIn.value = null
	}
}

function close() {
	if (added.length) {
		emit('imported', added[0])
	}
	emit('close')
}
</script>

<style scoped>
.mail-import {
	display: flex;
	flex-direction: column;
	gap: 8px;
	padding-bottom: 8px;
}

.mail-import__loading {
	display: flex;
	justify-content: center;
	padding: 24px;
}

.mail-import__hint,
.mail-import__details {
	color: var(--color-text-maxcontrast);
}

.mail-import__list {
	display: flex;
	flex-direction: column;
	gap: 12px;
}

.mail-import__row {
	display: flex;
	flex-wrap: wrap;
	align-items: center;
	gap: 8px;
}

.mail-import__address {
	font-weight: bold;
	overflow-wrap: anywhere;
}

.mail-import__address--static {
	/* Lines up with the addresses next to a checkbox. */
	padding-inline-start: 40px;
}

.mail-import__status {
	margin-inline-start: auto;
	color: var(--color-text-maxcontrast);
}

.mail-import__details {
	display: flex;
	flex-direction: column;
	padding-inline-start: 40px;
	font-size: 0.9em;
}

.mail-import p + p {
	margin-top: 8px;
}
</style>
