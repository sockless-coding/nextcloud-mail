import { ref } from 'vue'

/**
 * The time, a minute at a time, for things that turn with it (a task becoming due soon, then
 * overdue). One timer for the whole page.
 */
export const now = ref(new Date())

window.setInterval(() => {
	now.value = new Date()
}, 60 * 1000)
