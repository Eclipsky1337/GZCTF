import {
  Badge,
  Button,
  Center,
  Group,
  Loader,
  ScrollArea,
  Stack,
  Switch,
  Table,
  Text,
  Title,
  Tooltip,
} from '@mantine/core'
import { useModals } from '@mantine/modals'
import { showNotification } from '@mantine/notifications'
import { mdiCheck, mdiCrown, mdiDeleteSweep, mdiRefresh, mdiRestore } from '@mdi/js'
import { Icon } from '@mdi/react'
import dayjs from 'dayjs'
import { FC, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useNavigate, useParams } from 'react-router'
import { WithGameEditTab } from '@Components/admin/WithGameEditTab'
import { showErrorMsg } from '@Utils/Shared'
import api from '@Api'
import {
  KoHAdminChallengeModel,
  KoHHealthStatus,
  cleanupKoHGameResources,
  resetKoHGame,
  restartKoHContainer,
  useAdminKoHState,
} from '@ApiKoH'

const fmtTime = (value?: number | null) => (value ? dayjs(value).format('L LTS') : '-')

const healthColor = (status: KoHHealthStatus) =>
  status === KoHHealthStatus.Healthy ? 'teal' : status === KoHHealthStatus.Unhealthy ? 'red' : 'gray'

const SyncStatus: FC<{ challenge: KoHAdminChallengeModel }> = ({ challenge }) => {
  const { t } = useTranslation()
  const reported = challenge.reporterEligibilityVersion
  const inSync = !!reported && reported === challenge.eligibilityVersion

  return (
    <Tooltip
      multiline
      w={280}
      withArrow
      label={t('admin.content.games.koh.sync_hint', { count: challenge.eligibleCount })}
    >
      <Stack gap={2} align="flex-start">
        <Badge size="sm" variant="light" color={challenge.eventSubscribers > 0 ? 'teal' : 'gray'}>
          {challenge.eventSubscribers > 0
            ? t('admin.content.games.koh.sync_listening', { count: challenge.eventSubscribers })
            : t('admin.content.games.koh.sync_not_listening')}
        </Badge>
        <Badge size="sm" variant="light" color={!reported ? 'gray' : inSync ? 'teal' : 'orange'}>
          {!reported
            ? t('admin.content.games.koh.sync_unreported')
            : inSync
              ? t('admin.content.games.koh.sync_in_sync')
              : t('admin.content.games.koh.sync_behind')}
        </Badge>
        {reported && (
          <Text size="xs" c="dimmed">
            {fmtTime(challenge.reporterEligibilityAt)}
          </Text>
        )}
      </Stack>
    </Tooltip>
  )
}

