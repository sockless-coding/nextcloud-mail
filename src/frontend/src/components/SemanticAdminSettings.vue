<template>
	<!-- For admins (Administration → Search index): searching by meaning, off until turned on, with
	     the built-in model (downloaded once, text stays here) or an OpenAI-compatible endpoint. -->
	<div v-if="settings" class="semantic-admin">
		<NcCheckboxRadioSwitch :model-value="settings.enabled"
			:loading="saving"
			type="switch"
			@update:model-value="(enabled) => save({ enabled })">
			{{ t('sockless_mail', 'Offer searching by meaning') }}
		</NcCheckboxRadioSwitch>
		<p class="semantic-admin__hint">
			{{ t('sockless_mail', 'Finds mail about what was searched for even without its words ("travel" finds a flight booking), in indexed mail of accounts whose users turn it on. Each message is turned into numbers (embeddings) once.') }}
		</p>
		<template v-if="settings.enabled">
			<NcCheckboxRadioSwitch type="radio"
				name="sockless-semantic-source"
				value="builtin"
				:model-value="settings.source"
				:disabled="saving"
				@update:model-value="save({ source: 'builtin' })">
				{{ t('sockless_mail', 'Built-in model (text stays on this server)') }}
			</NcCheckboxRadioSwitch>
			<NcCheckboxRadioSwitch type="radio"
				name="sockless-semantic-source"
				value="endpoint"
				:model-value="settings.source"
				:disabled="saving"
				@update:model-value="save({ source: 'endpoint' })">
				{{ t('sockless_mail', 'Embedding endpoint (OpenAI-compatible)') }}
			</NcCheckboxRadioSwitch>

			<p v-if="settings.source === 'builtin' && status" class="semantic-admin__status" :class="{ 'semantic-admin__status--error': status.model === 'failed' }">
				{{ modelText }}
			</p>

			<form v-if="settings.source === 'endpoint'" class="semantic-admin__endpoint" @submit.prevent="saveEndpoint">
				<p class="semantic-admin__hint">
					{{ t('sockless_mail', 'Message text of the users who turn it on is sent to this service, for example OpenAI, or Ollama or LocalAI on your own network.') }}
				</p>
				<NcTextField v-model="draft.endpointUrl"
					:label="t('sockless_mail', 'Address')"
					placeholder="https://api.openai.com/v1"
					:error="!!fieldErrors.endpointUrl"
					:helper-text="fieldErrors.endpointUrl ?? ''" />
				<NcTextField v-model="draft.endpointModel" :label="t('sockless_mail', 'Model')" placeholder="text-embedding-3-small" />
				<NcPasswordField v-model="draft.endpointKey"
					:label="t('sockless_mail', 'API key')"
					:placeholder="settings.hasEndpointKey ? t('sockless_mail', 'Unchanged') : ''"
					:helper-text="settings.hasEndpointKey ? t('sockless_mail', 'Stored encrypted. Leave empty to keep it.') : ''"
					autocomplete="new-password" />
				<NcTextField v-model="draft.queryPrefix"
					:label="t('sockless_mail', 'Prefix for searches (optional)')"
					:helper-text="t('sockless_mail', 'Some models expect one, like “search_query: ”.')" />
				<NcTextField v-model="draft.documentPrefix"
					:label="t('sockless_mail', 'Prefix for messages (optional)')"
					:helper-text="t('sockless_mail', 'Like “search_document: ”. Changing the model or this prefix computes everything again.')" />
				<div class="semantic-admin__actions">
					<NcButton :disabled="testing" @click="test">
						{{ t('sockless_mail', 'Test') }}
					</NcButton>
					<NcButton type="submit" variant="primary" :disabled="saving">
						{{ t('sockless_mail', 'Save endpoint') }}
					</NcButton>
				</div>
				<p v-if="testResult" class="semantic-admin__status" :class="{ 'semantic-admin__status--error': testResult.error }">
					{{ testResult.error ?? t('sockless_mail', 'The endpoint works ({count} dimensions).', { count: testResult.dimensions }) }}
				</p>
			</form>

			<p v-if="status && status.ready" class="semantic-admin__status">
				{{ t('sockless_mail', '{vectors} of {messages} indexed messages have embeddings (those of accounts with searching by meaning on).', { vectors: status.vectors, messages: status.messages }) }}
			</p>
			<p v-if="status?.error && status.model !== 'failed'" class="semantic-admin__status semantic-admin__status--error">
				{{ status.error }}
			</p>
		</template>
	</div>
