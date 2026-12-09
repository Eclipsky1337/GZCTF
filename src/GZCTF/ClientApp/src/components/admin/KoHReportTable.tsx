import { Badge, Group, ScrollArea, Stack, Table, Text, Tooltip } from '@mantine/core'
import dayjs from 'dayjs'
import { FC, useMemo, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { KoHAdminUnitModel } from '@ApiKoH'

interface KoHReportTableProps {
  units: KoHAdminUnitModel[]
  emptyText?: string
  height?: number
}

const fmtTime = (value?: number | null) => (value ? dayjs(value).format('L LTS') : '-')

const fmtPoints = (value: number) =>
  value.toLocaleString('en-US', { maximumFractionDigits: 4, useGrouping: false })

export const KoHReportTable: FC<KoHReportTableProps> = ({ units, emptyText, height }) => {
  const { t } = useTranslation()
  const [selectedKey, setSelectedKey] = useState<string | null>(null)

  const selected = useMemo(() => {
    if (selectedKey === null) return units[0] ?? null
    return units.find((unit) => `${unit.unitId}-${unit.revision}` === selectedKey) ?? units[0] ?? null
  }, [units, selectedKey])

  if (units.length === 0) {
    return (
      <Text size="sm" c="dimmed">
        {emptyText ?? t('admin.content.games.koh.no_test_reports')}
      </Text>
    )
  }

  return (
    <Stack gap="sm">
      <ScrollArea h={height} type="auto">
        <Table verticalSpacing="xs" highlightOnHover>
          <Table.Thead>
            <Table.Tr>
              <Table.Th>{t('admin.content.games.koh.round')}</Table.Th>
              <Table.Th>{t('admin.content.games.koh.revision')}</Table.Th>
              <Table.Th>{t('admin.content.games.koh.effective')}</Table.Th>
              <Table.Th>{t('admin.content.games.koh.accepted_at')}</Table.Th>
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {units.map((unit) => (
              <Table.Tr
                key={`${unit.unitId}-${unit.revision}`}
                style={{ cursor: 'pointer' }}
                bg={selected?.unitId === unit.unitId && selected?.revision === unit.revision ? 'var(--mantine-color-default-hover)' : undefined}
                onClick={() => setSelectedKey(`${unit.unitId}-${unit.revision}`)}
              >
                <Table.Td ff="monospace">{unit.roundId}</Table.Td>
                <Table.Td>{unit.revision}</Table.Td>
                <Table.Td>
                  <Badge size="sm" color={unit.effective ? 'teal' : 'gray'} variant="light">
                    {unit.effective ? t('admin.content.games.koh.effective') : '-'}
                  </Badge>
                </Table.Td>
                <Table.Td>{fmtTime(unit.acceptedAt)}</Table.Td>
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
      </ScrollArea>

      {selected && (
        <Stack gap="xs">
          <Group gap="xs">
            <Text size="sm" fw="bold">
              {selected.roundId}
            </Text>
            <Text size="xs" c="dimmed">
              #{selected.revision} · {fmtTime(selected.acceptedAt)}
            </Text>
          </Group>
          <ScrollArea type="auto">
            <Table verticalSpacing="xs" withColumnBorders>
              <Table.Thead>
                <Table.Tr>
                  <Table.Th>PID</Table.Th>
                  <Table.Th>{t('common.label.team')}</Table.Th>
                  <Table.Th>Rank</Table.Th>
                  <Table.Th>Score</Table.Th>
                  <Table.Th>{t('game.content.koh.points')}</Table.Th>
                </Table.Tr>
              </Table.Thead>
              <Table.Tbody>
                {selected.results.map((result) => (
                  <Table.Tr key={result.participationId} opacity={result.ignored ? 0.5 : undefined}>
                    <Table.Td ff="monospace">{result.participationId}</Table.Td>
                    <Table.Td>
                      <Group gap="xs" wrap="nowrap">
                        <Text size="sm">{result.teamName ?? '-'}</Text>
                        {result.ignored && (
                          <Tooltip label={t('admin.content.games.koh.ignored_hint')} withArrow>
                            <Badge size="xs" color="red" variant="light">
                              {t('admin.content.games.koh.ignored')}
                            </Badge>
                          </Tooltip>
                        )}
                      </Group>
                    </Table.Td>
                    <Table.Td ff="monospace">{result.rank ?? '-'}</Table.Td>
                    <Table.Td ff="monospace">{result.score ?? '-'}</Table.Td>
                    <Table.Td ff="monospace" c={result.ignored ? 'dimmed' : 'teal'}>
                      {result.ignored ? '-' : fmtPoints(result.points)}
                    </Table.Td>
                  </Table.Tr>
                ))}
              </Table.Tbody>
            </Table>
          </ScrollArea>
        </Stack>
      )}
    </Stack>
  )
}
