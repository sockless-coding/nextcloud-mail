<template>
	<!-- The search box of the command bar. Focused it widens over the commands and opens a panel:
	     where to search, recent searches and search words to add; ⚙ opens the advanced search
	     (a form, and the chat with the mailbox when the Assistant can answer). -->
	<div ref="root"
		class="search-box"
		:class="{ 'search-box--open': open, 'search-box--wide': open && panel === 'advanced' }"
		@focusout="onFocusOut"
		@keydown.esc="onEscape">
		<form class="search-box__field" role="search" @submit.prevent="submit">
			<NcIconSvgWrapper class="search-box__icon" :path="mdiMagnify" :size="20" />
			<button v-if="assistant.search && !scheduled"
				type="button"
				class="search-box__button search-box__describe"
				:class="{ 'search-box__describe--on': search.assistantMode }"
				:aria-pressed="String(search.assistantMode)"
				:aria-label="t('sockless_mail', 'Describe what you are looking for (Assistant)')"
				:title="t('sockless_mail', 'Describe what you are looking for (Assistant)')"
				@click="toggleAssistant">
				<AssistantIcon :size="18" />
			</button>
			<input ref="input"
				v-model="search.query"
				type="search"
				:disabled="scheduled"
				:aria-label="searchLabel"
				:placeholder="searchLabel"
				:aria-expanded="String(open)"
				:aria-controls="panelId"
				autocomplete="off"
				@focus="openPanel('quick')"
				@click="openPanel(panel === 'advanced' ? 'advanced' : 'quick')"
				@keydown.down.prevent="moveFocus(1)">
			<button v-if="search.query !== ''"
				type="button"
				class="search-box__button"
				:aria-label="t('sockless_mail', 'Clear search')"
				:title="t('sockless_mail', 'Clear search')"
				@click="clear">
				<NcIconSvgWrapper :path="mdiClose" :size="18" />
			</button>
			<button v-if="!scheduled"
				type="button"
				class="search-box__button search-box__advanced"
				:class="{ 'search-box__advanced--on': open && panel === 'advanced' }"
				:aria-pressed="String(open && panel === 'advanced')"
				:aria-label="t('sockless_mail', 'Advanced search')"
				:title="t('sockless_mail', 'Advanced search')"
				@click="toggleAdvanced">
				<NcIconSvgWrapper :path="mdiTune" :size="18" />
			</button>
		</form>

		<div v-if="open"
			:id="panelId"
			ref="panelEl"
			class="search-box__panel"
			tabindex="-1"
			:aria-label="panel === 'advanced' ? t('sockless_mail', 'Advanced search') : t('sockless_mail', 'Search options')"
			role="region"
			@keydown.down="onArrow($event, 1)"
			@keydown.up="onArrow($event, -1)">
			<template v-if="panel === 'quick'">
				<div v-if="!unified" class="search-box__section search-box__scope">
					<span class="search-box__heading">{{ t('sockless_mail', 'Search in') }}</span>
					<div class="search-box__segments" role="group" :aria-label="t('sockless_mail', 'Search scope')">
						<button v-for="option in SCOPES"
							:key="option.value"
							type="button"
							data-nav
							class="search-box__segment"
							:class="{ 'search-box__segment--on': shownScope === option.value }"
							:aria-pressed="String(shownScope === option.value)"
							:disabled="forcedAll && option.value === 'folder'"
							@click="setScope(option.value)">
							{{ option.label }}
						</button>
					</div>
					<span v-if="forcedAll" class="search-box__note">{{ t('sockless_mail', 'in: and account: search all accounts.') }}</span>
				</div>

				<div v-if="search.assistantMode && assistant.search && !search.query.trim()" class="search-box__section">
					<span class="search-box__heading">{{ t('sockless_mail', 'Describe it, for example') }}</span>
					<button v-for="example in DESCRIPTIONS"
						:key="example"
						type="button"
						data-nav
						class="search-box__item"
						@click="pick({ query: example, described: true })">
						<AssistantIcon :size="16" />
						<span class="search-box__item-text">{{ example }}</span>
					</button>
				</div>

				<div v-if="recent.length" class="search-box__section">
					<div class="search-box__heading-row">
						<span class="search-box__heading">{{ t('sockless_mail', 'Recent searches') }}</span>
						<button type="button" class="search-box__link" @click="forgetAll">
							{{ t('sockless_mail', 'Clear all') }}
						</button>
					</div>
					<div v-for="entry in recent" :key="(entry.described ? 'd:' : 'q:') + entry.query" class="search-box__recent">
						<button type="button"
							data-nav
							class="search-box__item"
							:title="entry.described ? t('sockless_mail', 'Described to the Assistant') : null"
							@click="pick(entry)">
							<AssistantIcon v-if="entry.described" :size="16" />
							<NcIconSvgWrapper v-else :path="mdiHistory" :size="16" />
							<span class="search-box__item-text">{{ entry.query }}</span>
						</button>
						<button type="button"
							class="search-box__button search-box__forget"
							:aria-label="t('sockless_mail', 'Remove “{search}” from recent searches', { search: entry.query })"
							:title="t('sockless_mail', 'Remove')"
							@click="forget(entry)">
							<NcIconSvgWrapper :path="mdiClose" :size="16" />
						</button>
					</div>
				</div>

				<div v-if="!search.assistantMode || !assistant.search" class="search-box__section">
					<span class="search-box__heading">{{ t('sockless_mail', 'Narrow it down') }}</span>
					<div class="search-box__chips">
						<button v-for="hint in HINTS"
							:key="hint.insert"
							type="button"
							data-nav
							class="search-box__chip"
							:title="hint.label"
							@click="insert(hint.insert)">
							<code>{{ hint.insert }}</code>
							<span>{{ hint.label }}</span>
						</button>
					</div>
				</div>

				<div class="search-box__footer">
					<button type="button" data-nav class="search-box__link" @click="showAdvanced('search')">
						<NcIconSvgWrapper :path="mdiTune" :size="16" />
						{{ t('sockless_mail', 'Advanced search') }}
					</button>
					<button v-if="canChat" type="button" data-nav class="search-box__link" @click="showAdvanced('ask')">
						<AssistantIcon :size="16" />
						{{ t('sockless_mail', 'Ask your mail') }}
					</button>
					<span class="search-box__keys">{{ t('sockless_mail', 'Enter to search · Esc to close') }}</span>
				</div>
			</template>

			<template v-else>
				<div class="search-box__tabs-row">
					<div v-if="canChat" class="search-box__tabs" role="tablist">
						<button v-for="option in TABS"
							:id="`${panelId}-tab-${option.value}`"
							:key="option.value"
							type="button"
							role="tab"
							class="search-box__tab"
							:class="{ 'search-box__tab--on': shownTab === option.value }"
							:aria-selected="String(shownTab === option.value)"
							:aria-controls="`${panelId}-${option.value}`"
							@click="ui.tab = option.value">
							<AssistantIcon v-if="option.value === 'ask'" :size="16" />
							<NcIconSvgWrapper v-else :path="mdiMagnify" :size="16" />
							{{ option.label }}
						</button>
					</div>
					<h3 v-else class="search-box__title">
						{{ t('sockless_mail', 'Advanced search') }}
					</h3>
					<button type="button"
						class="search-box__button"
						:aria-label="t('sockless_mail', 'Close')"
						:title="t('sockless_mail', 'Close')"
						@click="close(true)">
						<NcIconSvgWrapper :path="mdiClose" :size="18" />
					</button>
				</div>
				<div :id="`${panelId}-${shownTab}`" role="tabpanel" :aria-labelledby="canChat ? `${panelId}-tab-${shownTab}` : undefined">
					<AdvancedSearch v-if="shownTab === 'search'" @done="close(false)" />
					<MailChat v-else @open="close(false)" @show="showTurn" />
				</div>
			</template>
		</div>
	</div>
