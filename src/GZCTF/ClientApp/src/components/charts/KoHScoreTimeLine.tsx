import { Center, Text } from '@mantine/core'
import { FC, useMemo } from 'react'
import { useTranslation } from 'react-i18next'
import { useParams } from 'react-router'
import { ScoreTimelineChart, TimelineTeamData } from '@Components/charts/ScoreTimelineChart'
import { useKoHTimeline } from '@ApiKoH'

interface KoHScoreTimeLineProps {
  divisionId: number | null
}

export const KoHScoreTimeLine: FC<KoHScoreTimeLineProps> = ({ divisionId }) => {
  const { id } = useParams()
  const numId = parseInt(id ?? '-1')
  const { t } = useTranslation()
  const { data: timeline, isLoading } = useKoHTimeline(numId, { refreshInterval: 10 * 1000 })

  const teams: TimelineTeamData[] = useMemo(() => {
    if (!timeline?.divisions?.length) return []

    const selected = divisionId === null ? 0 : divisionId
    const direct = timeline.divisions.find((division) => division.divisionId === selected)
    const division =
      direct ??
      timeline.divisions.find((item) => item.divisionId === 0) ??
      timeline.divisions[0]

    return (division?.teams ?? []).map((team) => ({
      name: team.teamName,
      items: (team.items ?? []).map((item) => ({ time: item.time, score: item.score })),
    }))
  }, [timeline, divisionId])

  if (isLoading) return <Center h="460px" />
  if (teams.length === 0)
    return (
      <Center h="460px">
        <Text c="dimmed">{t('game.content.koh.empty')}</Text>
      </Center>
    )

  return <ScoreTimelineChart teams={teams} />
}
