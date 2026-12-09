<template>
	<!-- The chat with the mailbox (store/mailChat.js): questions, and the Assistant's answers
	     from the messages it found, with numbered citations that open them. -->
	<section class="mail-chat" :aria-label="t('sockless_mail', 'Ask your mail')">
		<div ref="log" class="mail-chat__log" aria-live="polite">
			<div v-if="!chatState.turns.length" class="mail-chat__intro">
				<AssistantIcon :size="32" />
				<h3>{{ t('sockless_mail', 'Ask your mail') }}</h3>
				<p>{{ t('sockless_mail', 'Ask a question in your own words. The Assistant searches all your accounts and answers from the messages it finds, with links to them.') }}</p>
				<div class="mail-chat__examples">
					<button v-for="example in EXAMPLES"
						:key="example"
						type="button"
						class="mail-chat__example"
						@click="ask(example)">
						{{ example }}
					</button>
				</div>
			</div>

			<article v-for="turn in chatState.turns" :key="turn.id" class="mail-chat__turn">
				<p class="mail-chat__question">
					{{ turn.question }}
				</p>
				<div class="mail-chat__answer">
					<AssistantIcon class="mail-chat__avatar" :size="20" />
					<div class="mail-chat__body">
						<div v-if="turn.status === 'searching' || turn.status === 'answering'" class="mail-chat__working" role="status">
							<NcLoadingIcon :size="18" />
							<span>
								<template v-if="turn.status === 'searching'">
									{{ turn.query ? t('sockless_mail', 'Searching your mail …') : t('sockless_mail', 'Working out what to look for …') }}
								</template>
								<template v-else>
									{{ n('sockless_mail', 'Reading {count} message …', 'Reading {count} messages …', turn.sources.length, { count: turn.sources.length }) }}
								</template>
								<span v-if="slow(turn)" class="mail-chat__hint">
									<br>{{ t('sockless_mail', 'The Assistant is busy or runs its tasks in the background on this server. This can take a few minutes.') }}
								</span>
							</span>
							<NcButton variant="tertiary" size="small" @click="removeTurn(turn)">
								{{ t('sockless_mail', 'Cancel') }}
							</NcButton>
						</div>

						<template v-else-if="turn.status === 'done'">
							<AssistantText :text="turn.entry.output ?? ''"
								:sources="turn.sources.length"
								:source-name="(number) => sourceName(turn, number)"
								@cite="(number) => openSource(turn, number)" />
							<ol class="mail-chat__sources">
								<li v-for="(source, index) in turn.sources" :key="index" :class="{ 'mail-chat__source--skipped': turn.entry.skipped?.includes(index + 1) }">
									<button type="button" class="mail-chat__source" @click="openSource(turn, index + 1)">
										<span class="mail-chat__source-subject">{{ source.message.subject || t('sockless_mail', '(no subject)') }}</span>
										<span class="mail-chat__source-meta">{{ sender(source) }} · {{ formatDate(source.message.date) }}</span>
									</button>
								</li>
							</ol>
							<div class="mail-chat__actions">
								<button type="button" class="assistant-card__text-button" @click="emit('show', turn)">
									{{ t('sockless_mail', 'Show these messages') }}
								</button>
								<button type="button" class="assistant-card__text-button" @click="copy(turn)">
									{{ t('sockless_mail', 'Copy') }}
								</button>
							</div>
						</template>

						<div v-else-if="turn.status === 'empty'" class="mail-chat__stopped">
							<span>{{ t('sockless_mail', 'No messages about this were found. Try other words, or search with the Search tab.') }}</span>
							<code v-if="turn.query" class="mail-chat__query">{{ turn.query }}</code>
						</div>

						<div v-else class="mail-chat__stopped" role="alert">
							<span>{{ turn.error || t('sockless_mail', 'The Assistant could not do this.') }}</span>
							<NcButton variant="secondary" size="small" @click="retryTurn(turn)">
								{{ t('sockless_mail', 'Try again') }}
							</NcButton>
						</div>
					</div>
				</div>
			</article>
		</div>

		<form class="mail-chat__form" @submit.prevent="send">
			<textarea ref="input"
				v-model="question"
				class="mail-chat__input"
				rows="1"
				:maxlength="500"
				:aria-label="t('sockless_mail', 'Your question')"
				:placeholder="chatState.turns.length ? t('sockless_mail', 'Ask a follow-up question …') : t('sockless_mail', 'Ask anything about your mail …')"
				@keydown.enter.exact.prevent="send" />
			<NcButton type="submit" variant="primary" :disabled="!question.trim() || chatWorking()">
				{{ t('sockless_mail', 'Ask') }}
			</NcButton>
		</form>
		<p class="mail-chat__footer">
			<span>{{ t('sockless_mail', 'The messages found are sent to the Assistant to answer. Encrypted mail never is.') }}</span>
			<button v-if="chatState.turns.length" type="button" class="assistant-card__text-button" @click="clearChat">
				{{ t('sockless_mail', 'New chat') }}
			</button>
		</p>
	</section>
