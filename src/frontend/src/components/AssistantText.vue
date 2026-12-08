<template>
	<!-- An Assistant answer as text: the little Markdown models like to answer with (bullets,
	     numbered items, bold, headings) becomes lists and paragraphs, never HTML from the model. -->
	<div class="assistant-text">
		<template v-for="(block, index) in blocks" :key="index">
			<component :is="block.list" v-if="block.list">
				<li v-for="(item, i) in block.items" :key="i">
					<template v-for="(part, j) in item" :key="j">
						<button v-if="part.cite"
							type="button"
							class="assistant-text__cite"
							:aria-label="citeLabel(part.cite)"
							:title="citeLabel(part.cite)"
							@click="emit('cite', part.cite)">
							{{ part.cite }}
						</button>
						<strong v-else-if="part.bold">{{ part.text }}</strong>
						<template v-else>
							{{ part.text }}
						</template>
					</template>
				</li>
			</component>
			<p v-else>
				<template v-for="(part, j) in block.parts" :key="j">
					<button v-if="part.cite"
						type="button"
						class="assistant-text__cite"
						:aria-label="citeLabel(part.cite)"
						:title="citeLabel(part.cite)"
						@click="emit('cite', part.cite)">
						{{ part.cite }}
					</button>
					<strong v-else-if="part.bold">{{ part.text }}</strong>
					<template v-else>
						{{ part.text }}
					</template>
				</template>
			</p>
		</template>
	</div>
</template>

<script setup>
import { t } from '@nextcloud/l10n'
import { computed } from 'vue'

const props = defineProps({
	text: { type: String, default: '' },
	/** How many numbered sources there are: "[n]" up to it becomes a button (emits cite). 0: none. */
	sources: { type: Number, default: 0 },
	/** The name of source n, for its button. */
	sourceName: { type: Function, default: null },
})

const emit = defineEmits(['cite'])

const citeLabel = (n) => props.sourceName?.(n) ?? t('sockless_mail', 'Source {n}', { n })

/** "**bold**" as strong text, "[n]" as a citation of source n, the rest as it is. */
function inline(text) {
	return text.split(/\*\*(.+?)\*\*/g)
		.map((part, i) => ({ text: part, bold: i % 2 === 1 }))
		.filter((p) => p.text)
		.flatMap((p) => p.bold || !props.sources ? [p] : citations(p.text))
}

function citations(text) {
	return text.split(/\[(\d+)\]/g).map((part, i) => {
		const n = Number(part)
		return i % 2 === 1 && n >= 1 && n <= props.sources ? { cite: n } : { text: i % 2 === 1 ? `[${part}]` : part }
	}).filter((p) => p.cite || p.text)
}

const blocks = computed(() => {
	const result = []
	for (const raw of props.text.split('\n')) {
		const line = raw.trim()
		const bullet = line.match(/^[-*•]\s+(.*)$/)
		const numbered = line.match(/^\d+[.)]\s+(.*)$/)
		const item = bullet?.[1] ?? numbered?.[1]
		const list = bullet ? 'ul' : numbered ? 'ol' : null
		const last = result[result.length - 1]
		if (item !== undefined) {
			if (last?.list === list) {
				last.items.push(inline(item))
			} else {
				result.push({ list, items: [inline(item)] })
			}
		} else if (line) {
			result.push({ parts: inline(line.replace(/^#+\s*/, '')) })
		}
	}
	return result
})
</script>

<style scoped>
.assistant-text {
	overflow-wrap: anywhere;
}

.assistant-text__cite {
	display: inline-block;
	min-width: 0;
	min-height: 0;
	margin: 0 1px;
	padding: 0 5px;
	border: none;
	border-radius: var(--border-radius-pill, 10px);
	background: var(--color-primary-element-light);
	color: var(--color-primary-element-light-text);
	font-size: 0.8em;
	line-height: 1.5;
	vertical-align: super;
	cursor: pointer;
}

.assistant-text p,
.assistant-text ul,
.assistant-text ol {
	margin: 6px 0 0;
}

.assistant-text ul,
.assistant-text ol {
	padding-inline-start: 20px;
}

.assistant-text ul {
	list-style: disc;
}

.assistant-text ol {
	list-style: decimal;
}
</style>
