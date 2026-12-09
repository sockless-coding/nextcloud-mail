<template>
	<!-- The search box as a form (store/searchQuery.js): it starts from what the box says and
	     writes the search back into it, so typed searches and the form never disagree. -->
	<form class="advanced-search" @submit.prevent="submit">
		<div class="advanced-search__grid">
			<label :for="id('from')">{{ t('sockless_mail', 'From') }}</label>
			<input :id="id('from')"
				v-model="form.from"
				type="text"
				autocomplete="off"
				:list="id('from-list')"
				:placeholder="t('sockless_mail', 'Name or address')"
				@input="suggest('from', form.from)">
			<datalist :id="id('from-list')">
				<option v-for="option in suggestions.from" :key="option.value" :value="option.value">
					{{ option.label }}
				</option>
			</datalist>

			<label :for="id('to')">{{ t('sockless_mail', 'To') }}</label>
			<input :id="id('to')"
				v-model="form.to"
				type="text"
				autocomplete="off"
				:list="id('to-list')"
				:placeholder="t('sockless_mail', 'Name or address, also Cc')"
				@input="suggest('to', form.to)">
			<datalist :id="id('to-list')">
				<option v-for="option in suggestions.to" :key="option.value" :value="option.value">
					{{ option.label }}
				</option>
			</datalist>

			<label :for="id('subject')">{{ t('sockless_mail', 'Subject') }}</label>
			<input :id="id('subject')" v-model="form.subject" type="text">

			<label :for="id('words')">{{ t('sockless_mail', 'Has the words') }}</label>
			<input :id="id('words')"
				v-model="form.words"
				type="text"
				:placeholder="t('sockless_mail', 'Anywhere in the message; “exact phrase”, a OR b')">

			<label :for="id('without')">{{ t('sockless_mail', 'Doesn\'t have') }}</label>
			<input :id="id('without')" v-model="form.without" type="text">

			<label :for="id('date')">{{ t('sockless_mail', 'Date') }}</label>
			<div class="advanced-search__row">
				<select :id="id('date')" v-model="form.date">
					<option v-for="option in DATES" :key="option.value" :value="option.value">
						{{ option.label }}
					</option>
				</select>
				<template v-if="form.date === 'custom'">
					<input v-model="form.after"
						type="date"
						:aria-label="t('sockless_mail', 'From this day')"
						:max="form.before || undefined">
					<span aria-hidden="true">–</span>
					<input v-model="form.before"
						type="date"
						:aria-label="t('sockless_mail', 'Before this day')"
						:min="form.after || undefined">
				</template>
			</div>

			<label :for="id('where')">{{ t('sockless_mail', 'Search in') }}</label>
			<div class="advanced-search__row">
				<select :id="id('where')" v-model="where" :disabled="!!tag">
					<option v-if="folderName" value="folder">
						{{ t('sockless_mail', 'This folder ({folder})', { folder: folderName }) }}
					</option>
					<option value="all">
						{{ t('sockless_mail', 'All folders') }}
					</option>
					<option v-for="role in ROLE_OPTIONS" :key="role.value" :value="role.value">
						{{ role.label }}
					</option>
				</select>
				<select v-if="accountsState.accounts.length > 1"
					v-model="form.account"
					:aria-label="t('sockless_mail', 'Account')"
					:disabled="!!tag || where === 'folder'">
					<option value="">
						{{ t('sockless_mail', 'All accounts') }}
					</option>
					<option v-for="account in accountOptions" :key="account.value" :value="account.value">
						{{ account.label }}
					</option>
				</select>
			</div>

			<span class="advanced-search__label">{{ t('sockless_mail', 'Only') }}</span>
			<div class="advanced-search__row advanced-search__checks">
				<select v-model="form.read" :aria-label="t('sockless_mail', 'Read or unread')">
					<option value="any">
						{{ t('sockless_mail', 'Read and unread') }}
					</option>
					<option value="unread">
						{{ t('sockless_mail', 'Unread') }}
					</option>
					<option value="read">
						{{ t('sockless_mail', 'Read') }}
					</option>
				</select>
				<label><input v-model="form.attachments" type="checkbox"> {{ t('sockless_mail', 'With attachments') }}</label>
				<label><input v-model="form.flagged" type="checkbox"> {{ t('sockless_mail', 'Flagged') }}</label>
			</div>

			<template v-if="tagsState.list.length">
				<label :for="id('tag')">{{ t('sockless_mail', 'Tag') }}</label>
				<div class="advanced-search__row">
					<select :id="id('tag')" v-model="tag">
						<option value="">
							{{ t('sockless_mail', 'Any or none') }}
						</option>
						<option v-for="item in tagsState.list" :key="item.id" :value="item.id">
							{{ item.name }}
						</option>
					</select>
					<span v-if="tag" class="advanced-search__note">{{ t('sockless_mail', 'Tags are searched in the folder shown.') }}</span>
				</div>
			</template>
		</div>

		<div class="advanced-search__preview">
			<span class="advanced-search__preview-label">{{ t('sockless_mail', 'Search box:') }}</span>
			<code v-if="query">{{ query }}</code>
			<span v-else class="advanced-search__note">{{ t('sockless_mail', 'Fill in at least one field.') }}</span>
		</div>

		<div class="advanced-search__actions">
			<NcButton variant="tertiary" @click="reset">
				{{ t('sockless_mail', 'Clear') }}
			</NcButton>
			<NcButton type="submit" variant="primary" :disabled="!query && !tag">
				<template #icon>
					<NcIconSvgWrapper :path="mdiMagnify" :size="20" />
				</template>
				{{ t('sockless_mail', 'Search') }}
			</NcButton>
		</div>
	</form>
