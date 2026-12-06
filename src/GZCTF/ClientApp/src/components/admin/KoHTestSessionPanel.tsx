import { ActionIcon, Button, CopyButton, Divider, Group, Loader, ScrollArea, Stack, Table, Text, Tooltip } from '@mantine/core'
import { showNotification } from '@mantine/notifications'
import { mdiCheck, mdiContentCopy } from '@mdi/js'
import { Icon } from '@mdi/react'
import { FC, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { InstanceEntry } from '@Components/InstanceEntry'
import { KoHReportTable } from '@Components/admin/KoHReportTable'
import { showErrorMsg } from '@Utils/Shared'
import {
  KoHTestSessionModel,
  createKoHTestSession,
  deleteKoHTestSession,
  useAdminKoHChallenge,
} from '@ApiKoH'

interface KoHTestSessionPanelProps {
  gameId: number
  challengeId: number
  gameTitle?: string
  challengeTitle?: string
  disabled?: boolean
}

export const KoHTestSessionPanel: FC<KoHTestSessionPanelProps> = ({
  gameId,
  challengeId,
  gameTitle,
  challengeTitle,
  disabled,
}) => {
  const { t } = useTranslation()
  const [busy, setBusy] = useState(false)
  const [created, setCreated] = useState<KoHTestSessionModel | null>(null)
  const { data, mutate } = useAdminKoHChallenge(gameId, challengeId, { refreshInterval: 10_000 })

  if (!data) return <Loader size="sm" />

  const session = created ?? data.testSession

  const run = async (action: () => Promise<unknown>) => {
    setBusy(true)
    try {
      await action()
      await mutate()
    } catch (error) {
      showErrorMsg(error, t)
    } finally {
      setBusy(false)
    }
  }

  const create = () =>
    run(async () => {
      const result = await createKoHTestSession(gameId, challengeId)
      setCreated(result)
      showNotification({
        color: 'teal',
        message: t('admin.content.games.koh.test_created'),
        icon: <Icon path={mdiCheck} size={1} />,
      })
    })

  const destroy = () =>
    run(async () => {
      await deleteKoHTestSession(gameId, challengeId)
      setCreated(null)
    })

  return (
    <Stack gap="sm">
      <Divider label={t('admin.content.games.koh.test_session')} labelPosition="left" />

      <Group align="flex-end" wrap="nowrap">
        <Button
          miw="8rem"
          color={session ? 'orange' : 'green'}
          disabled={disabled || busy}
          onClick={session ? destroy : create}
        >
          {session
            ? t('admin.button.challenges.test_container.destroy')
            : t('admin.button.challenges.test_container.create')}
        </Button>
        <InstanceEntry
          test
          label={`${challengeTitle ?? ''} @ ${gameTitle ?? ''} (test)`}
          disabled={disabled}
          context={{
            closeTime: session?.expiresAt,
            instanceEntry: session?.containerEntry,
          }}
        />
      </Group>

      {session && (
        <ScrollArea type="auto">
          <Table verticalSpacing="xs" withColumnBorders>
            <Table.Thead>
              <Table.Tr>
                <Table.Th w={90}>{t('admin.content.games.koh.test_pid')}</Table.Th>
                <Table.Th>{t('common.label.team')}</Table.Th>
                <Table.Th>{t('game.content.koh.your_token')}</Table.Th>
              </Table.Tr>
            </Table.Thead>
            <Table.Tbody>
              {session.teams.map((team) => (
                <Table.Tr key={team.participationId}>
                  <Table.Td ff="monospace">{team.participationId}</Table.Td>
                  <Table.Td>{team.teamName}</Table.Td>
                  <Table.Td>
                    <Group gap={4} wrap="nowrap">
                      <Text size="xs" ff="monospace">
                        {team.token}
                      </Text>
                      <CopyButton value={team.token}>
                        {({ copied, copy }) => (
                          <Tooltip label={copied ? t('game.content.koh.copied') : t('common.button.copy')}>
                            <ActionIcon size="sm" onClick={copy}>
                              <Icon path={mdiContentCopy} size={0.7} />
                            </ActionIcon>
                          </Tooltip>
                        )}
                      </CopyButton>
                    </Group>
                  </Table.Td>
                </Table.Tr>
              ))}
            </Table.Tbody>
          </Table>
        </ScrollArea>
      )}

      <Stack gap="xs">
        <Text size="sm" fw="bold">
          {t('admin.content.games.koh.test_reports')}
        </Text>
        <KoHReportTable
          units={data.testUnits}
          height={220}
          emptyText={t('admin.content.games.koh.no_test_reports')}
        />
      </Stack>
    </Stack>
  )
}
