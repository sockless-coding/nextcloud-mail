<template>
	<NcDialog :name="t('sockless_mail', 'Image senders')"
		:open="true"
		size="normal"
		@update:open="(open) => !open && emit('close')">
		<p class="image-senders__hint">
			{{ t('sockless_mail', 'Remote images in mail from these senders load without asking, through the image proxy. A domain covers its subdomains. Mail that fails sender verification or looks suspicious is never shown with images automatically.') }}
		</p>
		<form class="image-senders__add" @submit.prevent="add">
			<NcTextField v-model="draft"
				:label="t('sockless_mail', 'Email address or domain')"
				:placeholder="t('sockless_mail', 'news@example.com or example.com')"
				:disabled="adding" />
			<NcButton type="submit" :disabled="adding || !draft.trim()">
				{{ t('sockless_mail', 'Add') }}
			</NcButton>
		</form>
		<div v-if="loading" class="image-senders__center">
			<NcLoadingIcon :size="32" />
		</div>
		<p v-else-if="error" class="image-senders__hint">
			{{ error }}
		</p>
		<p v-else-if="senders.length === 0" class="image-senders__hint">
			{{ t('sockless_mail', 'No image senders yet. Use "Always show images" on a message to add one.') }}
		</p>
		<ul v-else class="image-senders__list">
			<li v-for="sender in senders" :key="sender">
				<span>{{ sender }}</span>
				<NcButton variant="tertiary"
					:aria-label="t('sockless_mail', 'Remove {sender}', { sender })"
					:title="t('sockless_mail', 'Remove {sender}', { sender })"
					@click="remove(sender)">
					<template #icon>
						<NcIconSvgWrapper :path="mdiDeleteOutline" :size="18" />
					</template>
				</NcButton>
			</li>
		</ul>
	</NcDialog>
</template>

<script setup>
import { mdiDeleteOutline } from '@mdi/js'
import { showError } from '@nextcloud/dialogs/toast'
import { t } from '@nextcloud/l10n'
import NcButton from '@nextcloud/vue/components/NcButton'
import NcDialog from '@nextcloud/vue/components/NcDialog'
import NcIconSvgWrapper from '@nextcloud/vue/components/NcIconSvgWrapper'
import NcLoadingIcon from '@nextcloud/vue/components/NcLoadingIcon'
import NcTextField from '@nextcloud/vue/components/NcTextField'
import { onMounted, ref } from 'vue'
import { addImageSender, listImageSenders, removeImageSender } from '../store/senders.js'

const emit = defineEmits(['close'])

const senders = ref([])
const loading = ref(true)
const error = ref(null)
const draft = ref('')
const adding = ref(false)

onMounted(async () => {
	try {
		senders.value = await listImageSenders()
	} catch (e) {
		error.value = t('sockless_mail', 'Could not load the image senders: {error}', { error: e.message })
	} finally {
		loading.value = false
	}
})

async function add() {
	const sender = draft.value.trim()
	adding.value = true
	try {
		const added = await addImageSender(sender)
		if (!senders.value.includes(added)) {
			senders.value = [...senders.value, added].sort()
		}
		draft.value = ''
	} catch (e) {
		showError(t('sockless_mail', 'Could not add {sender}: {error}', { sender, error: e.message }))
	} finally {
		adding.value = false
	}
}

async function remove(sender) {
	try {
		await removeImageSender(sender)
		senders.value = senders.value.filter((s) => s !== sender)
	} catch (e) {
		showError(t('sockless_mail', 'Could not remove {sender}: {error}', { sender, error: e.message }))
	}
}
</script>

<style scoped>
.image-senders__hint {
	margin-block: 8px;
	color: var(--color-text-maxcontrast);
}

.image-senders__add {
	display: flex;
	align-items: flex-end;
	gap: 8px;
	margin-block: 8px 12px;
}

.image-senders__center {
	display: flex;
	justify-content: center;
	padding: 16px;
}

.image-senders__list {
	margin-block-end: 12px;
}

.image-senders__list li {
	display: flex;
	align-items: center;
	justify-content: space-between;
	gap: 8px;
	padding-inline-start: 4px;
	border-bottom: 1px solid var(--color-border);
}
</style>