</template>

<script setup>
import { showError, showSuccess } from '@nextcloud/dialogs/toast'
import { n, t } from '@nextcloud/l10n'
import NcButton from '@nextcloud/vue/components/NcButton'
import NcLoadingIcon from '@nextcloud/vue/components/NcLoadingIcon'
import { nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { openMessage } from '../store/mailbox.js'
import { askMailbox, chatState, chatWorking, clearChat, removeTurn, retryTurn } from '../store/mailChat.js'
import AssistantIcon from './AssistantIcon.vue'
import AssistantText from './AssistantText.vue'

const emit = defineEmits(['open', 'show'])

const EXAMPLES = [
	t('sockless_mail', 'Which invoices did I get last month?'),
	t('sockless_mail', 'When is my next flight?'),
	t('sockless_mail', 'What did we agree on in the last meeting?'),
]

/** After this long a task is probably waiting for Nextcloud's background jobs. */
const SLOW_AFTER_MS = 15_000

const log = ref(null)
const input = ref(null)
const question = ref('')
const now = ref(Date.now())
const clock = window.setInterval(() => { now.value = Date.now() }, 5000)
onBeforeUnmount(() => window.clearInterval(clock))

const slow = (turn) => {
	const entry = turn.status === 'answering' ? turn.entry : turn.search
	return !!entry && now.value - entry.startedAt > SLOW_AFTER_MS
}

function ask(text) {
	question.value = ''
	askMailbox(text)
}

function send() {
	if (question.value.trim() && !chatWorking()) {
		ask(question.value)
	}
}

const sender = (hit) => {
	const from = hit.message.from?.[0]
	return from?.name || from?.address || ''
}

const formatDate = (date) => date ? new Date(date).toLocaleDateString(undefined, { year: 'numeric', month: 'short', day: 'numeric' }) : ''

function sourceName(turn, number) {
	const subject = turn.sources[number - 1]?.message.subject
	return subject ? t('sockless_mail', 'Open source {n}: {subject}', { n: number, subject }) : t('sockless_mail', 'Source {n}', { n: number })
}

function openSource(turn, number) {
	const hit = turn.sources[number - 1]
	if (hit) {
		openMessage({ accountId: hit.accountId, folderId: hit.folderId }, hit.message.id)
		emit('open')
	}
}

async function copy(turn) {
	try {
		await navigator.clipboard.writeText(turn.entry?.output ?? '')
		showSuccess(t('sockless_mail', 'Copied'))
	} catch {
		showError(t('sockless_mail', 'Could not copy'))
	}
}

// The newest turn stays in view while it changes.
watch(() => chatState.turns.map((turn) => `${turn.id}:${turn.status}`).join(), async () => {
	await nextTick()
	log.value?.scrollTo({ top: log.value.scrollHeight, behavior: 'smooth' })
})

// The question box grows with its text, up to a few lines.
watch(question, async () => {
	await nextTick()
	const el = input.value
	if (el) {
		el.style.height = 'auto'
		el.style.height = `${Math.min(el.scrollHeight, 120)}px`
	}
})

onMounted(async () => {
	await nextTick()
	input.value?.focus()
	if (log.value) {
		log.value.scrollTop = log.value.scrollHeight
	}
})
</script>

<style scoped>
.mail-chat {
	display: flex;
	flex-direction: column;
	min-height: 0;
	height: min(560px, calc(100vh - 220px));
}

.mail-chat__log {
	flex: 1;
	min-height: 0;
	overflow-y: auto;
	padding: 4px 2px 12px;
}

.mail-chat__intro {
	display: flex;
	flex-direction: column;
	align-items: center;
	gap: 6px;
	max-width: 440px;
	margin: 16px auto 0;
	text-align: center;
}

.mail-chat__intro h3 {
	margin: 4px 0 0;
	font-size: 18px;
	font-weight: 600;
}

.mail-chat__intro p {
	margin: 0;
	color: var(--color-text-maxcontrast);
}

.mail-chat__examples {
	display: flex;
	flex-direction: column;
	align-items: stretch;
	gap: 6px;
	width: 100%;
	margin-top: 12px;
}

.mail-chat__example {
	min-height: 36px;
	margin: 0;
	padding: 6px 12px;
	border: 1px solid var(--color-border);
	border-radius: var(--border-radius-element, 8px);
	background: var(--color-main-background);
	color: var(--color-main-text);
	font: inherit;
	text-align: start;
	cursor: pointer;
}

.mail-chat__example:hover,
.mail-chat__example:focus-visible {
	border-color: var(--color-primary-element);
	background: var(--color-primary-element-light);
}

.mail-chat__turn {
	display: flex;
	flex-direction: column;
	gap: 8px;
	margin-top: 14px;
}

.mail-chat__question {
	align-self: flex-end;
	max-width: 85%;
	margin: 0;
	padding: 8px 12px;
	border-radius: 14px 14px 4px 14px;
	background: var(--color-primary-element);
	color: var(--color-primary-element-text);
	white-space: pre-wrap;
	overflow-wrap: anywhere;
}

.mail-chat__answer {
	display: flex;
	align-items: flex-start;
	gap: 8px;
	max-width: 100%;
}

.mail-chat__avatar {
	flex: none;
	margin-top: 8px;
}

.mail-chat__body {
	flex: 1;
	min-width: 0;
	padding: 8px 12px;
	border-radius: 14px 14px 14px 4px;
	background: var(--color-background-dark);
	overflow-wrap: anywhere;
}

.mail-chat__working,
.mail-chat__stopped {
	display: flex;
	align-items: center;
	flex-wrap: wrap;
	gap: 8px 12px;
}

.mail-chat__working > span,
.mail-chat__stopped > span {
	flex: 1;
	min-width: 12em;
}

.mail-chat__hint {
	color: var(--color-text-maxcontrast);
	font-size: 13px;
}

.mail-chat__query {
	padding: 2px 6px;
	border-radius: 4px;
	background: var(--color-main-background);
	font-size: 13px;
}

.mail-chat__sources {
	margin: 10px 0 0;
	padding-inline-start: 22px;
	font-size: 13px;
}

.mail-chat__source {
	display: flex;
	flex-direction: column;
	align-items: flex-start;
	min-height: 0;
	margin: 0 0 4px;
	padding: 2px 4px;
	border: 0;
	border-radius: 4px;
	background: none;
	color: var(--color-main-text);
	font: inherit;
	text-align: start;
	cursor: pointer;
}

.mail-chat__source:hover,
.mail-chat__source:focus-visible {
	background: var(--color-background-hover);
}

.mail-chat__source-subject {
	color: var(--color-primary-element-light-text, var(--color-primary-element));
	font-weight: 600;
}

.mail-chat__source-meta {
	color: var(--color-text-maxcontrast);
}

.mail-chat__source--skipped .mail-chat__source-subject {
	color: var(--color-text-maxcontrast);
	text-decoration: line-through;
}

.mail-chat__actions {
	display: flex;
	flex-wrap: wrap;
	gap: 4px;
	margin: 6px 0 0 -10px;
}

.mail-chat__form {
	display: flex;
	align-items: flex-end;
	gap: 8px;
	padding: 6px 6px 6px 12px;
	border: 1px solid var(--color-border-maxcontrast);
	border-radius: var(--border-radius-large, 12px);
	background: var(--color-main-background);
}

.mail-chat__form:focus-within {
	border-color: var(--color-primary-element);
	box-shadow: 0 0 0 1px var(--color-primary-element);
}

.mail-chat__input {
	flex: 1;
	min-width: 0;
	min-height: 34px;
	max-height: 120px;
	margin: 0;
	padding: 6px 0;
	border: 0;
	outline: none;
	background: none;
	box-shadow: none;
	color: var(--color-main-text);
	font: inherit;
	resize: none;
}

.mail-chat__footer {
	display: flex;
	align-items: center;
	gap: 8px;
	margin: 6px 2px 0;
	color: var(--color-text-maxcontrast);
	font-size: 12px;
}

.mail-chat__footer span {
	flex: 1;
}
</style>
