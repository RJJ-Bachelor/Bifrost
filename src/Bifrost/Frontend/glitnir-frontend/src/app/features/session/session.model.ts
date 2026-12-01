export interface StudentSessionSummary {
  id: string;
  title: string;
  currentGeneration: number;
  lastClearedAtUtc: string | null;
}

export type StudentSessionDetail = StudentSessionSummary;

export interface SessionDetail extends StudentSessionSummary {
  code: string;
  teacherCode: string;
}

export interface SessionSummary extends SessionDetail {
  waitingCount: number;
  unreservedWaitingCount: number;
}

export interface SessionListItem {
  id: string;
  title: string;
  waitingCount?: number;
}

export interface SessionStatus {
  waitingCount: number;
  estimatedWaitMinutes: number | null;
}

export interface SessionGeneration {
  id: string;
  sessionId: string;
  title: string;
  generation: number;
  startedAtUtc: string;
  archivedAtUtc: string;
  privateConversationCount: number;
  generalizedQuestionCount: number;
}

export interface TeacherStatistics {
  physicalCount: number;
  digitalCount: number;
  helpedStudentCount: number;
  averageWaitMinutes: number | null;
}

export interface ArchiveResult {
  id: string;
  sessionId: string;
  generation: number;
  currentGeneration: number;
  archivedAtUtc: string;
}
