<template>
	<aside class="folder-pane"
		:class="{ 'folder-pane--compact': layout.folderDensity === 'compact' }"
		:aria-label="t('sockless_mail', 'Folders')">
		<div class="folder-pane__scroll">
			<!-- All accounts: each special-use folder of every account as one, then the smart folders. -->
			<template v-if="unifiedPaneShown()">
				<header class="folder-pane__account">
					<NcIconSvgWrapper :path="mdiInboxMultipleOutline" :size="20" class="folder-pane__all-icon" />
					<div class="folder-pane__account-text">
						<h2 class="folder-pane__account-name">{{ t('sockless_mail', 'All accounts') }}</h2>
						<span class="folder-pane__account-address">
							{{ n('sockless_mail', '{count} account', '{count} accounts', unifiedAccounts.length, { count: unifiedAccounts.length }) }}
						</span>
					</div>
				</header>
				<ul v-for="(group, i) in unifiedGroups"
					:key="i"
					class="folder-pane__group"
					:class="{ 'folder-pane__group--smart': i > 0 }"
					:aria-label="i > 0 ? t('sockless_mail', 'Smart folders') : t('sockless_mail', 'Unified folders')">
					<li v-for="view in group" :key="view.id">
						<div class="folder-row" :class="{ 'folder-row--active': mailboxState.selected.unified === view.id, 'folder-row--unread': viewUnread(view.id) > 0 }">
							<button class="folder-pane__unified"
								:data-view="view.id"
								:aria-current="mailboxState.selected.unified === view.id ? 'page' : undefined"
								@click="openUnified(view.id)">
								<NcIconSvgWrapper :path="view.icon" :size="20" />
								<span class="folder-pane__unified-name">{{ view.name }}</span>
								<span v-if="viewUnread(view.id)" class="folder-pane__count">{{ viewUnread(view.id) }}</span>
							</button>
						</div>
					</li>
				</ul>
				<ul v-if="scheduledListed(null)" class="folder-pane__group folder-pane__group--smart">
					<li>
						<ScheduledFolderRow />
					</li>
				</ul>
				<ul v-if="dueListed(null)" class="folder-pane__group folder-pane__group--smart">
					<li>
						<DueFolderRow />
					</li>
				</ul>
			</template>

			<template v-else-if="account">
				<header class="folder-pane__account">
					<span class="folder-pane__dot folder-pane__dot--large" :style="{ background: accountColor(account.id) }" />
					<div class="folder-pane__account-text">
						<h2 class="folder-pane__account-name">{{ account.displayName }}</h2>
						<span class="folder-pane__account-address">{{ account.emailAddress }}</span>
					</div>
					<NcActions :aria-label="t('sockless_mail', 'Account actions')">
						<NcActionButton close-after-click @click="dialogs.accountForm = { account }">
							<template #icon>
								<NcIconSvgWrapper :path="mdiPencil" />
							</template>
							{{ t('sockless_mail', 'Edit account') }}
						</NcActionButton>
						<NcActionButton close-after-click @click="dialogs.accountAppearance = account">
							<template #icon>
								<NcIconSvgWrapper :path="mdiPaletteOutline" />
							</template>
							{{ t('sockless_mail', 'Customize…') }}
						</NcActionButton>
						<NcActionButton close-after-click @click="dialogs.rules = { account, draft: null }">
							<template #icon>
								<NcIconSvgWrapper :path="mdiFilterCogOutline" />
							</template>
							{{ t('sockless_mail', 'Rules') }}
						</NcActionButton>
						<NcActionButton close-after-click @click="newFolder(account)">
							<template #icon>
								<NcIconSvgWrapper :path="mdiFolderPlusOutline" />
							</template>
							{{ t('sockless_mail', 'New folder') }}
						</NcActionButton>
						<NcActionButton close-after-click @click="loadFolders(account.id)">
							<template #icon>
								<NcIconSvgWrapper :path="mdiRefresh" />
							</template>
							{{ t('sockless_mail', 'Refresh folders') }}
						</NcActionButton>
						<NcActionButton :disabled="index === 0" close-after-click @click="moveAccountBy(account, -1)">
							<template #icon>
								<NcIconSvgWrapper :path="mdiArrowUp" />
							</template>
							{{ t('sockless_mail', 'Move up') }}
						</NcActionButton>
						<NcActionButton :disabled="index === accountsState.accounts.length - 1" close-after-click @click="moveAccountBy(account, 1)">
							<template #icon>
								<NcIconSvgWrapper :path="mdiArrowDown" />
							</template>
							{{ t('sockless_mail', 'Move down') }}
						</NcActionButton>
						<NcActionButton close-after-click @click="dialogs.accountToDelete = account">
							<template #icon>
								<NcIconSvgWrapper :path="mdiDelete" />
							</template>
							{{ t('sockless_mail', 'Delete account') }}
						</NcActionButton>
					</NcActions>
				</header>
				<div v-if="folders.loading && !folders.list.length" class="folder-pane__center">
					<NcLoadingIcon :size="28" :name="t('sockless_mail', 'Loading folders…')" />
				</div>
				<button v-else-if="folders.error"
					class="folder-pane__error"
					:title="t('sockless_mail', 'Edit account')"
					@click="dialogs.accountForm = { account }">
					<NcIconSvgWrapper :path="mdiAlertCircleOutline" :size="20" />
					<span>{{ folders.error.message }}</span>
				</button>
				<ul class="folder-pane__group">
					<FolderItem v-for="folder in tree"
						:key="folder.id"
						:account-id="account.id"
						:folder="folder" />
				</ul>
				<ul v-if="scheduledListed(account.id)" class="folder-pane__group folder-pane__group--smart">
					<li>
						<ScheduledFolderRow :account-id="account.id" />
					</li>
				</ul>
				<ul v-if="dueListed(account.id)" class="folder-pane__group folder-pane__group--smart">
					<li>
						<DueFolderRow :account-id="account.id" />
					</li>
				</ul>
			</template>
			<ul v-if="tagsShown && !layout.pinTags" class="folder-pane__group folder-pane__group--smart" :aria-label="t('sockless_mail', 'Tags')">
				<li v-for="tag in tagsState.list" :key="tag.id">
					<TagFolderRow :tag="tag" :account-id="tagAccountId" />
				</li>
			</ul>
		</div>
		<!-- Pinned: the tags stay at the bottom while the folders above them scroll; the line above them resizes. -->
		<div v-if="tagsShown && layout.pinTags"
			class="folder-pane__tags-splitter"
			role="separator"
			tabindex="0"
			aria-orientation="horizontal"
			:aria-valuenow="layout.tagsHeight ?? undefined"
			:aria-valuemin="MIN_TAGS_HEIGHT"
			:aria-label="t('sockless_mail', 'Resize the tags')"
			:title="t('sockless_mail', 'Drag to resize, double-click to reset')"
			@pointerdown="startTagsResize"
			@dblclick="layout.tagsHeight = null"
			@keydown="resizeTagsByKey" />
		<ul v-if="tagsShown && layout.pinTags"
			ref="pinned"
			class="folder-pane__pinned"
			:class="{ 'folder-pane__pinned--sized': layout.tagsHeight }"
			:style="layout.tagsHeight ? { '--sm-tags-height': `${layout.tagsHeight}px` } : undefined"
			:aria-label="t('sockless_mail', 'Tags')">
			<li v-for="tag in tagsState.list" :key="tag.id">
				<TagFolderRow :tag="tag" :account-id="tagAccountId" />
			</li>
		</ul>
	</aside>
