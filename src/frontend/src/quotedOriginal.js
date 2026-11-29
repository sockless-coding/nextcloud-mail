import { t } from '@nextcloud/l10n'
import { Node } from '@tiptap/vue-3'
import { apiBase } from './api.js'
import { placeholderUrl } from './images.js'

/**
 * The quoted original of a reply or forward (OutgoingHtml.Quote on the server): one block the
 * editor shows as it is but does not edit, so its layout survives (the editor's own schema has
 * no tables, divs or arbitrary styles). It can be removed, or turned into ordinary text to edit
 * it, which loses what the editor cannot hold.
 *
 * The HTML stays as the server made it (images by cid: or their remote URL). What is shown is
 * a copy: parts from object URLs, remote images through the image proxy once the user allows
 * it, else a placeholder; inside a shadow root, so its styles and the app's stay apart.
 *
 * Unless the user locked quotes (store/layout.js editQuotes), the shown copy can be edited where
 * it is, layout and all: the copy is read back into the node's HTML as it changes, each shown
 * image back to the source it stands for. The editor's toolbar does not reach in there.
 */

export const QUOTE_ATTRIBUTE = 'data-sockless-quote'

/** On the shown copy: what an image's src and an element's style were before displayHtml changed them. */
const SRC_ATTRIBUTE = 'data-sockless-src'
const STYLE_ATTRIBUTE = 'data-sockless-style'

/** What getHTML writes for a quote; htmlOf puts the quote itself there. */
const SLOT_ATTRIBUTE = 'data-sockless-quote-slot'
const SLOT = new RegExp(`<div ${SLOT_ATTRIBUTE}=""></div>`, 'g')

const REMOVED = 'script, style, link, meta, base, iframe, frame, frameset, object, embed, form, input, button, select, textarea, svg, math'

const BLOCKS = new Set(['P', 'DIV', 'TR', 'LI', 'H1', 'H2', 'H3', 'H4', 'H5', 'H6', 'BLOCKQUOTE', 'PRE', 'TABLE', 'UL', 'OL', 'HR'])

const parse = (html) => new DOMParser().parseFromString(`<!DOCTYPE html><body>${html}</body>`, 'text/html').body

const isRemote = (src) => /^https?:\/\//i.test(src)

/**
 * Nothing active, whatever the HTML: the server already cleaned it; this is the second line.
 *
 * @param {HTMLElement} body the parsed HTML
 * @param {boolean} [keep] note the styles it changes on the elements, for sourceHtml
 */
