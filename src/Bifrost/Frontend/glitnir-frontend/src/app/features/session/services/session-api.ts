import { HttpClient, httpResource, HttpResourceRef } from '@angular/common/http';
import { Service, inject } from '@angular/core';
import { Observable } from 'rxjs';
import {
  ArchiveResult,
  SessionGeneration,
  SessionStatus,
  StudentSessionSummary,
  TeacherSessionDetail,
  TeacherSessionSummary,
  TeacherStatistics,
} from '../session.model';

@Service()
export class SessionApi {
  private readonly http = inject(HttpClient);

  getStudentSessions(): HttpResourceRef<StudentSessionSummary[]> {
    return httpResource<StudentSessionSummary[]>(() => '/api/students/sessions', {
      defaultValue: [],
    });
  }

  getTeacherSessions(): HttpResourceRef<TeacherSessionSummary[]> {
    return httpResource<TeacherSessionSummary[]>(() => '/api/teachers/sessions', {
      defaultValue: [],
    });
  }

  getStudentSession(id: () => string): HttpResourceRef<StudentSessionSummary | undefined> {
    return httpResource<StudentSessionSummary>(() => `/api/students/sessions/${id()}`);
  }

  getTeacherSession(id: () => string): HttpResourceRef<TeacherSessionDetail | undefined> {
    return httpResource<TeacherSessionDetail>(() => `/api/teachers/sessions/${id()}`);
  }

  getStudentGenerations(id: () => string): HttpResourceRef<SessionGeneration[]> {
    return httpResource<SessionGeneration[]>(() => `/api/students/sessions/${id()}/archives`, {
      defaultValue: [],
    });
  }

  getTeacherArchives(id: () => string): HttpResourceRef<SessionGeneration[]> {
    return httpResource<SessionGeneration[]>(() => `/api/teachers/sessions/${id()}/archives`, {
      defaultValue: [],
    });
  }

  getTeacherStatistics(id: () => string): HttpResourceRef<TeacherStatistics> {
    return httpResource<TeacherStatistics>(() => `/api/teachers/sessions/${id()}/statistics`, {
      defaultValue: {
        physicalCount: 0,
        digitalCount: 0,
        helpedStudentCount: 0,
        averageWaitMinutes: null,
      },
    });
  }

  getSessionStatus(id: () => string): HttpResourceRef<SessionStatus> {
    return httpResource<SessionStatus>(() => `/api/students/sessions/${id()}/queue/status`, {
      defaultValue: { waitingCount: 0, estimatedWaitMinutes: null },
    });
  }

  deleteSession(id: string): Observable<void> {
    return this.http.delete<void>(`/api/teachers/sessions/${id}`);
  }

  archiveSession(id: string, expectedGeneration: number, title: string): Observable<ArchiveResult> {
    return this.http.post<ArchiveResult>(`/api/teachers/sessions/${id}/archive`, { expectedGeneration, title });
  }

  clearSession(id: string, expectedGeneration: number): Observable<void> {
    return this.http.post<void>(`/api/teachers/sessions/${id}/clear`, { expectedGeneration });
  }

  joinSession(code: string): Observable<StudentSessionSummary> {
    return this.http.post<StudentSessionSummary>('/api/students/sessions/join', { code });
  }

  joinTeacherSession(code: string): Observable<TeacherSessionDetail> {
    return this.http.post<TeacherSessionDetail>('/api/teachers/sessions/join', { code });
  }

  createSession(title: string): Observable<TeacherSessionDetail> {
    return this.http.post<TeacherSessionDetail>('/api/teachers/sessions', { title });
  }

  renameSession(id: string, title: string): Observable<TeacherSessionDetail> {
    return this.http.patch<TeacherSessionDetail>(`/api/teachers/sessions/${id}`, { title });
  }
}