</template>

<script setup>
import { mdiAlertCircleOutline, mdiArrowDown, mdiArrowUp, mdiDelete, mdiFilterCogOutline, mdiFolderPlusOutline, mdiInboxMultipleOutline, mdiPaletteOutline, mdiPencil, mdiRefresh } from '@mdi/js'
import { n, t } from '@nextcloud/l10n'
import NcActionButton from '@nextcloud/vue/components/NcActionButton'
import NcActions from '@nextcloud/vue/components/NcActions'
import NcIconSvgWrapper from '@nextcloud/vue/components/NcIconSvgWrapper'
import NcLoadingIcon from '@nextcloud/vue/components/NcLoadingIcon'
import { computed, ref } from 'vue'
import { accountColor, accountsState, unifiedAccounts } from '../store/accounts.js'
import { dialogs } from '../store/actions.js'
import { layout } from '../store/layout.js'
import { loadFolders, mailboxState } from '../store/mailbox.js'
import { currentAccount, moveAccountBy, newFolder, openUnified } from '../store/navigation.js'
import { scheduledOf } from '../store/scheduled.js'
import { tagsState } from '../store/tags.js'
import { openTasks } from '../store/tasks.js'
import { availableViews, dueViewId, unifiedPaneShown, viewUnread } from '../store/unified.js'
import DueFolderRow from './DueFolderRow.vue'
import FolderItem from './FolderItem.vue'
import ScheduledFolderRow from './ScheduledFolderRow.vue'
import TagFolderRow from './TagFolderRow.vue'