</template>

<script>
import { reactive } from 'vue'

/** The advanced view's tab, kept while the page is open (the chat itself is kept in mailChat.js). */
const ui = reactive({ tab: 'search' })
</script>

<script setup>
import { mdiClose, mdiHistory, mdiMagnify, mdiTune } from '@mdi/js'
import { t } from '@nextcloud/l10n'
import NcIconSvgWrapper from '@nextcloud/vue/components/NcIconSvgWrapper'
import { computed, nextTick, ref } from 'vue'
import { assistantState as assistant } from '../store/assistant.js'
import { mailboxState } from '../store/mailbox.js'
import { clearQuery, currentScope, runSearch, searchFor, searchState as search, setAssistantMode, showChatResults } from '../store/search.js'
import { forgetAllSearches, forgetSearch, needsAllAccounts, presetAfter, recentSearches } from '../store/searchQuery.js'
import AdvancedSearch from './AdvancedSearch.vue'
import AssistantIcon from './AssistantIcon.vue'
import MailChat from './MailChat.vue'

const SCOPES = [
	{ value: 'folder', label: t('sockless_mail', 'This folder') },
	{ value: 'all', label: t('sockless_mail', 'All accounts') },
]

const TABS = [
	{ value: 'search', label: t('sockless_mail', 'Search') },
	{ value: 'ask', label: t('sockless_mail', 'Ask your mail') },
]

