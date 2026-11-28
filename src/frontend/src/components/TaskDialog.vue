<template>
	<!-- Closing goes through NcDialog's buttons (see AccountDialog.vue for why). -->
	<NcDialog :name="t('sockless_mail', 'Create task')"
		:open="true"
		size="small"
		:buttons="buttons"
		@update:open="(open) => !open && emit('close')">
		<NcLoadingIcon v-if="loading" :size="32" />
		<template v-else>
			<div v-if="!writableLists.length" class="task-dialog">
				<NcNoteCard type="info"
					:text="lists.length
						? t('sockless_mail', 'Your task lists are read-only here (Deck boards cannot take new tasks this way). Create a task list to add tasks to.')
						: t('sockless_mail', 'You have no task list yet. Create one to add tasks to.')" />
				<form class="task-dialog__new-list" @submit.prevent="makeList">
					<NcTextField v-model="newListName"
						:label="t('sockless_mail', 'Name of the task list')"
						:error="!!fieldErrors.name"
						:helper-text="fieldErrors.name"
						autocomplete="off" />
					<NcButton type="submit" :disabled="creatingList || !newListName.trim()">
						{{ t('sockless_mail', 'Create task list') }}
					</NcButton>
				</form>
			</div>
			<div v-else class="task-dialog">
				<NcTextField v-model="title"
					:label="t('sockless_mail', 'Title')"
					:error="!!fieldErrors.title"
					:helper-text="fieldErrors.title"
					autocomplete="off" />
				<NcSelect v-if="writableLists.length > 1"
					v-model="list"
					:options="writableLists"
					label="name"
					:clearable="false"
					:input-label="t('sockless_mail', 'Task list')" />

				<DuePicker v-model="due" v-model:remind="remind" :error="fieldErrors.due || fieldErrors.remind" />

				<NcCheckboxRadioSwitch v-model="includeText">
					{{ t('sockless_mail', 'Include the message text in the notes') }}
				</NcCheckboxRadioSwitch>
			</div>
			<NcNoteCard v-if="saveError" type="error" :text="saveError" />
		</template>
	</NcDialog>
</template>

<script setup>
import { showError, showSuccess } from '@nextcloud/dialogs/toast'
import { t } from '@nextcloud/l10n'
import NcButton from '@nextcloud/vue/components/NcButton'
import NcCheckboxRadioSwitch from '@nextcloud/vue/components/NcCheckboxRadioSwitch'
import NcDialog from '@nextcloud/vue/components/NcDialog'
import NcLoadingIcon from '@nextcloud/vue/components/NcLoadingIcon'
import NcNoteCard from '@nextcloud/vue/components/NcNoteCard'
import NcSelect from '@nextcloud/vue/components/NcSelect'
import NcTextField from '@nextcloud/vue/components/NcTextField'
import { computed, onMounted, ref } from 'vue'
import { ActionError } from '../store/mailbox.js'
import { createTask, createTaskList, loadTasks, preferredList, preferredRemind, rememberLinked, taskUrl } from '../store/tasks.js'
import DuePicker from './DuePicker.vue'

const props = defineProps({
	/** { where, message } from dialogs.createTask */
	request: { type: Object, required: true },
})
const emit = defineEmits(['close'])

const loading = ref(true)
const lists = ref([])
const list = ref(null)
const title = ref(props.request.message.subject || '')
const due = ref(null)
const remind = ref(preferredRemind())
const includeText = ref(true)
const saveError = ref('')
const fieldErrors = ref({})
const newListName = ref(t('sockless_mail', 'Tasks'))
const creatingList = ref(false)

const writableLists = computed(() => lists.value.filter((l) => l.writable))

onMounted(async () => {
	// Fresh lists: one may have been added in Tasks since the page loaded.
	const state = await loadTasks()
	lists.value = state.lists
	list.value = preferredList(state.lists)
	loading.value = false
})

async function makeList() {
	creatingList.value = true
	saveError.value = ''
	fieldErrors.value = {}
	try {
		const created = await createTaskList(newListName.value.trim())
		lists.value = [...lists.value, created]
		list.value = created
	} catch (e) {
		const error = new ActionError(e)
		fieldErrors.value = error.fieldErrors
		saveError.value = error.fieldErrors.name ? '' : error.message
	} finally {
		creatingList.value = false
	}
}

const buttons = computed(() => [
	{ label: t('sockless_mail', 'Cancel') },
	{
		label: t('sockless_mail', 'Create task'),
		variant: 'primary',
		disabled: loading.value || !list.value || !title.value.trim(),
		callback: async () => {
			saveError.value = ''
			fieldErrors.value = {}
			const { where, message } = props.request
			try {
				const created = await createTask(where, message.id, {
					calendarId: list.value.id,
					title: title.value,
					due: due.value,
					remind: due.value ? remind.value : 'none',
					includeText: includeText.value,
				})
				if (created.link) {
					rememberLinked(created.link)
				}
				const url = taskUrl(created)
				showSuccess(t('sockless_mail', 'Task created in {list}. Click to open it in Tasks.', { list: list.value.name }), {
					timeout: 8000,
					onClick: () => window.open(url, '_blank', 'noopener'),
				})
			} catch (e) {
				const error = new ActionError(e)
				fieldErrors.value = error.fieldErrors
				if (error.code === 'tasks_unavailable') {
					showError(error.message)
					loadTasks()
					return
				}
				saveError.value = error.fieldErrors.title || error.fieldErrors.due || error.fieldErrors.remind ? '' : error.message
				return false
			}
		},
	},
])
</script>

<style scoped>
.task-dialog {
	display: flex;
	flex-direction: column;
	gap: 12px;
}

.task-dialog__new-list {
	display: flex;
	flex-wrap: wrap;
	align-items: flex-end;
	gap: 8px;
}

.task-dialog__new-list > :first-child {
	flex: 1 1 200px;
}
</style>