const EMPTY_FOLDERS = { list: [], loading: false, error: null }

/** The Scheduled entry is there while something is scheduled, or while it is open. */
function scheduledListed(accountId) {
	return scheduledOf(accountId).length > 0 || (!!mailboxState.selected.scheduled && mailboxState.selected.accountId === accountId)
}

/** The Due entry is there while there are open tasks made from messages, or while it is open. */
function dueListed(accountId) {
	return openTasks(accountId).length > 0 || mailboxState.selected.unified === dueViewId(accountId)
}

const account = computed(() => currentAccount())
/** Tag folders follow the pane: all accounts, or the account shown. */
const tagsShown = computed(() => tagsState.list.length > 0 && (unifiedPaneShown() || !!account.value))
const tagAccountId = computed(() => (unifiedPaneShown() ? null : account.value?.id ?? null))
const index = computed(() => accountsState.accounts.indexOf(account.value))
const folders = computed(() => mailboxState.folders[account.value?.id] ?? EMPTY_FOLDERS)

/**
 * The pinned tags' height: their own up to 40% of the pane until the user drags the line above
 * them (layout.tagsHeight, px); the folders above always keep 30% of the pane.
 */
const MIN_TAGS_HEIGHT = 40
const pinned = ref(null)

function clampTagsHeight(height) {
	const pane = pinned.value?.parentElement?.clientHeight ?? window.innerHeight
	return Math.round(Math.max(MIN_TAGS_HEIGHT, Math.min(height, pane * 0.7)))
}

function startTagsResize(event) {
	const handle = event.currentTarget
	const bottom = handle.parentElement.getBoundingClientRect().bottom
	handle.setPointerCapture(event.pointerId)
	const move = (e) => {
		layout.tagsHeight = clampTagsHeight(bottom - e.clientY)
	}
	const stop = () => {
		handle.removeEventListener('pointermove', move)
		handle.removeEventListener('pointerup', stop)
	}
	handle.addEventListener('pointermove', move)
	handle.addEventListener('pointerup', stop)
	event.preventDefault()
}

function resizeTagsByKey(event) {
	const step = { ArrowUp: 1, ArrowDown: -1 }[event.key]
	if (event.key === 'Home') {
		layout.tagsHeight = null
	} else if (step) {
		const current = layout.tagsHeight ?? pinned.value?.offsetHeight ?? MIN_TAGS_HEIGHT
		layout.tagsHeight = clampTagsHeight(current + step * 24)
	} else {
		return
	}
	event.preventDefault()
}

/** Nests the flat, server-ordered folder list. */
const tree = computed(() => {
	const nodes = folders.value.list.map((f) => ({ ...f, children: [] }))
	const byId = new Map(nodes.map((n) => [n.id, n]))
	const roots = []
	for (const node of nodes) {
		(byId.get(node.parentId)?.children ?? roots).push(node)
	}
	return roots
})

/** Unified folders, then smart folders. */
const unifiedGroups = computed(() => {
	const views = availableViews()
	return [views.filter((v) => !v.filter), views.filter((v) => v.filter)]
})
</script>

<style scoped>
.folder-pane {
	/* Row height of every folder row in the pane (FolderItem.vue, TagFolderRow.vue, …). */
	--sm-folder-row: 34px;
	display: flex;
	flex-direction: column;
	/* The width is the user's (App.vue's splitter); half the window at most, the drawer within it. */
	width: 248px;
	max-width: 50vw;
	flex: none;
	min-height: 0;
	overflow: hidden;
	background: var(--sm-pane-background);
	border-inline-end: 1px solid var(--color-border);
}

.folder-pane__scroll {
	display: flex;
	flex-direction: column;
	gap: 4px;
	flex: 1;
	min-height: 0;
	padding: 8px;
	overflow-y: auto;
}

.folder-pane .folder-pane__pinned {
	flex: none;
	max-height: 40%;
	padding: 8px;
	overflow-y: auto;
}

/* Set by dragging: that height, while the folders keep 30% of the pane. */
.folder-pane .folder-pane__pinned--sized {
	height: min(var(--sm-tags-height), 70%);
	max-height: 70%;
}

