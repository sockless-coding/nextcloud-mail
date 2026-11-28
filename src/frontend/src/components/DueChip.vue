<template>
	<span v-if="task && !task.completed"
		class="due-chip"
		:class="`due-chip--${info?.level ?? 'none'}`"
		:title="title">
		<NcIconSvgWrapper :path="mdiClipboardCheckOutline" :size="14" inline />
		<span v-if="info" class="due-chip__text">{{ info.short }}</span>
		<span class="hidden-visually">{{ title }}</span>
	</span>
</template>

<script setup>
import { mdiClipboardCheckOutline } from '@mdi/js'
import { t } from '@nextcloud/l10n'
import NcIconSvgWrapper from '@nextcloud/vue/components/NcIconSvgWrapper'
import { computed } from 'vue'
import { now } from '../store/clock.js'
import { dueInfo } from '../store/tasks.js'

/** An open task of a list row: when it is due, amber within a day, red when overdue. */
const props = defineProps({
	/** A task of linkedState.list, or null. */
	task: { type: Object, default: null },
})

const info = computed(() => dueInfo(props.task?.due, now.value))

const title = computed(() => {
	const task = props.task
	if (!task) {
		return ''
	}
	if (!info.value) {
		return t('sockless_mail', 'Task: {title}', { title: task.title })
	}
	return info.value.level === 'overdue'
		? t('sockless_mail', 'Task: {title}, overdue: due {date}', { title: task.title, date: info.value.long })
		: t('sockless_mail', 'Task: {title}, due {date}', { title: task.title, date: info.value.long })
})
</script>

<style scoped>
.due-chip {
	display: inline-flex;
	flex: none;
	align-items: center;
	gap: 2px;
	height: 18px;
	padding: 0 6px;
	border-radius: 9px;
	background: var(--color-background-dark);
	color: var(--color-main-text);
	font-size: 12px;
	line-height: 18px;
	white-space: nowrap;
}

.due-chip--none {
	padding: 0 3px;
}

.due-chip--soon {
	/* Since Nextcloud 32 these are light tints, with a matching text color, in every theme. */
	background: var(--color-warning);
	color: var(--color-warning-text);
}

.due-chip--overdue {
	background: var(--color-error);
	color: var(--color-error-text);
	font-weight: 600;
}
</style>
