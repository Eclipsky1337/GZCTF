import {
  Avatar,
  Box,
  Center,
  Grid,
  Group,
  Loader,
  Pagination,
  Paper,
  Select,
  Stack,
  Table,
  Text,
  TextInput,
  useMantineTheme,
} from '@mantine/core'
import { useDebouncedValue } from '@mantine/hooks'
import { mdiAccountGroup, mdiMagnify } from '@mdi/js'
import { Icon } from '@mdi/react'
import cx from 'clsx'
import { FC, useEffect, useMemo, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useParams } from 'react-router'
import { KoHTeamDetailModal } from '@Components/KoHTeamDetailModal'
import { ScrollingText } from '@Components/ScrollingText'
import { useKoHScoreboard, useTotalScoreboard, TotalTeamScoreRow } from '@ApiKoH'
import misc from '@Styles/Misc.module.css'
import classes from '@Styles/ScoreboardTable.module.css'

const ITEM_COUNT_PER_PAGE = 30
const Widths = [60, 60, 175, 90, 110, 110]
const Lefts = Widths.reduce(
  (acc, cur) => {
    acc.push(acc[acc.length - 1] + cur)
    return acc
  },
  [0]
)

const fmtPoints = (value: number) =>
  value.toLocaleString('en-US', { maximumFractionDigits: 4, useGrouping: false })

export interface TotalScoreboardProps {
  divisionId: number | null
  setDivisionId: (div: number | null) => void
}