const GameKoH: FC = () => {
  const { id } = useParams()
  const numId = parseInt(id ?? '-1')
  const navigate = useNavigate()
  const { t } = useTranslation()
  const modals = useModals()

  const { data: state, mutate, isLoading } = useAdminKoHState(numId, { refreshInterval: 10 * 1000 })
  const [busy, setBusy] = useState<number | null>(null)
  const [cleaning, setCleaning] = useState(false)

  if (isLoading) return <Loader />

  const challenges = state?.challenges ?? []

  const toggle = async (challenge: KoHAdminChallengeModel) => {
    setBusy(challenge.challengeId)
    try {
      await api.edit.editUpdateGameChallenge(numId, challenge.challengeId, {
        isEnabled: !challenge.isEnabled,
      })
      showNotification({
        color: 'teal',
        message: t('admin.notification.games.challenges.updated'),
        icon: <Icon path={mdiCheck} size={1} />,
      })
      await mutate()
    } catch (error) {
      showErrorMsg(error, t)
    } finally {
      setBusy(null)
    }
  }

  const restart = (challenge: KoHAdminChallengeModel) =>
    modals.openConfirmModal({
      title: t('admin.content.games.koh.restart'),
      children: <Text size="sm">{t('admin.content.games.koh.restart_confirm')}</Text>,
      onConfirm: async () => {
        setBusy(challenge.challengeId)
        try {
          await restartKoHContainer(numId, challenge.challengeId)
          await mutate()
        } catch (error) {
          showErrorMsg(error, t)
        } finally {
          setBusy(null)
        }
      },
    })

  const reset = (challenge: KoHAdminChallengeModel) =>
    modals.openConfirmModal({
      title: t('admin.content.games.koh.reset'),
      children: (
        <Text size="sm" c="red">
          {t('admin.content.games.koh.reset_confirm')}
        </Text>
      ),
      confirmProps: { color: 'red' },
      onConfirm: async () => {
        setBusy(challenge.challengeId)
        try {
          await resetKoHGame(numId, challenge.challengeId)
          await mutate()
        } catch (error) {
          showErrorMsg(error, t)
        } finally {
          setBusy(null)
        }
      },
    })

  const cleanupResources = () =>
    modals.openConfirmModal({
      title: t('admin.content.games.koh.cleanup_resources'),
      children: <Text size="sm">{t('admin.content.games.koh.cleanup_confirm')}</Text>,
      confirmProps: { color: 'red' },
      onConfirm: async () => {
        setCleaning(true)
        try {
          await cleanupKoHGameResources(numId)
          showNotification({
            color: 'teal',
            message: t('admin.content.games.koh.cleanup_done'),
            icon: <Icon path={mdiCheck} size={1} />,
          })
          await mutate()
        } catch (error) {
          showErrorMsg(error, t)
        } finally {
          setCleaning(false)
        }
      },
    })

  return (
    <WithGameEditTab
      isLoading={isLoading}
      head={
        state && (
          <Group gap="xs" wrap="wrap">
            <Badge variant="light" leftSection={<Icon path={mdiCrown} size={0.6} />}>
              {challenges.length}
            </Badge>
            <Badge variant="light" color="gray">
              {t('admin.content.games.koh.updated_at', { time: fmtTime(state.updateTimeUtc) })}
            </Badge>
            {state.canCleanupResources && (
              <Button
                size="xs"
                variant="light"
                color="red"
                leftSection={<Icon path={mdiDeleteSweep} size={0.8} />}
                loading={cleaning}
                onClick={cleanupResources}
              >
                {t('admin.content.games.koh.cleanup_resources')}
              </Button>
            )}
          </Group>
        )
      }
    >
      {challenges.length === 0 ? (
        <Center w="100%" mih="calc(100vh - 180px)">
          <Stack gap={0}>
            <Title order={2}>{t('admin.content.games.koh.empty.title')}</Title>
            <Text>{t('admin.content.games.koh.empty.description')}</Text>
          </Stack>
        </Center>
      ) : (
        <ScrollArea type="auto">
          <Table verticalSpacing="xs" highlightOnHover>
            <Table.Thead>
              <Table.Tr>
                <Table.Th>{t('admin.content.games.koh.hill')}</Table.Th>
                <Table.Th>{t('admin.content.games.koh.config')}</Table.Th>
                <Table.Th>{t('admin.content.games.koh.health')}</Table.Th>
                <Table.Th>{t('admin.content.games.koh.sync')}</Table.Th>
                <Table.Th>{t('admin.content.games.koh.last_report')}</Table.Th>
                <Table.Th w={120}>{t('admin.content.games.koh.restart')}</Table.Th>
                <Table.Th w={120}>{t('admin.content.games.koh.reset')}</Table.Th>
                <Table.Th w={80}>{t('admin.content.games.koh.enabled')}</Table.Th>
              </Table.Tr>
            </Table.Thead>
            <Table.Tbody>
              {challenges.map((challenge) => (
                <Table.Tr key={challenge.challengeId}>
                  <Table.Td>
                    <Text fw="bold" size="sm">
                      {challenge.title}
                    </Text>
                  </Table.Td>
                  <Table.Td>
                    <Badge size="sm" variant="light" tt="none">
                      {challenge.resultType} / {challenge.settlement}
                    </Badge>
                    <Text size="xs" c="dimmed" mt={2}>
                      H={challenge.highPoints} L={challenge.lowPoints} d={challenge.decay}
                      {challenge.rankLimit ? ` K=${challenge.rankLimit}` : ''}
                      {challenge.normalize ? ` N=${challenge.normalizeTarget}` : ''}
                    </Text>
                  </Table.Td>
                  <Table.Td>
                    <Badge size="sm" color={healthColor(challenge.healthStatus)} variant="light">
                      {challenge.healthStatus}
                    </Badge>
                  </Table.Td>
                  <Table.Td>
                    <SyncStatus challenge={challenge} />
                  </Table.Td>
                  <Table.Td>
                    {challenge.lastReportAt ? (
                      <Text
                        size="sm"
                        td="underline"
                        style={{ cursor: 'pointer' }}
                        onClick={() => navigate(`/admin/games/${numId}/koh/${challenge.challengeId}`)}
                      >
                        {fmtTime(challenge.lastReportAt)}
                      </Text>
                    ) : (
                      <Text size="sm" c="dimmed">
                        {fmtTime(challenge.lastReportAt)}
                      </Text>
                    )}
                  </Table.Td>
                  <Table.Td>
                    <Button
                      size="xs"
                      variant="light"
                      leftSection={<Icon path={mdiRefresh} size={0.8} />}
                      disabled={busy === challenge.challengeId || !challenge.canRestart}
                      onClick={() => restart(challenge)}
                    >
                      {t('admin.content.games.koh.restart')}
                    </Button>
                  </Table.Td>
                  <Table.Td>
                    <Button
                      size="xs"
                      variant="light"
                      color="red"
                      leftSection={<Icon path={mdiRestore} size={0.8} />}
                      disabled={busy === challenge.challengeId || !challenge.canReset}
                      onClick={() => reset(challenge)}
                    >
                      {t('admin.content.games.koh.reset')}
                    </Button>
                  </Table.Td>
                  <Table.Td>
                    <Switch
                      checked={challenge.isEnabled}
                      disabled={busy === challenge.challengeId}
                      onChange={() => toggle(challenge)}
                      aria-label={challenge.title}
                    />
                  </Table.Td>
                </Table.Tr>
              ))}
            </Table.Tbody>
          </Table>
        </ScrollArea>
      )}
    </WithGameEditTab>
  )
}

export default GameKoH
