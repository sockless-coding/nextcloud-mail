<template>
	<fieldset class="due-picker">
		<legend>{{ t('sockless_mail', 'Due') }}</legend>
		<div class="due-picker__quick">
			<button v-for="option in QUICK"
				:key="option.id"
				type="button"
				class="due-picker__chip"
				:class="{ 'due-picker__chip--active': quick === option.id }"
				:aria-pressed="String(quick === option.id)"
				@click="pick(option)">
				{{ option.label }}
			</button>
		</div>
		<div v-if="dueDate" class="due-picker__when">
			<NcDateTimePickerNative v-model="dueDate"
				type="date"
				:label="t('sockless_mail', 'Date')"
				@update:model-value="quick = 'date'" />
			<NcCheckboxRadioSwitch v-model="withTime">
				{{ t('sockless_mail', 'At a time') }}
			</NcCheckboxRadioSwitch>
			<NcDateTimePickerNative v-if="withTime"
				v-model="dueTime"
				type="time"
				:label="t('sockless_mail', 'Time')" />
		</div>
		<NcSelect v-if="dueDate && remind !== undefined"
			v-model="remindOption"
			class="due-picker__remind"
			:options="remindOptions"
			label="label"
			:clearable="false"
			:searchable="false"
			:input-label="t('sockless_mail', 'Remind me')" />
		<p v-if="error" class="due-picker__error">
			{{ error }}
		</p>
	</fieldset>
</template>

<script setup>
import { getCanonicalLocale, getFirstDay, t } from '@nextcloud/l10n'
import NcCheckboxRadioSwitch from '@nextcloud/vue/components/NcCheckboxRadioSwitch'
import NcDateTimePickerNative from '@nextcloud/vue/components/NcDateTimePickerNative'
import NcSelect from '@nextcloud/vue/components/NcSelect'
import { computed, ref, watch } from 'vue'

/**
 * A task's due date: quick picks or a date with an optional time. The value is "yyyy-MM-dd"
 * for a day, the moment in UTC (ISO 8601) with a time, or null for none: the browser knows the
 * user's zone, the server does not.
 */
const model = defineModel({ type: String, default: null })
/** "none", or minutes before the due time as a string ("0", "60", "1440"); leave unbound for no choice. */
const remind = defineModel('remind', { type: String, default: undefined })
defineProps({
	error: { type: String, default: '' },
})

const DAY = 24 * 60 * 60 * 1000

function today() {
	const now = new Date()
	return new Date(now.getFullYear(), now.getMonth(), now.getDate())
}

/** The first day of next week, by the user's locale (Monday or Sunday). */
function nextWeek() {
	const start = today()
	const ahead = (getFirstDay() - start.getDay() + 7) % 7 || 7
	return new Date(start.getTime() + ahead * DAY)
}

/** The coming Friday: next week's when today is Friday. */
function friday() {
	const start = today()
	const ahead = (5 - start.getDay() + 7) % 7 || 7
	return new Date(start.getTime() + ahead * DAY)
}

const locale = getCanonicalLocale()
const timeFormat = new Intl.DateTimeFormat(locale, { hour: 'numeric', minute: '2-digit' })
const weekdayFormat = new Intl.DateTimeFormat(locale, { weekday: 'long' })
const clock = (hours) => timeFormat.format(new Date(2000, 0, 1, hours, 0))

/** Quick picks; those with an hour set a time of day too (the user can still change or drop it). */
const QUICK = [
	{ id: 'none', label: t('sockless_mail', 'No due date'), date: () => null },
	{ id: 'today', label: t('sockless_mail', 'Today {time}', { time: clock(17) }), date: today, hour: 17 },
	{ id: 'tomorrow', label: t('sockless_mail', 'Tomorrow {time}', { time: clock(9) }), date: () => new Date(today().getTime() + DAY), hour: 9 },
	// Tomorrow already says it on Thursdays.
	...(friday().getTime() - today().getTime() > DAY
		? [{ id: 'friday', label: t('sockless_mail', '{weekday} {time}', { weekday: weekdayFormat.format(friday()), time: clock(9) }), date: friday, hour: 9 }]
		: []),
	{ id: 'nextWeek', label: t('sockless_mail', 'Next week'), date: nextWeek, hour: 9 },
	{ id: 'date', label: t('sockless_mail', 'Pick a date'), date: () => new Date(today().getTime() + DAY) },
]

