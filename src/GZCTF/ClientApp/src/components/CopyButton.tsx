import { FC, ReactNode } from 'react'
import { useClipboard } from '@Hooks/useClipboard'

interface CopyButtonProps {
  value: string
  timeout?: number
  children: (payload: { copied: boolean; copy: () => void }) => ReactNode
}

/**
 * Drop-in replacement for Mantine's `CopyButton` that also works over plain HTTP
 * and shows an error notification when the clipboard cannot be reached.
 */
export const CopyButton: FC<CopyButtonProps> = ({ value, timeout = 1000, children }) => {
  const clipboard = useClipboard({ timeout })

  return <>{children({ copied: clipboard.copied, copy: () => void clipboard.copy(value) })}</>
}
