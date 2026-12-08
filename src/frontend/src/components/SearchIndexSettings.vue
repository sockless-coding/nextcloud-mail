<template>
	<!-- One account's search index (Settings → Search): on or off, how far back, which folders are
	     left out, and how far indexing got. Choices left at "default" follow the admin's. -->
	<div class="search-index">
		<div class="search-index__head">
			<AccountBadge :account="account" :size="28" />
			<span class="search-index__name">{{ account.displayName }}</span>
			<NcCheckboxRadioSwitch v-if="state && !state.error && state.available"
				type="switch"
				:model-value="state.settings.enabled"
				:loading="saving"
				:aria-label="t('sockless_mail', 'Index the mail of {name}', { name: account.displayName })"
				@update:model-value="(enabled) => save({ enabled })">
				{{ t('sockless_mail', 'Index') }}
			</NcCheckboxRadioSwitch>
		</div>
		<p v-if="!state" class="search-index__status">
			{{ t('sockless_mail', 'Loading …') }}
		</p>
		<p v-else-if="state.error" class="search-index__status search-index__status--error">
			{{ state.error }}
		</p>
		<p v-else-if="!state.available" class="search-index__status">
			{{ t('sockless_mail', 'The administrator turned the search index off.') }}
		</p>
		<template v-else-if="state.settings.enabled">
			<p class="search-index__status">
				{{ statusText }}
			</p>
			<label class="search-index__field">
				<span>{{ t('sockless_mail', 'How far back') }}</span>
				<select :value="state.settings.months ?? ''" :disabled="saving" @change="setMonths($event.target.value)">
					<option value="">
						{{ t('sockless_mail', 'Default ({range})', { range: monthsText(state.defaultMonths) }) }}
					</option>
					<option v-for="months in monthChoices" :key="months" :value="months">
						{{ monthsText(months) }}
					</option>
				</select>
			</label>
			<fieldset class="search-index__uses">
				<legend>{{ t('sockless_mail', 'Leave out') }}</legend>
				<NcCheckboxRadioSwitch v-for="use in INDEX_USES"
					:key="use"
					:model-value="excludedUses.includes(use)"
					:disabled="saving"
					@update:model-value="(on) => setUse(use, on)">
					{{ useName(use) }}
				</NcCheckboxRadioSwitch>
				<NcButton v-if="state.settings.excludedUses !== null"
					variant="tertiary"
					:disabled="saving"
					@click="save({ excludedUses: null })">
					{{ t('sockless_mail', 'Back to the default') }}
				</NcButton>
			</fieldset>
			<div v-if="state.semanticAvailable" class="search-index__semantic">
				<NcCheckboxRadioSwitch type="switch"
					:model-value="state.settings.semantic === true"
					:disabled="saving"
					@update:model-value="(semantic) => save({ semantic })">
					{{ t('sockless_mail', 'Search by meaning') }}
				</NcCheckboxRadioSwitch>
				<p class="search-index__status">
					{{ semanticText }}
				</p>
			</div>
			<details class="search-index__folders" @toggle="($event.target.open) && loadFolders(account.id, true)">
				<summary>{{ n('sockless_mail', '{count} other folder left out', '{count} other folders left out', state.settings.excludedFolders.length, { count: state.settings.excludedFolders.length }) }}</summary>
				<ul>
					<li v-for="folder in otherFolders" :key="folder.id">
						<NcCheckboxRadioSwitch :model-value="state.settings.excludedFolders.includes(folder.fullName)"
							:disabled="saving"
							@update:model-value="(on) => setFolder(folder.fullName, on)">
							{{ folder.fullName }}
						</NcCheckboxRadioSwitch>
					</li>
				</ul>
			</details>
		</template>
		<p v-else class="search-index__status">
			{{ t('sockless_mail', 'Not indexed: the search across all accounts finds subjects, senders and recipients of loaded mail only.') }}
		</p>
	</div>
</template>

<script setup>
import { showError } from '@nextcloud/dialogs/toast'
import { n, t } from '@nextcloud/l10n'
import NcButton from '@nextcloud/vue/components/NcButton'
import NcCheckboxRadioSwitch from '@nextcloud/vue/components/NcCheckboxRadioSwitch'
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { loadFolders, mailboxState } from '../store/mailbox.js'
import { INDEX_USES, indexStates, loadIndexState, MONTH_CHOICES, monthsText, saveIndexSettings, useName } from '../store/searchIndex.js'
import AccountBadge from './AccountBadge.vue'

