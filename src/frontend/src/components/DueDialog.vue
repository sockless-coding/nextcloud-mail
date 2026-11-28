<template>
	<!-- Closing goes through NcDialog's buttons (see AccountDialog.vue for why). -->
	<NcDialog :name="t('sockless_mail', 'Change due date')"
		:open="true"
		size="small"
		:buttons="buttons"
		@update:open="(open) => !open && emit('close')">
		<p class="due-dialog__title">
			{{ task.title }}
		</p>
		<DuePicker v-model="due" v-model:remind="remind" :error="fieldErrors.due || fieldErrors.remind" />
		<NcNoteCard v-if="saveError" type="error" :text="saveError" />
	</NcDialog>
</template>

<script setup>
import { t } from '@nextcloud/l10n'
import NcDialog from '@nextcloud/vue/components/NcDialog'
import NcNoteCard from '@nextcloud/vue/components/NcNoteCard'
import { computed, ref } from 'vue'
import { ActionError } from '../store/mailbox.js'
import { remindOf, updateLinkedTask } from '../store/tasks.js'
import DuePicker from './DuePicker.vue'

const props = defineProps({
	/** A task of linkedState.list. */
	task: { type: Object, required: true },
})
const emit = defineEmits(['close'])

const due = ref(props.task.due)
const remind = ref(remindOf(props.task))
const saving = ref(false)
const saveError = ref('')
const fieldErrors = ref({})

const buttons = computed(() => [
	{ label: t('sockless_mail', 'Cancel') },
	{
		label: t('sockless_mail', 'Save'),
		variant: 'primary',
		disabled: saving.value,
		callback: async () => {
			saving.value = true
			saveError.value = ''
			fieldErrors.value = {}
			try {
				await updateLinkedTask(props.task.id, due.value ? { due: due.value, remind: remind.value } : { clearDue: true, remind: 'none' })
			} catch (e) {
				const error = new ActionError(e)
				fieldErrors.value = error.fieldErrors
				saveError.value = error.fieldErrors.due || error.fieldErrors.remind ? '' : error.message
				return false
			} finally {
				saving.value = false
			}
		},
	},
])
</script>

<style scoped>
.due-dialog__title {
	margin: 0 0 12px;
	font-weight: 600;
	overflow-wrap: anywhere;
}
</style>
