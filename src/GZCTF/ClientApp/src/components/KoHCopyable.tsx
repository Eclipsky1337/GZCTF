import { Text, Tooltip } from '@mantine/core'
import { FC } from 'react'
import { useTranslation } from 'react-i18next'
import { CopyButton } from '@Components/CopyButton'
import misc from '@Styles/Misc.module.css'

interface CopyableProps {
  value: string
  tooltip: string
}

export const Copyable: FC<CopyableProps> = ({ value, tooltip }) => {
  const { t } = useTranslation()

  return (
    <CopyButton value={value}>
      {({ copied, copy }) => (
        <Tooltip label={copied ? t('game.content.koh.copied') : tooltip}>
          <Text
            className={misc.ffmono}
            size="xs"
            fw="bold"
            component="button"
            onClick={copy}
            ta="left"
            style={{ cursor: 'pointer', background: 'none', border: 'none', padding: 0, wordBreak: 'break-all' }}
          >
            {value}
          </Text>
        </Tooltip>
      )}
    </CopyButton>
  )
}
