import { showNotification } from '@mantine/notifications'
import { mdiClose } from '@mdi/js'
import { Icon } from '@mdi/react'
import { useCallback, useEffect, useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { copyText } from '@Utils/Clipboard'

interface UseClipboardOptions {
  /** How long `copied` stays true after a successful copy, in ms */
  timeout?: number
  /** Show an error notification when the copy fails (default: true) */
  notifyOnError?: boolean
}

/**
 * Drop-in replacement for `useClipboard` from `@mantine/hooks` that also works over plain HTTP,
 * where `navigator.clipboard` does not exist and the Mantine hook silently does nothing.
 *
 * `copy` resolves to whether the text was actually copied, so callers only report success when it worked.
 */
export const useClipboard = ({ timeout = 2000, notifyOnError = true }: UseClipboardOptions = {}) => {
  const { t } = useTranslation()
  const [copied, setCopied] = useState(false)
  const [error, setError] = useState<Error | null>(null)
  const timer = useRef<number | undefined>(undefined)

  useEffect(() => () => window.clearTimeout(timer.current), [])

  const copy = useCallback(
    async (value: string | null | undefined) => {
      window.clearTimeout(timer.current)
      const ok = await copyText(value ?? '')

      setCopied(ok)
      setError(ok ? null : new Error('Failed to copy to the clipboard'))

      if (ok) {
        timer.current = window.setTimeout(() => setCopied(false), timeout)
      } else if (notifyOnError) {
        showNotification({
          color: 'red',
          message: t('common.error.copy_failed'),
          icon: <Icon path={mdiClose} size={1} />,
        })
      }

      return ok
    },
    [timeout, notifyOnError, t]
  )

  const reset = useCallback(() => {
    window.clearTimeout(timer.current)
    setCopied(false)
    setError(null)
  }, [])

  return { copy, copied, error, reset }
}