const HINTS = [
	{ insert: 'from:', label: t('sockless_mail', 'Sender') },
	{ insert: 'to:', label: t('sockless_mail', 'Recipient') },
	{ insert: 'subject:', label: t('sockless_mail', 'Subject') },
	{ insert: 'has:attachment', label: t('sockless_mail', 'With attachments') },
	{ insert: 'is:unread', label: t('sockless_mail', 'Unread') },
	{ insert: 'is:flagged', label: t('sockless_mail', 'Flagged') },
	{ get insert() { return `after:${presetAfter('month')}` }, label: t('sockless_mail', 'Since a day') },
	{ insert: 'in:sent', label: t('sockless_mail', 'Sent mail') },
	{ insert: '-', label: t('sockless_mail', 'Leave out a word') },
]

const DESCRIPTIONS = [
	t('sockless_mail', 'The invoice with a PDF from last month'),
	t('sockless_mail', 'What I sent to my landlord this year'),
	t('sockless_mail', 'Unread newsletters'),
]

const panelId = `search-panel-${Math.random().toString(36).slice(2, 8)}`
const root = ref(null)
const input = ref(null)
const panelEl = ref(null)
const open = ref(false)
/** 'quick' or 'advanced' */
const panel = ref('quick')
const recent = ref([])

const scheduled = computed(() => !!mailboxState.selected.scheduled)
const unified = computed(() => !!mailboxState.selected.unified)
const forcedAll = computed(() => needsAllAccounts(search.query))
const shownScope = computed(() => currentScope())
const canChat = computed(() => assistant.search && assistant.answer)
const shownTab = computed(() => canChat.value ? ui.tab : 'search')

const searchLabel = computed(() => {
	if (search.assistantMode && assistant.search) {
		return t('sockless_mail', 'Describe the email you are looking for')
	}
	if (currentScope() === 'all') {
		return t('sockless_mail', 'Search all accounts')
	}
	const { accountId, folderId } = mailboxState.selected
	const folder = mailboxState.folders[accountId]?.list.find((f) => f.id === folderId)?.name
	return folder ? t('sockless_mail', 'Search in {folder}', { folder }) : t('sockless_mail', 'Search mail')
})

function filteredRecent() {
	const typed = search.query.trim().toLowerCase()
	return recentSearches()
		.filter((r) => !typed || (r.query.toLowerCase().includes(typed) && r.query.toLowerCase() !== typed))
		.slice(0, typed ? 5 : 10)
}

