import type { EChartsOption } from 'echarts'
import { FC, useMemo } from 'react'
import { useTranslation } from 'react-i18next'
import { EchartsContainer } from '@Components/charts/EchartsContainer'

interface KoHRankCurveProps {
  highPoints: number
  lowPoints: number
  decay: number
  rankLimit?: number | null
}

const roundRankPoints = (value: number) => Math.round(value)

/**
 * Points awarded to each rank under the current Rank/decay configuration.
 * Matches KoHScoring.CalculateRankPoints on the backend.
 */
export const KoHRankCurve: FC<KoHRankCurveProps> = ({ highPoints, lowPoints, decay, rankLimit }) => {
  const { t } = useTranslation()

  const points = useMemo(() => {
    const limit = rankLimit && rankLimit > 0 ? rankLimit : 10
    const maxRank = Math.max(1, Math.min(20, limit))
    const high = Number.isFinite(highPoints) ? highPoints : 100
    const low = Number.isFinite(lowPoints) ? lowPoints : 0
    const factor = Number.isFinite(decay) ? Math.min(1, Math.max(0, decay)) : 0.8

    return Array.from({ length: maxRank }, (_, index) => {
      const rank = index + 1
      const value = rank === 1 ? high : low + (high - low) * factor ** (rank - 1)
      return { rank, points: roundRankPoints(value) }
    })
  }, [highPoints, lowPoints, decay, rankLimit])

  const option: EChartsOption = useMemo(
    () => ({
      animation: true,
      backgroundColor: 'transparent',
      grid: { top: 30, left: 55, right: 25, bottom: 45 },
      xAxis: {
        type: 'category',
        name: t('game.label.score_table.rank_total'),
        nameTextStyle: { fontWeight: 'normal' },
        data: points.map((item) => `#${item.rank}`),
        axisLabel: { fontSize: 10 },
      },
      yAxis: {
        type: 'value',
        name: t('game.label.score'),
        nameTextStyle: { fontWeight: 'normal' },
      },
      tooltip: {
        trigger: 'axis',
        formatter: (params: unknown) => {
          const list = Array.isArray(params) ? params : [params]
          const item = list[0] as { name?: string; value?: number } | undefined
          return `${item?.name ?? ''}: ${item?.value ?? 0}`
        },
      },
      series: [
        {
          type: 'line',
          smooth: true,
          symbolSize: 7,
          name: t('game.label.score'),
          data: points.map((item) => item.points),
          label: {
            show: true,
            position: 'top',
            fontSize: 10,
            formatter: '{c}',
          },
          areaStyle: { opacity: 0.12 },
        },
      ],
    }),
    [points, t]
  )

  return (
    <EchartsContainer
      option={option}
      opts={{ renderer: 'svg' }}
      style={{ width: '100%', height: '100%' }}
    />
  )
}