const remindOptions = computed(() => [
	{ id: 'none', label: t('sockless_mail', 'No reminder') },
	{ id: '0', label: withTime.value ? t('sockless_mail', 'At the due time') : t('sockless_mail', 'On the day, at {time}', { time: clock(9) }) },
	{ id: '15', label: t('sockless_mail', '15 minutes before') },
	{ id: '60', label: t('sockless_mail', '1 hour before') },
	{ id: '1440', label: t('sockless_mail', '1 day before') },
])

const remindOption = computed({
	get: () => remindOptions.value.find((o) => o.id === remind.value) ?? remindOptions.value[0],
	set: (option) => {
		remind.value = option.id
	},
})

const quick = ref('none')
const dueDate = ref(null)
const withTime = ref(false)
const dueTime = ref(new Date(2000, 0, 1, 9, 0))

// Start from the value given (changing a due date): shown as a picked date.
if (model.value) {
	const allDay = /^\d{4}-\d{2}-\d{2}$/.test(model.value)
	const at = allDay ? new Date(`${model.value}T00:00:00`) : new Date(model.value)
	if (!Number.isNaN(at.getTime())) {
		quick.value = 'date'
		dueDate.value = new Date(at.getFullYear(), at.getMonth(), at.getDate())
		withTime.value = !allDay
		if (!allDay) {
			dueTime.value = new Date(2000, 0, 1, at.getHours(), at.getMinutes())
		}
	}
}

function pick(option) {
	quick.value = option.id
	// "Pick a date" keeps a date (and time) already chosen.
	if (option.id !== 'date' || !dueDate.value) {
		dueDate.value = option.date()
	}
	if (option.hour !== undefined) {
		withTime.value = true
		dueTime.value = new Date(2000, 0, 1, option.hour, 0)
	}
}

const pad = (value) => String(value).padStart(2, '0')

function value() {
	const date = dueDate.value
	if (!date) {
		return null
	}
	if (withTime.value && dueTime.value) {
		return new Date(date.getFullYear(), date.getMonth(), date.getDate(), dueTime.value.getHours(), dueTime.value.getMinutes()).toISOString()
	}
	return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`
}

watch([dueDate, withTime, dueTime], () => {
	model.value = value()
}, { immediate: true })
</script>

<style scoped>
.due-picker {
	margin: 0;
	padding: 0;
	border: 0;
}

.due-picker legend {
	margin-bottom: 6px;
	font-weight: 600;
}

.due-picker__quick {
	display: flex;
	flex-wrap: wrap;
	gap: 6px;
}

.due-picker__chip {
	--sm-button-background: transparent;
	min-height: 0;
	height: 30px;
	margin: 0;
	padding: 0 12px;
	border: 1px solid var(--color-border-dark);
	border-radius: 15px;
	background: transparent;
	color: var(--color-main-text);
	font: inherit;
	cursor: pointer;
}

.due-picker__chip:hover {
	background: var(--color-background-hover);
}

.due-picker__chip--active,
.due-picker__chip--active:hover {
	border-color: var(--color-primary-element);
	background: var(--color-primary-element-light);
	color: var(--color-primary-element-light-text);
}

.due-picker__when {
	display: flex;
	flex-wrap: wrap;
	align-items: flex-end;
	gap: 8px 16px;
	margin-top: 10px;
}

.due-picker__remind {
	width: 100%;
	max-width: 300px;
	margin-top: 10px;
}

.due-picker__error {
	margin: 6px 0 0;
	color: var(--color-error-text);
}
</style>