function openPanel(which) {
	if (scheduled.value) {
		return
	}
	recent.value = filteredRecent()
	panel.value = which
	open.value = true
}

/** @param {boolean} refocus put the focus back in the search box */
function close(refocus) {
	open.value = false
	panel.value = 'quick'
	if (refocus) {
		input.value?.focus({ preventScroll: true })
		// Focusing opens the quick panel again; closing means closed.
		open.value = false
	}
}

function onFocusOut(event) {
	// Leaving the box and its panel closes it; the advanced view stays until closed or clicked away from.
	if (event.relatedTarget && root.value?.contains(event.relatedTarget)) {
		return
	}
	window.setTimeout(() => {
		// A button that went away with its click (New chat, Remove) leaves the focus nowhere: it stays in the panel.
		if (!event.target.isConnected && panelEl.value && (!document.activeElement || document.activeElement === document.body)) {
			panelEl.value.focus({ preventScroll: true })
			return
		}
		if (root.value && !root.value.contains(document.activeElement)) {
			open.value = false
			panel.value = 'quick'
		}
	}, 0)
}

function onEscape(event) {
	event.stopPropagation()
	// Browsers clear a search field on Esc themselves; here Esc first closes the panel.
	event.preventDefault()
	if (open.value) {
		close(true)
	} else if (search.query) {
		clear()
	} else {
		input.value?.blur()
	}
}

function submit() {
	open.value = false
	runSearch()
}

function clear() {
	clearQuery()
	recent.value = filteredRecent()
	input.value?.focus()
}

function toggleAssistant() {
	setAssistantMode(!search.assistantMode)
	input.value?.focus()
}

function toggleAdvanced() {
	if (open.value && panel.value === 'advanced') {
		close(true)
	} else {
		showAdvanced(shownTab.value)
	}
}

function showAdvanced(tab) {
	ui.tab = tab
	recent.value = filteredRecent()
	panel.value = 'advanced'
	open.value = true
	nextTick(() => {
		if (tab === 'search') {
			panelEl.value?.querySelector('input, select')?.focus()
		}
	})
}

/** Switching the scope searches again, or just remembers the choice when there is nothing to search. */
function setScope(value) {
	search.scope = value
	if (search.query.trim() && !search.assistantMode) {
		runSearch()
	}
	input.value?.focus()
}

function pick(entry) {
	open.value = false
	searchFor(entry.query, { described: entry.described })
	input.value?.blur()
}

function forget(entry) {
	forgetSearch(entry)
	recent.value = filteredRecent()
	input.value?.focus()
}

function forgetAll() {
	forgetAllSearches()
	recent.value = []
	input.value?.focus()
}

/** Adds a search word at the end, ready to be completed. */
function insert(text) {
	const query = search.query.replace(/\s+$/, '')
	search.query = query ? `${query} ${text}` : text
	nextTick(() => {
		const el = input.value
		el?.focus()
		el?.setSelectionRange(el.value.length, el.value.length)
	})
}

/** Arrow keys walk through the panel's items, starting from the search box. */
function moveFocus(step) {
	if (!open.value) {
		openPanel('quick')
	}
	nextTick(() => {
		const items = [...(panelEl.value?.querySelectorAll('[data-nav]:not(:disabled)') ?? [])]
		const at = items.indexOf(document.activeElement)
		const next = at + step
		if (next < 0) {
			input.value?.focus()
		} else if (items[next]) {
			items[next].focus()
		}
	})
}

function onArrow(event, step) {
	// Form fields and the chat keep their own arrow keys.
	if (event.target.closest?.('[data-nav]')) {
		event.preventDefault()
		moveFocus(step)
	}
}

function showTurn(turn) {
	close(false)
	showChatResults(turn)
}
</script>

<style scoped>
.search-box {
	--search-wide: min(560px, calc(100cqw - 16px));
	position: relative;
	flex: 1 1 380px;
	min-width: 320px;
	max-width: 440px;
	height: 36px;
	margin-inline-start: auto;
}

