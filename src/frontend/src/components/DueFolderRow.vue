<template>
	<!-- The Due folder in the folder pane: shown while there are open tasks made from messages (or it is open). -->
	<div v-if="open.length || active"
		class="due-folder"
		:class="{ 'due-folder--active': active, 'due-folder--due': count > 0 }">
		<button class="due-folder__button"
			:data-view="viewId"
			:aria-current="active ? 'page' : undefined"
			@click="openUnified(viewId)">
			<NcIconSvgWrapper :path="mdiClipboardClockOutline" :size="20" />
			<span class="due-folder__name">{{ t('sockless_mail', 'Due') }}</span>
			<span v-if="count"
				class="due-folder__count"
				:title="n('sockless_mail', '{count} task overdue or due today', '{count} tasks overdue or due today', count, { count })">
				{{ count }}
			</span>
		</button>
	</div>
</template>

<script setup>
import { mdiClipboardClockOutline } from '@mdi/js'
import { n, t } from '@nextcloud/l10n'
import NcIconSvgWrapper from '@nextcloud/vue/components/NcIconSvgWrapper'
import { computed } from 'vue'
import { now } from '../store/clock.js'
import { mailboxState } from '../store/mailbox.js'
import { openUnified } from '../store/navigation.js'
import { dueNowCount, openTasks } from '../store/tasks.js'
import { dueViewId } from '../store/unified.js'

const props = defineProps({
	/** The account whose tasks this is; null for all accounts. */
	accountId: { type: String, default: null },
})

const viewId = computed(() => dueViewId(props.accountId))
const active = computed(() => mailboxState.selected.unified === viewId.value)
const open = computed(() => openTasks(props.accountId))
const count = computed(() => dueNowCount(props.accountId, now.value))
</script>

<style scoped>
/* As the Scheduled entry (ScheduledFolderRow.vue). */
.due-folder {
	display: flex;
	border-radius: var(--border-radius-element, 8px);
}

.due-folder:hover {
	background: var(--color-background-hover);
}

.due-folder--active,
.due-folder--active:hover {
	background: var(--color-primary-element-light);
	color: var(--color-primary-element-light-text);
}

.due-folder__button {
	flex: 1;
	display: flex;
	align-items: center;
	gap: 10px;
	min-height: var(--sm-folder-row, 34px);
	margin: 0;
	padding: 0 8px;
	border: 0;
	background: none;
	color: inherit;
	font: inherit;
	cursor: pointer;
}

.due-folder__button:focus-visible {
	outline: 2px solid var(--color-primary-element);
	outline-offset: -2px;
	border-radius: var(--border-radius-element, 8px);
}

.due-folder__name {
	flex: 1;
	min-width: 0;
	overflow: hidden;
	text-align: start;
	text-overflow: ellipsis;
	white-space: nowrap;
}

.due-folder--active .due-folder__name,
.due-folder--due .due-folder__name {
	font-weight: 600;
}

.due-folder__count {
	font-size: 12px;
	font-weight: 600;
	font-variant-numeric: tabular-nums;
	color: var(--color-error-text);
}

.due-folder--active .due-folder__count {
	color: inherit;
}
</style>