</template>

<script setup>
import { showError, showSuccess } from '@nextcloud/dialogs/toast'
import { t } from '@nextcloud/l10n'
import NcButton from '@nextcloud/vue/components/NcButton'
import NcCheckboxRadioSwitch from '@nextcloud/vue/components/NcCheckboxRadioSwitch'
import NcPasswordField from '@nextcloud/vue/components/NcPasswordField'
import NcTextField from '@nextcloud/vue/components/NcTextField'
import { computed, onBeforeUnmount, onMounted, reactive, ref } from 'vue'
import { loadSemanticSettings, loadSemanticStatus, saveSemanticSettings, testSemanticEndpoint } from '../store/searchIndex.js'

const settings = ref(null)
const status = ref(null)
const saving = ref(false)
const testing = ref(false)
const testResult = ref(null)
const fieldErrors = reactive({})
const draft = reactive({ endpointUrl: '', endpointModel: '', endpointKey: '', queryPrefix: '', documentPrefix: '' })

const modelText = computed(() => ({
	ready: t('sockless_mail', 'The built-in model is ready.'),
	downloading: t('sockless_mail', 'Downloading the built-in model (about 120 MB) … {percent} %', { percent: Math.round((status.value.progress ?? 0) * 100) }),
	failed: t('sockless_mail', 'The built-in model could not be downloaded: {error}', { error: status.value.error ?? '' }),
	missing: t('sockless_mail', 'The built-in model (about 120 MB) is downloaded when you choose it.'),
})[status.value.model])

function apply(saved) {
	settings.value = saved
	Object.assign(draft, {
		endpointUrl: saved.endpointUrl ?? '',
		endpointModel: saved.endpointModel ?? '',
		endpointKey: '',
		queryPrefix: saved.queryPrefix ?? '',
		documentPrefix: saved.documentPrefix ?? '',
	})
}

async function save(input) {
	saving.value = true
	try {
		apply(await saveSemanticSettings(input))
		refreshStatus()
	} catch (e) {
		showError(t('sockless_mail', 'Could not save: {error}', { error: e.message }))
	} finally {
		saving.value = false
	}
}

function endpointInput() {
	return {
		endpointUrl: draft.endpointUrl,
		endpointModel: draft.endpointModel,
		endpointKey: draft.endpointKey || null,
		queryPrefix: draft.queryPrefix,
		documentPrefix: draft.documentPrefix,
	}
}

async function saveEndpoint() {
	delete fieldErrors.endpointUrl
	saving.value = true
	try {
		apply(await saveSemanticSettings(endpointInput()))
		showSuccess(t('sockless_mail', 'Endpoint saved'))
		refreshStatus()
	} catch (e) {
		fieldErrors.endpointUrl = e.message
	} finally {
		saving.value = false
	}
}

async function test() {
	testing.value = true
	testResult.value = null
	try {
		testResult.value = await testSemanticEndpoint(endpointInput())
	} catch (e) {
		testResult.value = { error: e?.response?.data?.message ?? e.message }
	} finally {
		testing.value = false
	}
}

async function refreshStatus() {
	try {
		status.value = await loadSemanticStatus()
	} catch {
		// Shown again with the next poll.
	}
}

let timer = null
onMounted(async () => {
	try {
		apply(await loadSemanticSettings())
	} catch (e) {
		showError(e.message)
	}
	refreshStatus()
	timer = setInterval(refreshStatus, 3000)
})
onBeforeUnmount(() => clearInterval(timer))
</script>

<style scoped>
.semantic-admin {
	display: flex;
	flex-direction: column;
	gap: 6px;
}

.semantic-admin__hint,
.semantic-admin__status {
	color: var(--color-text-maxcontrast);
}

.semantic-admin__status--error {
	color: var(--color-error-text);
}

.semantic-admin__endpoint {
	display: flex;
	flex-direction: column;
	gap: 8px;
}

.semantic-admin__actions {
	display: flex;
	gap: 8px;
	justify-content: flex-end;
}
</style>