const props = defineProps({
	account: { type: Object, required: true },
})

const saving = ref(false)
const state = computed(() => indexStates[props.account.id])

/** The admin's range is the longest there is: longer choices are not offered. */
const monthChoices = computed(() => MONTH_CHOICES.filter((m) => state.value.defaultMonths === 0 || (m !== 0 && m <= state.value.defaultMonths)))

const excludedUses = computed(() => state.value.settings.excludedUses ?? state.value.defaultExcludedUses)

/** Folders without a special use, which can be left out one by one. */
const otherFolders = computed(() => (mailboxState.folders[props.account.id]?.list ?? [])
	.filter((f) => f.selectable !== false && !f.specialUse))

const statusText = computed(() => {
	const s = state.value
	const count = n('sockless_mail', '{count} message indexed', '{count} messages indexed', s.messages, { count: s.messages })
	if (s.error === 'credential' || s.error === 'connection') {
		return t('sockless_mail', '{count}. The last attempt could not reach the mail server.', { count })
	}
	if (s.lastRun === null) {
		return t('sockless_mail', '{count}. Indexing starts within a few minutes.', { count })
	}
	return s.pending > 0
		? n('sockless_mail', '{count}, {pending} more to go.', '{count}, {pending} more to go.', s.pending, { count, pending: s.pending })
		: t('sockless_mail', '{count}, up to date.', { count })
})

const semanticText = computed(() => {
	const s = state.value
	const where = s.semanticSource === 'endpoint'
		? t('sockless_mail', 'The text of this account’s indexed mail is sent to {host} to compute this.', { host: s.semanticHost ?? '' })
		: t('sockless_mail', 'Computed on this server; the text does not leave it.')
	if (!s.settings.semantic) {
		return t('sockless_mail', 'Also finds mail about what you search for without its words. {where}', { where })
	}
	return t('sockless_mail', '{count} of {total} messages ready. {where}', { count: s.embedded, total: s.messages, where })
})

async function save(change) {
	saving.value = true
	try {
		await saveIndexSettings(props.account.id, { ...state.value.settings, ...change })
	} catch (e) {
		showError(t('sockless_mail', 'Could not save the change: {error}', { error: e.message }))
	} finally {
		saving.value = false
	}
}

function setMonths(value) {
	save({ months: value === '' ? null : Number(value) })
}

function setUse(use, on) {
	const uses = new Set(excludedUses.value)
	if (on) {
		uses.add(use)
	} else {
		uses.delete(use)
	}
	save({ excludedUses: INDEX_USES.filter((u) => uses.has(u)) })
}

function setFolder(fullName, on) {
	const folders = new Set(state.value.settings.excludedFolders)
	if (on) {
		folders.add(fullName)
	} else {
		folders.delete(fullName)
	}
	save({ excludedFolders: [...folders] })
}

/** While indexing or embedding is under way, the counts are asked for again every few seconds. */
const busy = computed(() => {
	const s = state.value
	return !!s && !s.error && s.settings.enabled && (s.pending !== 0 || (s.settings.semantic && s.embedded < s.messages))
})

let timer = null
onMounted(() => {
	loadIndexState(props.account.id)
	timer = setInterval(() => busy.value && !saving.value && loadIndexState(props.account.id), 5000)
})
onBeforeUnmount(() => clearInterval(timer))
</script>

<style scoped>
.search-index {
	padding: 8px 0 12px;
	border-bottom: 1px solid var(--color-border);
}

.search-index__head {
	display: flex;
	align-items: center;
	gap: 8px;
}

.search-index__name {
	flex: 1;
	font-weight: bold;
}

.search-index__status {
	margin: 4px 0 8px 36px;
	color: var(--color-text-maxcontrast);
}

.search-index__status--error {
	color: var(--color-error-text);
}

.search-index__field,
.search-index__uses,
.search-index__folders {
	display: block;
	margin: 4px 0 8px 36px;
}

.search-index__field span {
	display: block;
}

.search-index__uses {
	display: flex;
	flex-wrap: wrap;
	align-items: center;
	gap: 0 12px;
}

.search-index__uses legend {
	width: 100%;
}

.search-index__semantic {
	margin: 4px 0 8px 36px;
}

.search-index__semantic .search-index__status {
	margin-left: 0;
}

.search-index__folders ul {
	max-height: 240px;
	overflow: auto;
}
</style>
