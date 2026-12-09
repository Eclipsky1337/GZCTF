import { ActionIcon, Group, Stack, TextInput, Tooltip } from '@mantine/core'
import { useClipboard } from '@mantine/hooks'
import { mdiContentCopy } from '@mdi/js'
import { Icon } from '@mdi/react'
import { FC } from 'react'
import { useTranslation } from 'react-i18next'
import { InstanceEntry } from '@Components/InstanceEntry'
import { KoHChallengeDetailModel } from '@ApiKoH'
import misc from '@Styles/Misc.module.css'

interface KoHChallengePanelProps {
  koH?: KoHChallengeDetailModel
  gameTitle?: string
}

export const KoHChallengePanel: FC<KoHChallengePanelProps> = ({ koH, gameTitle }) => {
  const { t } = useTranslation()
  const clipboard = useClipboard()

  if (!koH) return null

  return (
    <Stack gap="sm">
      <InstanceEntry
        label={`${gameTitle ?? ''} KoH`}
        context={{ instanceEntry: koH.entry ?? undefined }}
        proxyToken={koH.teamToken}
        hideActions
      />

      <Group gap="xs" wrap="nowrap" align="flex-end">
        <TextInput
          flex={1}
          size="xs"
          label={t('game.content.koh.your_token')}
          value={koH.teamToken}
          readOnly
          classNames={{ input: misc.ffmono }}
          rightSection={
            <Tooltip label={t('game.content.koh.copy_token')} withArrow>
              <ActionIcon size="sm" onClick={() => clipboard.copy(koH.teamToken)}>
                <Icon path={mdiContentCopy} size={0.8} />
              </ActionIcon>
            </Tooltip>
          }
          rightSectionWidth="2rem"
        />
      </Group>
    </Stack>
  )
}
