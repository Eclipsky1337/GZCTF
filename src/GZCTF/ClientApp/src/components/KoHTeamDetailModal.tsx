import { Avatar, Badge, Group, Modal, ModalProps, ScrollArea, Stack, Table, Text, Title } from '@mantine/core'
import dayjs from 'dayjs'
import { FC } from 'react'
import { useTranslation } from 'react-i18next'
import { KoHChallengeInfo, KoHTeamScoreRow } from '@ApiKoH'

const fmtPoints = (value: number) =>
  value.toLocaleString('en-US', { maximumFractionDigits: 4, useGrouping: false })

interface KoHTeamDetailModalProps extends ModalProps {
  team?: KoHTeamScoreRow | null
  challenges: KoHChallengeInfo[]
  divisionMap: Map<number, string>
  jeopardyScore?: number
}

export const KoHTeamDetailModal: FC<KoHTeamDetailModalProps> = ({
  team,
  challenges,
  divisionMap,
  jeopardyScore,
  ...modalProps
}) => {
  const { t } = useTranslation()

  const challengeMap = new Map(challenges.map((challenge) => [challenge.challengeId, challenge]))

  return (
    <Modal
      {...modalProps}
      title={
        <Group gap="sm" wrap="nowrap">
          <Avatar src={team?.avatar} size={44} radius="md">
            {team?.teamName?.slice(0, 1) ?? 'T'}
          </Avatar>
          <Stack gap={0}>
            <Group gap="xs">
              <Title order={4}>{team?.teamName ?? 'Team'}</Title>
              {team?.division && (
                <Badge size="sm" variant="outline">
                  {team.division}
                </Badge>
              )}
            </Group>
            {team?.divisionId && (
              <Text size="xs" c="dimmed">
                {divisionMap.get(team.divisionId) ?? team.division}
              </Text>
            )}
          </Stack>
        </Group>
      }
    >
      <Stack gap="md">
        <Group grow ta="center">
          <Stack gap={2}>
            <Text fw="bold" size="sm" ff="monospace">
              {team?.rank ?? '-'}
            </Text>
            <Text size="xs">{t('game.label.score_table.rank_total')}</Text>
          </Stack>
          {team?.divisionId && (
            <Stack gap={2}>
              <Text fw="bold" size="sm" ff="monospace">
                {team?.divisionRank ?? '-'}
              </Text>
              <Text size="xs">{t('game.label.score_table.rank_division')}</Text>
            </Stack>
          )}
          <Stack gap={2}>
            <Text fw="bold" size="sm" ff="monospace" c="teal">
              {fmtPoints(team?.total ?? 0)}
            </Text>
            <Text size="xs">{t('game.content.koh.total')}</Text>
          </Stack>
          <Stack gap={2}>
            <Text fw="bold" size="sm" ff="monospace" c="dimmed">
              {fmtPoints(team?.lastUnitDelta ?? 0)}
            </Text>
            <Text size="xs">{t('game.content.koh.last_round_score')}</Text>
          </Stack>
          {jeopardyScore !== undefined && (
            <Stack gap={2}>
              <Text fw="bold" size="sm" ff="monospace">
                {jeopardyScore}
              </Text>
              <Text size="xs">{t('game.content.koh.jeopardy_score')}</Text>
            </Stack>
          )}
        </Group>

        <ScrollArea h="20rem" scrollbars="y" scrollbarSize={6}>
          <Table verticalSpacing="xs" highlightOnHover>
            <Table.Thead>
              <Table.Tr>
                <Table.Th>{t('common.label.challenge')}</Table.Th>
                <Table.Th>{t('game.content.koh.points')}</Table.Th>
                <Table.Th>{t('game.content.koh.last_round_score')}</Table.Th>
                <Table.Th>{t('game.content.koh.updated_at')}</Table.Th>
              </Table.Tr>
            </Table.Thead>
              <Table.Tbody>
                {challenges.map((challenge) => {
                  const score = team?.challenges.find((item) => item.challengeId === challenge.challengeId)
                  const info = challengeMap.get(challenge.challengeId)
                  return (
                    <Table.Tr key={challenge.challengeId}>
                      <Table.Td>
                        <Text size="sm" fw="bold">
                          {info?.title ?? `#${challenge.challengeId}`}
                        </Text>
                      </Table.Td>
                      <Table.Td ff="monospace" c="teal">
                        {fmtPoints(score?.points ?? 0)}
                      </Table.Td>
                      <Table.Td ff="monospace" c="dimmed">
                        {fmtPoints(score?.lastUnitDelta ?? 0)}
                      </Table.Td>
                      <Table.Td ff="monospace" fz="sm">
                        {score?.lastReportAt ? dayjs(score.lastReportAt).format('L LT') : '-'}
                      </Table.Td>
                    </Table.Tr>
                  )
                })}
              </Table.Tbody>
          </Table>
        </ScrollArea>
      </Stack>
    </Modal>
  )
}
