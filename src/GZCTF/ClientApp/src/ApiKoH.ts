import useSWR, { SWRConfiguration } from 'swr'
import api, {
  ChallengeCategory,
  ChallengeDetailModel,
  KoHHealthStatus,
  KoHResultType,
  KoHSettlement,
} from '@Api'

export { KoHHealthStatus, KoHResultType, KoHSettlement }

export interface KoHChallengeDetailModel {
  teamToken: string
  entry?: string | null
  score: number
  lastUnitDelta: number
  lastReportAt?: number | null
  resultType: KoHResultType
  settlement: KoHSettlement
}

export type ChallengeDetailWithKoH = ChallengeDetailModel & {
  koH?: KoHChallengeDetailModel
}

export interface KoHDivisionItem {
  id: number
  name: string
}

export interface KoHChallengeInfo {
  challengeId: number
  title: string
  category: ChallengeCategory
  resultType: KoHResultType
  settlement: KoHSettlement
  normalize: boolean
  normalizeTarget: number
  lastReportAt?: number | null
  lastUnit?: string | null
  lastUnitSequence?: number | null
}

export interface KoHChallengeScore {
  challengeId: number
  points: number
  lastUnitDelta: number
  lastReportAt?: number | null
}

export interface KoHTeamScoreRow {
  rank: number
  divisionRank?: number | null
  teamId: number
  teamName: string
  divisionId?: number | null
  division?: string | null
  avatar?: string | null
  total: number
  lastUnitDelta: number
  challenges: KoHChallengeScore[]
}

export interface KoHScoreboardModel {
  updateTimeUtc: number
  challenges: KoHChallengeInfo[]
  teams: KoHTeamScoreRow[]
  divisions: KoHDivisionItem[]
}

export interface KoHTimelinePoint {
  time: number
  score: number
}

export interface KoHTeamTimeline {
  teamId: number
  teamName: string
  division?: string | null
  items: KoHTimelinePoint[]
}

export interface KoHTimelineDivision {
  divisionId: number
  teams: KoHTeamTimeline[]
}

export interface KoHTimelineModel {
  updateTimeUtc?: number
  scope: string
  divisions: KoHTimelineDivision[]
}

export interface TotalTeamScoreRow {
  rank: number
  divisionRank?: number | null
  teamId: number
  teamName: string
  divisionId?: number | null
  division?: string | null
  avatar?: string | null
  jeopardyScore: number
  koHScore: number
  total: number
}

export interface TotalScoreboardModel {
  updateTimeUtc: number
  teams: TotalTeamScoreRow[]
  divisions: KoHDivisionItem[]
}

export interface KoHAdminResultItem {
  participationId: number
  teamName?: string | null
  rank?: number | null
  score?: number | null
  points: number
  ignored: boolean
}

export interface KoHAdminUnitModel {
  unitId: number
  roundId: string
  sequence: number
  revision: number
  effective: boolean
  acceptedAt: number
  results: KoHAdminResultItem[]
}

export interface KoHTestTeamModel {
  participationId: number
  teamName: string
  token: string
}

export interface KoHTestSessionModel {
  sessionId: string
  createdAt: number
  expiresAt: number
  containerEntry?: string | null
  teams: KoHTestTeamModel[]
}

export interface KoHAdminChallengeModel {
  challengeId: number
  title: string
  isEnabled: boolean
  resultType: KoHResultType
  settlement: KoHSettlement
  highPoints: number
  lowPoints: number
  decay: number
  rankLimit?: number | null
  normalize: boolean
  normalizeTarget: number
  configVersion: number
  reporterUpdatedAt?: number | null
  eligibleCount: number
  eligibilityVersion: string
  eventSubscribers: number
  reporterEligibilityVersion?: string | null
  reporterEligibilityAt?: number | null
  canRestart: boolean
  canReset: boolean
  resourcesDeletedAt?: number | null
  containerEntry?: string | null
  containerRunning: boolean
  healthStatus: KoHHealthStatus
  healthCheckedAt?: number | null
  lastReportAt?: number | null
  reportCount: number
  testSession?: KoHTestSessionModel | null
  testLastReportAt?: number | null
  testReportCount: number
  units: KoHAdminUnitModel[]
  testUnits: KoHAdminUnitModel[]
}

export interface KoHAdminStateModel {
  updateTimeUtc: number
  gameEnded: boolean
  canCleanupResources: boolean
  challenges: KoHAdminChallengeModel[]
  teams: KoHTeamScoreRow[]
  divisions: KoHDivisionItem[]
}

const get = <T>(url: string) => api.instance.get<T>(url).then((res) => res.data)

export const useKoHScoreboard = (gameId: number, options?: SWRConfiguration) =>
  useSWR<KoHScoreboardModel>(
    gameId > 0 ? `/api/game/${gameId}/koh/scoreboard` : null,
    get,
    {
      shouldRetryOnError: false,
      ...options,
    }
  )

export const useKoHTimeline = (gameId: number, options?: SWRConfiguration) =>
  useSWR<KoHTimelineModel>(
    gameId > 0 ? `/api/game/${gameId}/koh/timeline` : null,
    get,
    {
      shouldRetryOnError: false,
      ...options,
    }
  )

export const useTotalScoreboard = (gameId: number, options?: SWRConfiguration) =>
  useSWR<TotalScoreboardModel>(
    gameId > 0 ? `/api/game/${gameId}/total/scoreboard` : null,
    get,
    {
      shouldRetryOnError: false,
      ...options,
    }
  )

export const useAdminKoHState = (gameId: number, options?: SWRConfiguration) =>
  useSWR<KoHAdminStateModel>(
    gameId > 0 ? `/api/edit/games/${gameId}/koh` : null,
    get,
    {
      shouldRetryOnError: false,
      ...options,
    }
  )

export const useAdminKoHChallenge = (gameId: number, challengeId: number, options?: SWRConfiguration) =>
  useSWR<KoHAdminChallengeModel>(
    gameId > 0 && challengeId > 0 ? `/api/edit/games/${gameId}/challenges/${challengeId}/koh` : null,
    get,
    {
      shouldRetryOnError: false,
      ...options,
    }
  )

const base = (gameId: number, challengeId: number) => `/api/edit/games/${gameId}/challenges/${challengeId}/koh`

export const restartKoHContainer = (gameId: number, challengeId: number) =>
  api.instance.post(`${base(gameId, challengeId)}/container/rebuild`)

export const resetKoHGame = (gameId: number, challengeId: number) =>
  api.instance.post(`${base(gameId, challengeId)}/reset`)

export const cleanupKoHGameResources = (gameId: number) =>
  api.instance.post(`/api/edit/games/${gameId}/koh/cleanup`)

export const createKoHTestSession = (gameId: number, challengeId: number) =>
  api.instance.post<KoHTestSessionModel>(`${base(gameId, challengeId)}/testsession`).then((res) => res.data)

export const deleteKoHTestSession = (gameId: number, challengeId: number) =>
  api.instance.delete(`${base(gameId, challengeId)}/testsession`)