export const TotalScoreboardTable: FC<TotalScoreboardProps> = ({ divisionId, setDivisionId }) => {
  const { id } = useParams()
  const numId = parseInt(id ?? '-1')
  const { t } = useTranslation()
  const theme = useMantineTheme()

  const [activePage, setPage] = useState(1)
  const [keyword, setKeyword] = useState('')
  const [debouncedKeyword] = useDebouncedValue(keyword, 400)
  const [currentTeam, setCurrentTeam] = useState<TotalTeamScoreRow | null>(null)
  const [detailOpened, setDetailOpened] = useState(false)

  const { data: scoreboard, isLoading } = useTotalScoreboard(numId, { refreshInterval: 10 * 1000 })
  const { data: kohBoard } = useKoHScoreboard(numId, { refreshInterval: 10 * 1000 })

  const divisionMap = useMemo(() => {
    const map = new Map<number, string>()
    scoreboard?.divisions?.forEach((division) => map.set(division.id, division.name))
    return map
  }, [scoreboard?.divisions])

  const divisionOptions = useMemo(
    () =>
      (scoreboard?.divisions ?? []).map((division) => ({
        value: division.id.toString(),
        label: division.name,
      })),
    [scoreboard?.divisions]
  )

  const filtered = useMemo(() => {
    if (!scoreboard?.teams) return []

    if (debouncedKeyword) {
      return scoreboard.teams.filter((team) =>
        team.teamName.toLowerCase().includes(debouncedKeyword.toLowerCase())
      )
    }

    if (divisionId !== null) {
      return scoreboard.teams.filter((team) => (team.divisionId ?? null) === divisionId)
    }

    return scoreboard.teams
  }, [scoreboard, debouncedKeyword, divisionId])

  useEffect(() => {
    setDivisionId(null)
  }, [id, setDivisionId])

  useEffect(() => {
    setPage(1)
  }, [debouncedKeyword, divisionId])

  const base = (activePage - 1) * ITEM_COUNT_PER_PAGE
  const currentItems = filtered.slice(base, base + ITEM_COUNT_PER_PAGE)
  const kohTeam = currentTeam ? kohBoard?.teams.find((team) => team.teamId === currentTeam.teamId) : undefined
  const hasDivisionFilter = (scoreboard?.divisions?.length ?? 0) > 0

  if (isLoading) {
    return (
      <Center mih="20rem">
        <Loader />
      </Center>
    )
  }

  if (!scoreboard) {
    return (
      <Center mih="20rem">
        <Text c="dimmed">{t('game.content.koh.empty')}</Text>
      </Center>
    )
  }

  return (
    <Paper shadow="md" p="md">
      <Stack gap="xs">
        <Grid>
          <Grid.Col span={3}>
            <Select
              data={[{ value: 'all', label: t('game.label.score_table.all_teams') }, ...divisionOptions]}
              value={divisionId === null ? 'all' : divisionId.toString()}
              readOnly={!hasDivisionFilter}
              onChange={(value) => {
                if (!value || value === 'all') setDivisionId(null)
                else setDivisionId(Number(value))
              }}
              leftSection={<Icon path={mdiAccountGroup} size={1} />}
            />
          </Grid.Col>
          <Grid.Col span={6} />
          <Grid.Col span={3}>
            <TextInput
              placeholder={t('game.placeholder.search_team')}
              value={keyword}
              onChange={(event) => setKeyword(event.currentTarget.value)}
              leftSection={<Icon path={mdiMagnify} size={1} />}
            />
          </Grid.Col>
        </Grid>

        <Box pos="relative" mih="calc(100vh - 14rem)">
          <Table.ScrollContainer
            minWidth="100%"
            classNames={{
              scrollContainer: misc.noScrollBars,
            }}
          >
            <Table className={classes.table}>
              <Table.Thead className={classes.thead}>
                <Table.Tr>
                  {[
                    t('game.label.score_table.rank_total'),
                    t('game.label.score_table.rank_division'),
                    t('common.label.team'),
                    t('game.content.koh.total'),
                    t('game.content.koh.jeopardy_score'),
                    t('game.content.koh.koh_score'),
                  ].map((header, idx) => (
                    <Table.Th
                      key={idx}
                      className={cx(classes.left, classes.header)}
                      style={{
                        left: Lefts[idx],
                        width: Widths[idx],
                        minWidth: Widths[idx],
                        maxWidth: Widths[idx],
                      }}
                    >
                      {header}
                    </Table.Th>
                  ))}
                </Table.Tr>
              </Table.Thead>
              <Table.Tbody>
                {currentItems.map((team, idx) => {
                  const divisionName =
                    team.divisionId !== null && team.divisionId !== undefined
                      ? divisionMap.get(team.divisionId)
                      : undefined

                  return (
                    <Table.Tr key={team.teamId}>
                      <Table.Td className={cx(classes.mono, classes.left)} style={{ left: Lefts[0] }}>
                        {team.rank}
                      </Table.Td>
                      <Table.Td className={cx(classes.mono, classes.left)} style={{ left: Lefts[1] }}>
                        {divisionId === null ? team.rank : (team.divisionRank ?? base + idx + 1)}
                      </Table.Td>
                      <Table.Td className={classes.left} style={{ left: Lefts[2] }}>
                        <Group
                          justify="left"
                          gap={5}
                          wrap="nowrap"
                          maw={Widths[2] - 10}
                          className={classes.pointer}
                          onClick={() => {
                            setCurrentTeam(team)
                            setDetailOpened(true)
                          }}
                        >
                          <Avatar alt="avatar" src={team.avatar} radius="xl" size={30} color={theme.primaryColor}>
                            {team.teamName?.slice(0, 1) ?? 'T'}
                          </Avatar>
                          <Stack gap={0} h="2.5rem" justify="center" w={Widths[2] - 45}>
                            <ScrollingText size="sm" text={team.teamName || ''} />
                            {!!divisionName && (
                              <Text size="xs" c="dimmed" ta="start" truncate className={classes.text}>
                                {divisionName}
                              </Text>
                            )}
                          </Stack>
                        </Group>
                      </Table.Td>
                      <Table.Td className={cx(classes.mono, classes.left)} style={{ left: Lefts[3] }}>
                        {fmtPoints(team.total)}
                      </Table.Td>
                      <Table.Td className={classes.mono}>{fmtPoints(team.jeopardyScore)}</Table.Td>
                      <Table.Td className={classes.mono}>{fmtPoints(team.koHScore)}</Table.Td>
                    </Table.Tr>
                  )
                })}
              </Table.Tbody>
            </Table>
          </Table.ScrollContainer>
        </Box>

        <Group justify="space-between">
          <Text size="sm" c="dimmed">
            {t('game.content.scoreboard_tip')}
          </Text>
          <Pagination
            value={activePage}
            onChange={setPage}
            total={Math.ceil((filtered.length || 1) / ITEM_COUNT_PER_PAGE)}
            boundaries={2}
          />
        </Group>
      </Stack>

      <KoHTeamDetailModal
        opened={detailOpened}
        onClose={() => setDetailOpened(false)}
        team={kohTeam}
        challenges={kohBoard?.challenges ?? []}
        divisionMap={divisionMap}
        jeopardyScore={currentTeam?.jeopardyScore ?? 0}
        size="45rem"
      />
    </Paper>
  )
}
