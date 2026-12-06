import { FC, useMemo } from 'react'
import { useParams } from 'react-router'
import { ScoreTimelineChart, TimelineTeamData } from '@Components/charts/ScoreTimelineChart'
import { useGameScoreboard } from '@Hooks/useGame'
import { TopTimeLine } from '@Api'

interface TimeLineProps {
  divisionId: number | null
}

export const ScoreTimeLine: FC<TimeLineProps> = ({ divisionId }) => {
  const { id } = useParams()
  const numId = parseInt(id ?? '-1')

  const { scoreboard } = useGameScoreboard(numId)

  const divisionTimelineMap = useMemo(() => {
    const map = new Map<number, TopTimeLine[]>()

    if (!scoreboard?.timelines) return map

    scoreboard.timelines.forEach((item) => {
      const key = item.divisionId ?? 0
      map.set(key, item.teams ?? [])
    })

    return map
  }, [scoreboard])

  const teams: TimelineTeamData[] = useMemo(() => {
    const selectedDivisionId = divisionId === null ? 0 : divisionId

    const selected =
      divisionTimelineMap.get(selectedDivisionId) ??
      divisionTimelineMap.get(0) ??
      divisionTimelineMap.values().next().value

    return (selected ?? []).map((team) => ({
      name: team.name,
      items: (team.items ?? []).map((item) => ({ time: item.time, score: item.score })),
    }))
  }, [divisionTimelineMap, divisionId])

  return <ScoreTimelineChart teams={teams} />
}
