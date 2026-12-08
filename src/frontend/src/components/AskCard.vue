<template>
	<!-- A question about the search results shown (phase 29d): the Assistant answers from the first
	     results and cites them as [1], [2], …; a citation opens that message. -->
	<section class="ask-card" :aria-label="t('sockless_mail', 'Ask about these results')">
		<form class="ask-card__form" @submit.prevent="ask">
			<AssistantIcon :size="20" />
			<input ref="input"
				v-model="question"
				class="ask-card__question"
				type="text"
				:maxlength="500"
				:aria-label="t('sockless_mail', 'Your question')"
				:placeholder="t('sockless_mail', 'Ask about these messages, like “When does the lease end?”')">
			<NcButton type="submit" variant="primary" size="small" :disabled="!question.trim() || working">
				{{ t('sockless_mail', 'Ask') }}
			</NcButton>
			<button type="button"
				class="ask-card__close"
				:aria-label="t('sockless_mail', 'Close')"
				:title="t('sockless_mail', 'Close')"
				@click="closeAsk">
				<NcIconSvgWrapper :path="mdiClose" :size="18" />
			</button>
		</form>
		<p class="ask-card__hint">
			{{ n('sockless_mail', 'The answer comes from the first result, sent to the Assistant.', 'The answer comes from the first {count} results, sent to the Assistant.', Math.min(hits.length, MAX_ANSWER_SOURCES), { count: Math.min(hits.length, MAX_ANSWER_SOURCES) }) }}
		</p>
		<AssistantCard v-if="askState.entry"
			:entry="askState.entry"
			:title="t('sockless_mail', 'Answer')"
			:working-text="t('sockless_mail', 'The Assistant is reading the messages …')"
			:close-label="t('sockless_mail', 'Close the answer')"
			:copy-text="askState.entry.output ?? ''"
			:copy-label="t('sockless_mail', 'Copy the answer')"
			@close="closeAsk"
			@retry="ask">
			<AssistantText :text="askState.entry.output ?? ''"
				:sources="askState.sources.length"
				:source-name="sourceName"
				@cite="openSource" />
			<ol class="ask-card__sources">
				<li v-for="(source, index) in askState.sources" :key="index" :class="{ 'ask-card__source--skipped': askState.skipped.includes(index + 1) }">
					<button type="button" class="ask-card__source" @click="openSource(index + 1)">
						{{ source.message.subject || t('sockless_mail', '(no subject)') }}
					</button>
					<span v-if="askState.skipped.includes(index + 1)" class="ask-card__skipped">
						{{ t('sockless_mail', 'not read: encrypted or gone') }}
					</span>
				</li>
			</ol>
		</AssistantCard>
	</section>
</template>

<script setup>
import { mdiClose } from '@mdi/js'
import { n, t } from '@nextcloud/l10n'
import NcButton from '@nextcloud/vue/components/NcButton'
import NcIconSvgWrapper from '@nextcloud/vue/components/NcIconSvgWrapper'
import { computed, nextTick, onMounted, ref } from 'vue'
import { askAboutResults, askState, closeAsk, isWorking, MAX_ANSWER_SOURCES } from '../store/assistant.js'
import { openMessage } from '../store/mailbox.js'
import AssistantCard from './AssistantCard.vue'
import AssistantIcon from './AssistantIcon.vue'
import AssistantText from './AssistantText.vue'

const props = defineProps({
	/** The search results shown, best first ({ accountId, folderId, message }). */
	hits: { type: Array, required: true },
	/** What to start the question with (the description or the search). */
	initial: { type: String, default: '' },
})

const input = ref(null)
const question = ref(askState.question || props.initial)
const working = computed(() => isWorking(askState.entry))

function ask() {
	if (question.value.trim()) {
		askAboutResults(question.value.trim(), props.hits)
	}
}

const sourceName = (number) => {
	const subject = askState.sources[number - 1]?.message.subject
	return subject ? t('sockless_mail', 'Open source {n}: {subject}', { n: number, subject }) : t('sockless_mail', 'Source {n}', { n: number })
}

function openSource(number) {
	const hit = askState.sources[number - 1]
	if (hit) {
		openMessage({ accountId: hit.accountId, folderId: hit.folderId }, hit.message.id)
	}
}

onMounted(async () => {
	await nextTick()
	input.value?.focus()
	input.value?.select()
})
</script>

<style scoped>
.ask-card {
	margin: 0 12px 8px;
}

.ask-card__form {
	display: flex;
	align-items: center;
	gap: 8px;
	padding: 4px 4px 4px 10px;
	border: 1px solid var(--color-border-maxcontrast);
	border-radius: var(--border-radius-element, 8px);
}

.ask-card__question {
	flex: 1;
	min-width: 0;
	margin: 0;
	border: 0;
	background: none;
	box-shadow: none;
	outline: none;
}

.ask-card__close {
	min-width: 0;
	min-height: 0;
	margin: 0;
	padding: 4px;
	border: 0;
	background: none;
}

.ask-card__hint {
	margin: 4px 2px 8px;
	color: var(--color-text-maxcontrast);
	font-size: 0.9em;
}

.ask-card__sources {
	margin: 10px 0 0 20px;
	font-size: 0.9em;
}

.ask-card__source {
	min-height: 0;
	margin: 0;
	padding: 0;
	border: 0;
	background: none;
	color: var(--color-primary-element);
	text-align: start;
	text-decoration: underline;
	cursor: pointer;
}

.ask-card__source--skipped .ask-card__source {
	color: var(--color-text-maxcontrast);
}

.ask-card__skipped {
	margin-inline-start: 6px;
	color: var(--color-text-maxcontrast);
}
</style>