.search-box__field {
	position: absolute;
	inset-block-start: 0;
	inset-inline-end: 0;
	z-index: 20;
	display: flex;
	align-items: center;
	gap: 4px;
	width: 100%;
	height: 36px;
	padding: 0 2px 0 10px;
	border-radius: var(--border-radius-element, 8px);
	background: var(--color-background-hover);
	color: var(--color-text-maxcontrast);
	transition: width 120ms ease;
}

.search-box--open .search-box__field,
.search-box:focus-within .search-box__field {
	width: max(100%, var(--search-wide));
	outline: 2px solid var(--color-primary-element);
	background: var(--color-main-background);
	box-shadow: 0 2px 12px var(--color-box-shadow);
}

.search-box--wide .search-box__field {
	width: max(100%, min(680px, calc(100cqw - 16px)));
}

.search-box__icon {
	flex: none;
}

.search-box input {
	flex: 1;
	min-width: 0;
	height: 32px;
	min-height: 0;
	margin: 0;
	padding: 0 2px;
	border: 0;
	outline: none;
	background: none;
	color: var(--color-main-text);
	font: inherit;
	box-shadow: none;
}

.search-box input::-webkit-search-cancel-button {
	display: none;
}

.search-box__button {
	--sm-button-background: transparent;
	display: inline-flex;
	align-items: center;
	justify-content: center;
	flex: none;
	width: 32px;
	height: 32px;
	min-height: 0;
	margin: 0;
	padding: 0;
	border: 0;
	border-radius: var(--border-radius-element, 8px);
	background: none;
	color: var(--color-main-text);
	cursor: pointer;
}

.search-box__button:hover {
	--sm-button-background: var(--color-background-dark);
	background: var(--color-background-dark);
}

.search-box__button:focus-visible {
	outline: 2px solid var(--color-primary-element);
	outline-offset: -2px;
}

.search-box__describe {
	opacity: 0.6;
}

.search-box__describe--on,
.search-box__advanced--on {
	opacity: 1;
	background: var(--color-primary-element-light);
}

.search-box__panel {
	position: absolute;
	inset-block-start: 42px;
	inset-inline-end: 0;
	z-index: 20;
	display: flex;
	flex-direction: column;
	gap: 4px;
	width: max(100%, var(--search-wide));
	max-height: calc(100vh - 140px);
	overflow-y: auto;
	padding: 10px;
	border: 1px solid var(--color-border);
	border-radius: var(--border-radius-large, 12px);
	background: var(--color-main-background);
	box-shadow: 0 8px 24px var(--color-box-shadow);
	outline: none;
}

.search-box--wide .search-box__panel {
	width: max(100%, min(680px, calc(100cqw - 16px)));
	padding: 12px 16px 16px;
}

.search-box__section {
	display: flex;
	flex-direction: column;
	gap: 2px;
	padding-bottom: 8px;
	border-bottom: 1px solid var(--color-border);
}

.search-box__scope {
	flex-direction: row;
	align-items: center;
	flex-wrap: wrap;
	gap: 8px;
}

.search-box__heading {
	padding: 4px 6px;
	color: var(--color-text-maxcontrast);
	font-size: 12px;
	font-weight: 600;
	text-transform: uppercase;
	letter-spacing: 0.03em;
}

.search-box__heading-row {
	display: flex;
	align-items: center;
	justify-content: space-between;
}

.search-box__segments {
	display: inline-flex;
	padding: 2px;
	border-radius: var(--border-radius-element, 8px);
	background: var(--color-background-hover);
}

.search-box__segment {
	min-height: 0;
	height: 28px;
	margin: 0;
	padding: 0 12px;
	border: 0;
	border-radius: calc(var(--border-radius-element, 8px) - 2px);
	background: none;
	color: var(--color-main-text);
	font: inherit;
	font-size: 13px;
	cursor: pointer;
}

.search-box__segment--on {
	background: var(--color-main-background);
	box-shadow: 0 1px 3px var(--color-box-shadow);
	font-weight: 600;
}

