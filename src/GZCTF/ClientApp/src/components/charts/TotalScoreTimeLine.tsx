import { Center, Text } from '@mantine/core'
import { FC, useMemo } from 'react'
import { useTranslation } from 'react-i18next'
import { useParams } from 'react-router'
import { ScoreTimelineChart, TimelineTeamData } from '@Components/charts/ScoreTimelineChart'
import { useGameScoreboard } from '@Hooks/useGame'
import { useKoHTimeline } from '@ApiKoH'

interface TotalScoreTimeLineProps {
  divisionId: number | null
}

interface MergedTeam {
  name: string
  jeopardy: { time: number; score: number }[]
  koH: { time: number; score: number }[]
}

const mergeItems = (jeopardy: MergedTeam['jeopardy'], koH: MergedTeam['koH']) => {
  const times = [...new Set([...jeopardy.map((item) => item.time), ...koH.map((item) => item.time)])].sort(
    (a, b) => a - b
  )

  const items: { time: number; score: number }[] = []
  let ji = 0
  let ki = 0
  let js = 0
  let ks = 0

  for (const time of times) {
    while (ji < jeopardy.length && jeopardy[ji].time <= time) js = jeopardy[ji++].score
    while (ki < koH.length && koH[ki].time <= time) ks = koH[ki++].score
    items.push({ time, score: js + ks })
  }

  return items
}

export const TotalScoreTimeLine: FC<TotalScoreTimeLineProps> = ({ divisionId }) => {
  const { id } = useParams()
  const numId = parseInt(id ?? '-1')
  const { t } = useTranslation()

  const { scoreboard } = useGameScoreboard(numId)
  const { data: timeline, isLoading } = useKoHTimeline(numId, { refreshInterval: 10 * 1000 })

  const teams: TimelineTeamData[] = useMemo(() => {
    const selected = divisionId === null ? 0 : divisionId

    const jeopardyTeams =
      scoreboard?.timelines?.find((item) => (item.divisionId ?? 0) === selected)?.teams ?? []
    const koHTeams = timeline?.divisions?.find((item) => item.divisionId === selected)?.teams ?? []

    const merged = new Map<number, MergedTeam>()

    jeopardyTeams.forEach((team) => {
      merged.set(team.id, {
        name: team.name,
        jeopardy: (team.items ?? []).map((item) => ({ time: item.time, score: item.score })),
        koH: [],
      })
    })

    koHTeams.forEach((team) => {
      const entry = merged.get(team.teamId) ?? { name: team.teamName, jeopardy: [], koH: [] }
      entry.koH = (team.items ?? []).map((item) => ({ time: item.time, score: item.score }))
      if (!entry.name) entry.name = team.teamName
      merged.set(team.teamId, entry)
    })

    return [...merged.values()].map((team) => ({
      name: team.name,
      items: mergeItems(team.jeopardy, team.koH),
    }))
  }, [scoreboard?.timelines, timeline?.divisions, divisionId])

  if (isLoading) return <Center h="460px" />
  if (teams.length === 0)
    return (
      <Center h="460px">
        <Text c="dimmed">{t('game.content.koh.empty')}</Text>
      </Center>
    )

  return <ScoreTimelineChart teams={teams} />
}