</template>

<script setup>
import { mdiMagnify } from '@mdi/js'
import { t } from '@nextcloud/l10n'
import NcButton from '@nextcloud/vue/components/NcButton'
import NcIconSvgWrapper from '@nextcloud/vue/components/NcIconSvgWrapper'
import { computed, reactive, ref } from 'vue'
import { accountsState } from '../store/accounts.js'
import { searchContacts } from '../store/contacts.js'
import { mailboxState } from '../store/mailbox.js'
import { searchFor, searchState } from '../store/search.js'
import { buildQuery, emptyForm, parseQuery } from '../store/searchQuery.js'
import { tagsState } from '../store/tags.js'

const emit = defineEmits(['done'])

const DATES = [
	{ value: 'any', label: t('sockless_mail', 'Any time') },
	{ value: 'week', label: t('sockless_mail', 'Last 7 days') },
	{ value: 'month', label: t('sockless_mail', 'Last 30 days') },
	{ value: 'halfYear', label: t('sockless_mail', 'Last 6 months') },
	{ value: 'year', label: t('sockless_mail', 'Last year') },
	{ value: 'custom', label: t('sockless_mail', 'Choose dates …') },
]

const ROLE_OPTIONS = [
	{ value: 'inbox', label: t('sockless_mail', 'Inbox') },
	{ value: 'sent', label: t('sockless_mail', 'Sent') },
	{ value: 'drafts', label: t('sockless_mail', 'Drafts') },
	{ value: 'archive', label: t('sockless_mail', 'Archive') },
	{ value: 'junk', label: t('sockless_mail', 'Junk') },
	{ value: 'trash', label: t('sockless_mail', 'Trash') },
]

const uid = Math.random().toString(36).slice(2, 8)
const id = (name) => `advanced-search-${name}-${uid}`

/** The folder shown, when a search can be limited to it (not in unified or scheduled views). */
const folderName = computed(() => {
	const { accountId, folderId, unified, scheduled } = mailboxState.selected
	if (unified || scheduled) {
		return null
	}
	return mailboxState.folders[accountId]?.list.find((f) => f.id === folderId)?.name ?? null
})