.search-box__segment:disabled {
	opacity: 0.5;
	cursor: default;
}

.search-box__segment:focus-visible,
.search-box__item:focus-visible,
.search-box__chip:focus-visible,
.search-box__link:focus-visible,
.search-box__tab:focus-visible {
	outline: 2px solid var(--color-primary-element);
	outline-offset: -2px;
}

.search-box__note {
	color: var(--color-text-maxcontrast);
	font-size: 12px;
}

.search-box__recent {
	display: flex;
	align-items: center;
}

.search-box__item {
	display: flex;
	align-items: center;
	gap: 10px;
	flex: 1;
	min-width: 0;
	min-height: 34px;
	margin: 0;
	padding: 0 8px;
	border: 0;
	border-radius: var(--border-radius-element, 8px);
	background: none;
	color: var(--color-main-text);
	font: inherit;
	text-align: start;
	cursor: pointer;
}

.search-box__item:hover,
.search-box__item:focus-visible {
	background: var(--color-background-hover);
}

.search-box__item-text {
	overflow: hidden;
	text-overflow: ellipsis;
	white-space: nowrap;
}

.search-box__forget {
	opacity: 0;
}

.search-box__recent:hover .search-box__forget,
.search-box__forget:focus-visible {
	opacity: 0.7;
}

.search-box__chips {
	display: flex;
	flex-wrap: wrap;
	gap: 6px;
	padding: 2px 6px;
}

.search-box__chip {
	display: inline-flex;
	align-items: baseline;
	gap: 6px;
	min-height: 0;
	height: 28px;
	margin: 0;
	padding: 0 10px;
	border: 1px solid var(--color-border);
	border-radius: 14px;
	background: none;
	color: var(--color-main-text);
	font: inherit;
	font-size: 13px;
	line-height: 26px;
	cursor: pointer;
}

.search-box__chip code {
	font-weight: 600;
}

.search-box__chip span {
	color: var(--color-text-maxcontrast);
}

.search-box__chip:hover {
	border-color: var(--color-primary-element);
	background: var(--color-primary-element-light);
}

.search-box__footer {
	display: flex;
	align-items: center;
	flex-wrap: wrap;
	gap: 4px 12px;
	padding-top: 4px;
}

.search-box__link {
	display: inline-flex;
	align-items: center;
	gap: 6px;
	min-height: 0;
	height: 30px;
	margin: 0;
	padding: 0 8px;
	border: 0;
	border-radius: var(--border-radius-element, 8px);
	background: none;
	color: var(--color-primary-element-light-text, var(--color-primary-element));
	font: inherit;
	font-size: 13px;
	font-weight: 600;
	cursor: pointer;
}

.search-box__link:hover {
	background: var(--color-background-hover);
}

.search-box__keys {
	margin-inline-start: auto;
	color: var(--color-text-maxcontrast);
	font-size: 12px;
}

.search-box__tabs-row {
	display: flex;
	align-items: center;
	justify-content: space-between;
	gap: 8px;
	margin-bottom: 10px;
}

.search-box__title {
	margin: 0;
	font-size: 16px;
	font-weight: 600;
}

.search-box__tabs {
	display: inline-flex;
	padding: 3px;
	border-radius: var(--border-radius-element, 8px);
	background: var(--color-background-hover);
}

.search-box__tab {
	display: inline-flex;
	align-items: center;
	gap: 6px;
	min-height: 0;
	height: 32px;
	margin: 0;
	padding: 0 14px;
	border: 0;
	border-radius: calc(var(--border-radius-element, 8px) - 2px);
	background: none;
	color: var(--color-main-text);
	font: inherit;
	cursor: pointer;
}

.search-box__tab--on {
	background: var(--color-main-background);
	box-shadow: 0 1px 3px var(--color-box-shadow);
	font-weight: 600;
}

@container (max-width: 640px) {
	.search-box {
		min-width: 200px;
	}
}
</style>