/* The line between the folders and the tags, a wider grip than it looks. */
.folder-pane__tags-splitter {
	position: relative;
	flex: none;
	height: 1px;
	background: var(--color-border);
	cursor: row-resize;
	touch-action: none;
	outline: none;
}

.folder-pane__tags-splitter::after {
	content: '';
	position: absolute;
	inset: -4px 0;
}

.folder-pane__tags-splitter:hover,
.folder-pane__tags-splitter:focus-visible {
	background: var(--color-primary-element);
}

.folder-pane--compact {
	--sm-folder-row: 26px;
	/* The rows' action buttons shrink with them. */
	--default-clickable-area: 26px;
	--clickable-area-small: 22px;
}

/* Nextcloud's global button margin (3px above and below) would keep the rows tall. */
.folder-pane.folder-pane--compact :deep(li button:not(.button-vue)) {
	margin-block: 0;
}

.folder-pane--compact .folder-pane__scroll {
	gap: 2px;
	padding-block: 4px;
}

.folder-pane--compact .folder-pane__pinned {
	padding-block: 4px;
}

.folder-pane--compact .folder-pane__account {
	padding-block: 2px 4px;
}

.folder-pane--compact .folder-pane__account-address {
	display: none;
}

.folder-pane--compact .folder-pane__group--smart {
	margin-top: 4px;
	padding-top: 4px;
}

.folder-pane ul {
	margin: 0;
	padding: 0;
	list-style: none;
}

.folder-pane__account {
	display: flex;
	align-items: center;
	gap: 10px;
	padding: 4px 0 8px 6px;
}

.folder-pane__account-text {
	flex: 1;
	min-width: 0;
}

.folder-pane__account-name {
	margin: 0;
	font-size: 15px;
	font-weight: 600;
	overflow: hidden;
	text-overflow: ellipsis;
	white-space: nowrap;
}

.folder-pane__account-address {
	display: block;
	font-size: 12px;
	color: var(--color-text-maxcontrast);
	overflow: hidden;
	text-overflow: ellipsis;
	white-space: nowrap;
}

.folder-pane__dot {
	width: 10px;
	height: 10px;
	flex: none;
	border-radius: 50%;
}

.folder-pane__dot--large {
	width: 12px;
	height: 12px;
}

.folder-pane__all-icon {
	flex: none;
	color: var(--color-text-maxcontrast);
}

.folder-pane__group--smart {
	margin-top: 8px;
	padding-top: 8px;
	border-top: 1px solid var(--color-border);
}

/* The unified rows look like folder rows (FolderItem.vue). */
.folder-row {
	display: flex;
	border-radius: var(--border-radius-element, 8px);
}

.folder-row:hover {
	background: var(--color-background-hover);
}

.folder-row--active,
.folder-row--active:hover {
	background: var(--color-primary-element-light);
	color: var(--color-primary-element-light-text);
}

.folder-pane__unified {
	flex: 1;
	display: flex;
	align-items: center;
	gap: 10px;
	min-height: var(--sm-folder-row, 34px);
	margin: 0;
	padding: 0 8px 0 24px;
	border: 0;
	background: none;
	color: inherit;
	font: inherit;
	cursor: pointer;
}

.folder-pane__unified:focus-visible {
	outline: 2px solid var(--color-primary-element);
	outline-offset: -2px;
	border-radius: var(--border-radius-element, 8px);
}

.folder-pane__unified-name {
	flex: 1;
	min-width: 0;
	overflow: hidden;
	text-align: start;
	text-overflow: ellipsis;
	white-space: nowrap;
}

.folder-row--active .folder-pane__unified-name,
.folder-row--unread .folder-pane__unified-name {
	font-weight: 600;
}

.folder-pane__count {
	font-size: 12px;
	font-weight: 600;
	font-variant-numeric: tabular-nums;
	color: var(--color-primary-element);
}

.folder-row--active .folder-pane__count {
	color: inherit;
}

.folder-pane__center {
	display: flex;
	justify-content: center;
	padding: 16px;
}

.folder-pane__error {
	--sm-button-color: var(--color-error-text);
	display: flex;
	align-items: flex-start;
	gap: 8px;
	margin: 0 0 4px;
	padding: 8px;
	border: 0;
	border-radius: var(--border-radius-element, 8px);
	background: none;
	color: var(--color-error-text);
	text-align: start;
	font: inherit;
	cursor: pointer;
}

.folder-pane__error:hover {
	--sm-button-background: var(--color-background-hover);
	background: var(--color-background-hover);
}
</style>