function inert(body, keep = false) {
	body.querySelectorAll(REMOVED).forEach((element) => element.remove())
	for (const element of body.querySelectorAll('*')) {
		for (const { name, value } of [...element.attributes]) {
			if (/^on/i.test(name) || (/^(href|src|action|formaction|xlink:href)$/i.test(name) && /^\s*(javascript|vbscript|data:text)/i.test(value))) {
				element.removeAttribute(name)
			}
		}
		const style = element.getAttribute('style')
		if (style && /url\(|image-set\(|expression\(/i.test(style)) {
			if (keep) {
				element.setAttribute(STYLE_ATTRIBUTE, style)
			}
			element.setAttribute('style', style.replace(/(url|image-set|expression)\([^)]*\)/gi, 'none'))
		}
	}
	return body
}

/**
 * The quote as shown in the composer.
 *
 * @param {string} html the quote's inside
 * @param {{images?: Record<string, string>, remote?: Record<string, string>, shown?: boolean}} context
 *     images: object URLs of its parts by Content-ID (lower case); remote: proxy paths by URL;
 *     shown: whether remote images may load
 */
function displayHtml(html, context) {
	const body = inert(parse(html), true)
	for (const img of body.querySelectorAll('img')) {
		const src = img.getAttribute('src') ?? ''
		img.removeAttribute('srcset')
		img.setAttribute(SRC_ATTRIBUTE, src)
		if (src.toLowerCase().startsWith('cid:')) {
			img.setAttribute('src', context.images?.[src.slice(4).toLowerCase()] ?? placeholderUrl())
		} else if (isRemote(src)) {
			const proxied = context.shown && context.remote?.[src]
			img.setAttribute('src', proxied ? `${apiBase}/${proxied}` : placeholderUrl())
		} else {
			img.remove()
		}
	}
	return body.innerHTML
}

/**
 * The quote's HTML back from its shown (and edited) copy: images and styles as they were, images
 * that came in otherwise left out.
 *
 * @param {Element} content the element holding the copy
 */
function sourceHtml(content) {
	const copy = content.cloneNode(true)
	for (const img of copy.querySelectorAll('img')) {
		if (img.hasAttribute(SRC_ATTRIBUTE)) {
			img.setAttribute('src', img.getAttribute(SRC_ATTRIBUTE))
			img.removeAttribute(SRC_ATTRIBUTE)
		} else {
			img.remove()
		}
	}
	for (const element of copy.querySelectorAll(`[${STYLE_ATTRIBUTE}]`)) {
		element.setAttribute('style', element.getAttribute(STYLE_ATTRIBUTE))
		element.removeAttribute(STYLE_ATTRIBUTE)
	}
	return copy.innerHTML
}

/** The quote as ordinary editor content: its parts as the editor's images, remote images left out. */
function editableHtml(html, kind, context) {
	const body = inert(parse(html))
	for (const img of body.querySelectorAll('img')) {
		const src = img.getAttribute('src') ?? ''
		if (src.toLowerCase().startsWith('cid:')) {
			img.setAttribute('data-cid', src.slice(4))
			img.setAttribute('src', context.images?.[src.slice(4).toLowerCase()] ?? placeholderUrl())
		} else {
			img.remove()
		}
	}
	return kind === 'reply' ? `<blockquote>${body.innerHTML}</blockquote>` : body.innerHTML
}

/** The quote's text, for switching to plain text: "> " before each line of a reply's. */
function quoteText(html, kind) {
	const body = parse(html)
	body.querySelectorAll('script, style').forEach((element) => element.remove())
	for (const element of body.querySelectorAll('br')) {
		element.replaceWith('\n')
	}
	for (const element of [...body.querySelectorAll('*')].reverse()) {
		if (BLOCKS.has(element.tagName)) {
			element.after('\n')
		}
	}
	const text = body.textContent.replace(/ /g, ' ').split('\n').map((line) => line.replace(/\s+/g, ' ').trim())
		.join('\n').replace(/\n{3,}/g, '\n\n').trim()
	return kind === 'reply' ? text.split('\n').map((line) => (line.startsWith('>') ? `>${line}` : `> ${line}`)).join('\n') : text
}

/** Whether pasted HTML claims to be a quote: only the server makes those. */
export function unmarkQuotes(document) {
	for (const element of document.querySelectorAll(`[${QUOTE_ATTRIBUTE}], [${SLOT_ATTRIBUTE}]`)) {
		element.removeAttribute(QUOTE_ATTRIBUTE)
		element.removeAttribute(SLOT_ATTRIBUTE)
	}
}

/**
 * The editor's HTML with its quotes in it (getHTML writes an empty slot for each, so the quote
 * is never put into the page's document, where its images would load).
 *
 * @param {import('@tiptap/vue-3').Editor} editor the editor
 */
export function htmlOf(editor) {
	const quotes = []
	editor.state.doc.descendants((node) => {
		if (node.type.name === 'quotedOriginal') {
			quotes.push(node.attrs)
			return false
		}
		return true
	})
	let index = 0
	return editor.getHTML().replace(SLOT, () => {
		const quote = quotes[index++]
		if (!quote) {
			return ''
		}
		const tag = quote.kind === 'forward' ? 'div' : 'blockquote'
		return `<${tag} ${QUOTE_ATTRIBUTE}="${quote.kind}">${quote.html}</${tag}>`
	})
}

/** Whether the editor's quotes have images. */
export function quotesHaveImages(editor) {
	let found = false
	editor.state.doc.descendants((node) => {
		found ||= node.type.name === 'quotedOriginal' && /<img\b/i.test(node.attrs.html)
		return !found
	})
	return found
}

const SHADOW_STYLE = `
:host { display: block; }
.content { color: #222; background: #fff; color-scheme: light; overflow-x: auto; font-family: Calibri, Arial, Helvetica, sans-serif; font-size: 11pt; outline: none; }
.content[contenteditable="true"] { cursor: text; }
.content img { max-width: 100%; height: auto; }
.content table { max-width: 100%; }
.content a { cursor: default; }
`

/**
 * @param {object} options context(): what displayHtml takes; editable(): whether quotes can be
 *     edited where they are; onShowImages(): the user allowed
 *     remote images; views: a Set the node views register in, to redraw them when that changes
 */
export const QuotedOriginal = Node.create({
	name: 'quotedOriginal',
	group: 'block',
	atom: true,
	selectable: true,
	draggable: false,

	addOptions() {
		return { context: () => ({}), editable: () => false, onShowImages: () => {}, views: new Set() }
	},

	addAttributes() {
		return {
			kind: { default: 'reply', rendered: false },
			html: { default: '', rendered: false },
		}
	},

	parseHTML() {
		return [{
			tag: `[${QUOTE_ATTRIBUTE}]`,
			priority: 1000,
			getAttrs: (element) => ({
				kind: element.getAttribute(QUOTE_ATTRIBUTE) === 'forward' ? 'forward' : 'reply',
				html: element.innerHTML,
			}),
		}]
	},

	renderHTML() {
		return ['div', { [SLOT_ATTRIBUTE]: '' }]
	},

	renderText({ node }) {
		return quoteText(node.attrs.html, node.attrs.kind)
	},

	addNodeView() {
		return ({ node: initial, editor, getPos }) => {
			let node = initial
			const dom = document.createElement('div')
			dom.className = `quoted-original quoted-original--${node.attrs.kind}`
			dom.contentEditable = 'false'

			const bar = document.createElement('div')
			bar.className = 'quoted-original__bar'
			const label = document.createElement('span')
			label.className = 'quoted-original__label'
			const button = (text, title, action) => {
				const element = document.createElement('button')
				element.type = 'button'
				element.className = 'quoted-original__button'
				element.textContent = text
				element.title = title
				element.addEventListener('mousedown', (event) => event.preventDefault())
				element.addEventListener('click', (event) => {
					event.preventDefault()
					action()
				})
				return element
			}
			const range = () => ({ from: getPos(), to: getPos() + node.nodeSize })
			const showImages = button(t('sockless_mail', 'Show images'),
				t('sockless_mail', 'Load the quoted message\'s images through this server'), () => this.options.onShowImages())
			const edit = button(t('sockless_mail', 'Edit quote'),
				t('sockless_mail', 'Turn the quote into text you can edit. Layout the editor cannot keep (tables, columns, remote images) is lost.'),
				() => editor.chain().focus().insertContentAt(range(), editableHtml(node.attrs.html, node.attrs.kind, this.options.context())).run())
			const remove = button(t('sockless_mail', 'Remove quote'), t('sockless_mail', 'Send without the quoted message'),
				() => editor.chain().focus().deleteRange(range()).run())
			bar.append(label, showImages, edit, remove)

			const host = document.createElement('div')
			host.className = 'quoted-original__content'
			const shadow = host.attachShadow({ mode: 'open' })
			// A composer is no place to follow links.
			shadow.addEventListener('click', (event) => {
				if (event.target.closest?.('a')) {
					event.preventDefault()
				}
			})
			dom.append(bar, host)

			/** The HTML the last edit wrote, which needs no redraw when it comes back in update(). */
			let written = null
			const write = () => {
				const pos = getPos()
				const content = shadow.querySelector('.content')
				if (typeof pos !== 'number' || !content) {
					return
				}
				written = sourceHtml(content)
				if (written !== node.attrs.html) {
					editor.view.dispatch(editor.state.tr.setNodeMarkup(pos, undefined, { ...node.attrs, html: written }))
				}
			}
			shadow.addEventListener('input', write)
			// Text only: pasted markup would bring images and styles of its own, which neither the
			// shown copy nor sourceHtml expects.
			shadow.addEventListener('paste', (event) => {
				event.preventDefault()
				const text = event.clipboardData?.getData('text/plain')
				if (text) {
					document.execCommand('insertText', false, text)
				}
			})
			shadow.addEventListener('dragover', (event) => event.preventDefault())
			shadow.addEventListener('drop', (event) => event.preventDefault())

			const render = () => {
				const context = this.options.context()
				const remote = [...parse(node.attrs.html).querySelectorAll('img')].some((img) => isRemote(img.getAttribute('src') ?? ''))
				const editing = !!this.options.editable() && editor.isEditable
				label.textContent = node.attrs.kind === 'forward' ? t('sockless_mail', 'Forwarded message') : t('sockless_mail', 'Quoted message')
				showImages.hidden = !remote || !!context.shown
				edit.hidden = editing
				shadow.innerHTML = `<style>${SHADOW_STYLE}</style><div class="content"${editing ? ' contenteditable="true"' : ''}>${displayHtml(node.attrs.html, context)}</div>`
				written = null
			}
			render()
			const view = { render }
			this.options.views.add(view)

			return {
				dom,
				update: (updated) => {
					if (updated.type !== node.type) {
						return false
					}
					const changed = (updated.attrs.html !== node.attrs.html && updated.attrs.html !== written) || updated.attrs.kind !== node.attrs.kind
					node = updated
					if (changed) {
						dom.className = `quoted-original quoted-original--${node.attrs.kind}`
						render()
					}
					return true
				},
				// The editor never handles what happens inside: a click on a locked quote would select
				// it, and the next key typed would replace it.
				stopEvent: (event) => event.target instanceof Element && !!event.target.closest('.quoted-original__bar, .quoted-original__content'),
				ignoreMutation: () => true,
				destroy: () => this.options.views.delete(view),
			}
		}
	},
})
