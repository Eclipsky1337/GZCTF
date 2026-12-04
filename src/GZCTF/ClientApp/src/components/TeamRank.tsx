import {
  Avatar,
  Badge,
  Card,
  CardProps,
  Group,
  PasswordInput,
  Progress,
  Skeleton,
  Stack,
  Text,
  Title,
} from '@mantine/core'
import { showNotification } from '@mantine/notifications'
import { mdiCheck, mdiExclamationThick, mdiKey } from '@mdi/js'
import { Icon } from '@mdi/react'
import cx from 'clsx'
import { FC, useEffect } from 'react'
import { useTranslation } from 'react-i18next'
import { useNavigate, useParams } from 'react-router'
import { ErrorCodes } from '@Utils/Shared'
import { useIsMobile } from '@Utils/ThemeOverride'
import { useClipboard } from '@Hooks/useClipboard'
import { useGameTeamInfo, useTeamStanding } from '@Hooks/useGame'
import misc from '@Styles/Misc.module.css'

export const TeamRank: FC<CardProps> = (props) => {
  const { id } = useParams()
  const numId = parseInt(id ?? '-1')
  const navigate = useNavigate()
  const { teamInfo, game, error } = useGameTeamInfo(numId)
  const standing = useTeamStanding(numId, teamInfo)

  const clipboard = useClipboard()
  const isMobile = useIsMobile(1080)

  const { t } = useTranslation()

  // Hills cannot be solved, so only Jeopardy challenges count towards the progress
  const jeopardyCount = standing?.jeopardyCount ?? teamInfo?.challengeCount ?? 0
  const solved = (teamInfo?.rank?.solvedCount ?? 0) / Math.max(jeopardyCount, 1)

  // plain derivation: the result is a primitive, so memoizing it brings nothing
  const division =
    teamInfo?.rank?.divisionId && game?.divisions
      ? (game.divisions.find((d) => d.id === teamInfo.rank!.divisionId)?.name ?? '')
      : null

  useEffect(() => {
    if (error?.status === ErrorCodes.GameEnded) {
      navigate(`/games/${numId}`)
      showNotification({
        color: 'yellow',
        message: t('game.notification.ended'),
        icon: <Icon path={mdiExclamationThick} size={1} />,
      })
    }
  }, [error])

  const rank = teamInfo?.rank

  const item = (label: string, value?: null | string | number) => (
    <Stack gap={2}>
      <Skeleton visible={!standing}>
        <Text ff="monospace" fw="bold">
          {value ?? '0'}
        </Text>
      </Skeleton>
      <Text size="xs" fw={500}>
        {label}
      </Text>
    </Stack>
  )

  return (
    <Card {...props} shadow="sm">
      <Stack gap="xs">
        <Group gap="sm" wrap="nowrap">
          <Avatar alt="avatar" size={50} radius="md" src={rank?.avatar}>
            {rank?.name?.slice(0, 1) ?? 'T'}
          </Avatar>
          <Skeleton visible={!rank}>
            <Stack gap={2} align="flex-start">
              <Title order={3} lineClamp={1}>
                {rank?.name ?? 'Team'}
              </Title>
              {division && (
                <Badge size="xs" variant="outline">
                  {division}
                </Badge>
              )}
            </Stack>
          </Skeleton>
        </Group>
        <Group grow ta="center">
          {item(t('game.label.score_table.rank_total'), standing?.rank || '-')}
          {division && item(t('game.label.score_table.rank_division'), standing?.divisionRank)}
          {item(t('game.label.score_table.score'), standing?.score)}
          {jeopardyCount > 0 && item(t('game.label.score_table.solved_count'), rank?.solvedCount)}
        </Group>
        {jeopardyCount > 0 && <Progress value={solved * 100} />}
        {!isMobile && (
          <PasswordInput
            value={teamInfo?.teamToken}
            readOnly
            leftSection={<Icon path={mdiKey} size={1} />}
            variant="unstyled"
            onClick={async () => {
              if (!(await clipboard.copy(teamInfo?.teamToken))) return
              showNotification({
                color: 'teal',
                message: t('team.notification.token.copied'),
                icon: <Icon path={mdiCheck} size={1} />,
              })
            }}
            classNames={{ innerInput: cx(misc.cCopy, misc.ffmono) }}
          />
        )}
      </Stack>
    </Card>
  )
}
