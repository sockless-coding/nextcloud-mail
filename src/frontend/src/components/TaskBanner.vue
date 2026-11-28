<template>
	<div v-if="task"
		class="task-banner"
		:class="[`task-banner--${task.completed ? 'done' : info?.level ?? 'later'}`]"
		role="status">
		<NcIconSvgWrapper :path="task.completed ? mdiCheckCircleOutline : mdiClipboardCheckOutline" :size="20" class="task-banner__icon" />
		<div class="task-banner__text">
			<span class="task-banner__title">{{ task.title }}</span>
			<span class="task-banner__due">
				<template v-if="task.completed">{{ t('sockless_mail', 'Done') }}</template>
				<template v-else-if="info?.level === 'overdue'">{{ t('sockless_mail', 'Overdue: due {date}', { date: info.long }) }}</template>
				<template v-else-if="info">{{ t('sockless_mail', 'Due {date}', { date: info.long }) }}</template>
				<template v-else>{{ t('sockless_mail', 'No due date') }}</template>
				<template v-if="!task.completed && info && remindText(task)"> · {{ remindText(task) }}</template>
			</span>
		</div>
		<div class="task-banner__actions">
			<NcButton v-if="!task.completed"
				size="small"
				variant="secondary"
				:disabled="busy"
				@click="setCompleted(true)">
				<template #icon>
					<NcIconSvgWrapper :path="mdiCheck" />
				</template>
				{{ t('sockless_mail', 'Mark done') }}
			</NcButton>
			<NcButton v-else
				size="small"
				variant="tertiary"
				:disabled="busy"
				@click="setCompleted(false)">
				{{ t('sockless_mail', 'Reopen') }}
			</NcButton>
			<NcActions :aria-label="t('sockless_mail', 'Task actions')" :disabled="busy">
				<NcActionButton v-if="!task.completed" close-after-click @click="dialogs.changeDue = task">
					<template #icon>
						<NcIconSvgWrapper :path="mdiCalendarEditOutline" />
					</template>
					{{ t('sockless_mail', 'Change due date…') }}
				</NcActionButton>
				<NcActionLink :href="taskUrl(task)" target="_blank" close-after-click>
					<template #icon>
						<NcIconSvgWrapper :path="mdiOpenInNew" />
					</template>
					{{ t('sockless_mail', 'Open in Tasks') }}
				</NcActionLink>
				<NcActionButton close-after-click @click="remove">
					<template #icon>
						<NcIconSvgWrapper :path="mdiDeleteOutline" />
					</template>
					{{ t('sockless_mail', 'Delete task') }}
				</NcActionButton>
			</NcActions>
		</div>
	</div>
</template>

<script setup>
import { mdiCalendarEditOutline, mdiCheck, mdiCheckCircleOutline, mdiClipboardCheckOutline, mdiDeleteOutline, mdiOpenInNew } from '@mdi/js'
import { showError, showSuccess } from '@nextcloud/dialogs/toast'
import { t } from '@nextcloud/l10n'
import NcActionButton from '@nextcloud/vue/components/NcActionButton'
import NcActionLink from '@nextcloud/vue/components/NcActionLink'
import NcActions from '@nextcloud/vue/components/NcActions'
import NcButton from '@nextcloud/vue/components/NcButton'
import NcIconSvgWrapper from '@nextcloud/vue/components/NcIconSvgWrapper'
import { computed, ref } from 'vue'
import { dialogs } from '../store/actions.js'
import { ActionError } from '../store/mailbox.js'
import { now } from '../store/clock.js'
import { deleteLinkedTask, dueInfo, remindText, taskOf, taskUrl, updateLinkedTask } from '../store/tasks.js'

/** The task made from this message, if any: what it is, when it is due, and what to do with it. */
const props = defineProps({
	/** { accountId, folderId } */
	where: { type: Object, required: true },
	message: { type: Object, required: true },
})

const task = computed(() => taskOf(props.where.accountId, props.where.folderId, props.message))
const info = computed(() => dueInfo(task.value?.due, now.value))
const busy = ref(false)

async function setCompleted(completed) {
	busy.value = true
	try {
		await updateLinkedTask(task.value.id, { completed })
	} catch (e) {
		showError(new ActionError(e).message)
	} finally {
		busy.value = false
	}
}

async function remove() {
	const title = task.value.title
	busy.value = true
	try {
		await deleteLinkedTask(task.value.id)
		showSuccess(t('sockless_mail', 'Task "{title}" deleted.', { title }))
	} catch (e) {
		showError(new ActionError(e).message)
	} finally {
		busy.value = false
	}
}
</script>

<style scoped>
.task-banner {
	display: flex;
	flex-wrap: wrap;
	align-items: center;
	gap: 8px 12px;
	margin: 8px 0;
	padding: 8px 12px;
	border: 1px solid var(--color-border);
	border-inline-start: 4px solid var(--color-primary-element);
	border-radius: var(--border-radius-large);
	background: var(--color-background-hover);
}

.task-banner--soon {
	border-inline-start-color: var(--color-element-warning);
}

.task-banner--overdue {
	border-inline-start-color: var(--color-element-error);
}

.task-banner--done {
	border-inline-start-color: var(--color-element-success);
}

.task-banner__icon {
	flex: none;
}

.task-banner__text {
	display: flex;
	flex: 1 1 200px;
	flex-direction: column;
	min-width: 0;
}

.task-banner__title {
	font-weight: 600;
	overflow-wrap: anywhere;
}

.task-banner__due {
	color: var(--color-text-maxcontrast);
}

.task-banner--overdue .task-banner__due {
	color: var(--color-error-text);
}

.task-banner--soon .task-banner__due {
	color: var(--color-warning-text);
}

.task-banner__actions {
	display: flex;
	align-items: center;
	gap: 4px;
}
</style>
