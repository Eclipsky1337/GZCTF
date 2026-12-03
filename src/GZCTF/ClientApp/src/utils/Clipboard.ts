/**
 * Copy text from a hidden textarea with `document.execCommand('copy')`.
 *
 * Browsers only expose `navigator.clipboard` in secure contexts (HTTPS or localhost),
 * so a platform served over plain HTTP needs this legacy path. It must run synchronously
 * inside the user's click handler to be allowed.
 */
const legacyCopy = (text: string): boolean => {
  // Inside a modal, keep the textarea within the dialog so its focus trap does not fight us
  const host = document.activeElement?.closest('[role="dialog"]') ?? document.body
  const textarea = document.createElement('textarea')
  textarea.value = text
  textarea.setAttribute('readonly', '')
  textarea.style.position = 'fixed'
  textarea.style.top = '0'
  textarea.style.left = '0'
  textarea.style.opacity = '0'
  textarea.style.pointerEvents = 'none'

  const selection = document.getSelection()
  const previousRange = selection && selection.rangeCount > 0 ? selection.getRangeAt(0) : null
  const previousFocus = document.activeElement instanceof HTMLElement ? document.activeElement : null

  host.appendChild(textarea)
  textarea.select()
  textarea.setSelectionRange(0, text.length)

  let ok = false
  try {
    ok = document.execCommand('copy')
  } catch {
    ok = false
  }

  host.removeChild(textarea)
  previousFocus?.focus({ preventScroll: true })
  if (selection && previousRange) {
    selection.removeAllRanges()
    selection.addRange(previousRange)
  }

  return ok
}

/**
 * Copy text to the clipboard, falling back to the legacy path when the Clipboard API
 * is unavailable (plain HTTP) or rejects the write.
 *
 * @returns whether the text was copied
 */
export const copyText = async (text: string): Promise<boolean> => {
  if (window.isSecureContext && navigator.clipboard?.writeText) {
    try {
      await navigator.clipboard.writeText(text)
      return true
    } catch {
      // fall through to the legacy path
    }
  }

  return legacyCopy(text)
}
