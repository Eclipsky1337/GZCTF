import { Group, SegmentedControl, Stack } from '@mantine/core'
import { FC, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useParams } from 'react-router'
import { KoHScoreboardTable } from '@Components/KoHScoreboardTable'
import { ScoreboardTable } from '@Components/ScoreboardTable'
import { TeamRank } from '@Components/TeamRank'
import { TotalScoreboardTable } from '@Components/TotalScoreboardTable'
import { WithGameTab } from '@Components/WithGameTab'
import { WithNavBar } from '@Components/WithNavbar'
import { KoHScoreTimeLine } from '@Components/charts/KoHScoreTimeLine'
import { ScoreTimeLine } from '@Components/charts/ScoreTimeLine'
import { TotalScoreTimeLine } from '@Components/charts/TotalScoreTimeLine'
import { MobileScoreboardTable } from '@Components/mobile/ScoreboardTable'
import { useIsMobile } from '@Utils/ThemeOverride'
import { useGameTeamInfo } from '@Hooks/useGame'
import { useKoHScoreboard } from '@ApiKoH'

type ScoreboardTab = 'jeopardy' | 'koh' | 'total'

const Scoreboard: FC = () => {
  const { id } = useParams()
  const numId = parseInt(id ?? '-1')
  const { teamInfo, error } = useGameTeamInfo(numId)
  const { t } = useTranslation()

  const [divisionId, setDivisionId] = useState<number | null>(null)
  const [tab, setTab] = useState<ScoreboardTab>('jeopardy')
  const isMobile = useIsMobile(1080)
  const isVertical = useIsMobile()

  const { data: kohBoard } = useKoHScoreboard(numId, { shouldRetryOnError: false })
  const hasKoH = !!kohBoard
  const activeTab: ScoreboardTab = hasKoH ? tab : 'jeopardy'

  const tabs = (
    <Group justify="center">
      <SegmentedControl
        w="fit-content"
        value={activeTab}
        onChange={(value) => setTab(value as ScoreboardTab)}
        data={[
          { value: 'jeopardy', label: t('game.content.scoreboard.jeopardy') },
          { value: 'koh', label: t('game.content.scoreboard.koh') },
          { value: 'total', label: t('game.content.scoreboard.total') },
        ]}
      />
    </Group>
  )

  const tables = (
    <>
      {activeTab === 'jeopardy' &&
        (isVertical ? (
          <MobileScoreboardTable divisionId={divisionId} setDivisionId={setDivisionId} />
        ) : (
          <ScoreboardTable divisionId={divisionId} setDivisionId={setDivisionId} />
        ))}
      {activeTab === 'koh' && (
        <Stack gap="md">
          {!isMobile && <KoHScoreTimeLine divisionId={divisionId} />}
          <KoHScoreboardTable divisionId={divisionId} setDivisionId={setDivisionId} />
        </Stack>
      )}
      {activeTab === 'total' && (
        <Stack gap="md">
          {!isMobile && <TotalScoreTimeLine divisionId={divisionId} />}
          <TotalScoreboardTable divisionId={divisionId} setDivisionId={setDivisionId} />
        </Stack>
      )}
    </>
  )

  return (
    <WithNavBar width="90%" minWidth={0}>
      {isMobile ? (
        <Stack pt="md">
          {teamInfo && !error && <TeamRank />}
          {hasKoH && tabs}
          {tables}
        </Stack>
      ) : (
        <WithGameTab>
          <Stack pb="2rem" gap="md">
            {hasKoH && tabs}
            {activeTab === 'jeopardy' && <ScoreTimeLine divisionId={divisionId} />}
            {tables}
          </Stack>
        </WithGameTab>
      )}
    </WithNavBar>
  )
}

export default Scoreboard