const form = reactive(parseQuery(searchState.query))
const tag = ref(searchState.filter.startsWith('tag:') ? searchState.filter.slice(4) : '')
/** 'folder', 'all' or a folder role (in:…). */
const where = ref(form.in || (searchState.scope === 'folder' && folderName.value && !form.account ? 'folder' : 'all'))

const accountOptions = computed(() => {
	const options = accountsState.accounts.map((a) => ({
		value: (a.emailAddress ?? '').toLowerCase(),
		label: a.displayName && a.displayName !== a.emailAddress ? `${a.displayName} <${a.emailAddress}>` : a.emailAddress,
	}))
	// A typed account: that is not an address keeps its own entry.
	if (form.account && !options.some((o) => o.value === form.account.toLowerCase())) {
		options.push({ value: form.account, label: form.account })
	}
	return options
})

const query = computed(() => buildQuery({
	...form,
	in: ['folder', 'all'].includes(where.value) ? '' : where.value,
	account: where.value === 'folder' ? '' : form.account,
}))

const suggestions = reactive({ from: [], to: [] })
const timers = {}

/** Addresses from the user's contacts for what is typed. */
function suggest(field, value) {
	window.clearTimeout(timers[field])
	timers[field] = window.setTimeout(async () => {
		const { contacts } = await searchContacts(value)
		suggestions[field] = contacts.slice(0, 8).map((c) => ({ value: c.address, label: c.name ? `${c.name} <${c.address}>` : c.address }))
	}, 200)
}

function reset() {
	Object.assign(form, emptyForm())
	tag.value = ''
	where.value = folderName.value ? 'folder' : 'all'
}

function submit() {
	if (!query.value && !tag.value) {
		return
	}
	if (!query.value && tag.value) {
		searchFor('', { filter: `tag:${tag.value}` })
	} else {
		searchFor(query.value, { scope: where.value === 'folder' ? 'folder' : 'all', filter: tag.value ? `tag:${tag.value}` : '' })
	}
	emit('done')
}
</script>

<style scoped>
.advanced-search {
	display: flex;
	flex-direction: column;
	gap: 12px;
}

.advanced-search__grid {
	display: grid;
	grid-template-columns: max-content minmax(0, 1fr);
	align-items: center;
	gap: 8px 12px;
}

.advanced-search__grid > label,
.advanced-search__label {
	color: var(--color-text-maxcontrast);
	font-weight: 600;
	text-align: end;
}

.advanced-search__grid input[type='text'],
.advanced-search__grid select {
	width: 100%;
	min-width: 0;
	margin: 0;
}

.advanced-search__row {
	display: flex;
	align-items: center;
	flex-wrap: wrap;
	gap: 8px;
	min-width: 0;
}

.advanced-search__row select {
	flex: 1 1 140px;
	width: auto !important;
}

.advanced-search__row input[type='date'] {
	flex: 1 1 130px;
	margin: 0;
}

.advanced-search__checks label {
	display: inline-flex;
	align-items: center;
	gap: 4px;
	white-space: nowrap;
}

.advanced-search__checks input {
	margin: 0;
}

.advanced-search__note {
	color: var(--color-text-maxcontrast);
	font-size: 13px;
}

.advanced-search__preview {
	display: flex;
	align-items: baseline;
	flex-wrap: wrap;
	gap: 6px;
	padding: 8px 10px;
	border-radius: var(--border-radius-element, 8px);
	background: var(--color-background-hover);
	font-size: 13px;
}

.advanced-search__preview-label {
	color: var(--color-text-maxcontrast);
}

.advanced-search__preview code {
	overflow-wrap: anywhere;
}

.advanced-search__actions {
	display: flex;
	justify-content: flex-end;
	gap: 8px;
}

@media (max-width: 520px) {
	.advanced-search__grid {
		grid-template-columns: minmax(0, 1fr);
	}

	.advanced-search__grid > label,
	.advanced-search__label {
		text-align: start;
	}
}
</style>
