import { ActionIcon, Center, Group, Loader, Paper, Stack, Text, Title } from '@mantine/core'
import { mdiArrowLeft } from '@mdi/js'
import { Icon } from '@mdi/react'
import { FC } from 'react'
import { useTranslation } from 'react-i18next'
import { useNavigate, useParams } from 'react-router'
import { KoHReportTable } from '@Components/admin/KoHReportTable'
import { WithGameEditTab } from '@Components/admin/WithGameEditTab'
import { useAdminKoHChallenge } from '@ApiKoH'

const KoHReports: FC = () => {
  const { id, challengeId } = useParams()
  const gameId = parseInt(id ?? '-1')
  const chalId = parseInt(challengeId ?? '-1')
  const navigate = useNavigate()
  const { t } = useTranslation()

  const { data, isLoading } = useAdminKoHChallenge(gameId, chalId, { refreshInterval: 10_000 })

  if (isLoading) {
    return (
      <Center mih="20rem">
        <Loader />
      </Center>
    )
  }

  if (!data) {
    return (
      <Center mih="20rem">
        <Text c="dimmed">{t('admin.content.games.koh.no_scores')}</Text>
      </Center>
    )
  }

  return (
    <WithGameEditTab isLoading={isLoading}>
      <Stack gap="md">
        <Group gap="xs">
          <ActionIcon variant="subtle" onClick={() => navigate(`/admin/games/${gameId}/koh`)}>
            <Icon path={mdiArrowLeft} size={1} />
          </ActionIcon>
          <Title order={3}>{data.title}</Title>
          <Text size="sm" c="dimmed">
            {t('admin.content.games.koh.report_detail')}
          </Text>
        </Group>

        <Paper shadow="md" p="md">
          <KoHReportTable units={data.units} emptyText={t('admin.content.games.koh.no_reports')} />
        </Paper>
      </Stack>
    </WithGameEditTab>
  )
}

export default KoHReports
