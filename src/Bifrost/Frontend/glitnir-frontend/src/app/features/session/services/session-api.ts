import { HttpClient, httpResource, HttpResourceRef } from '@angular/common/http';
import { Service, inject } from '@angular/core';
import { Observable } from 'rxjs';
import {
  ArchiveResult,
  SessionDetail,
  SessionGeneration,
  SessionStatus,
  SessionSummary,
  StudentSessionDetail,
  StudentSessionSummary,
  TeacherStatistics,
} from '../session.model';

@Service()
export class SessionApi {
  private readonly http = inject(HttpClient);

  getStudentSessions(): HttpResourceRef<StudentSessionSummary[]> {
    return httpResource<StudentSessionSummary[]>(
      () => ({
        url: '/api/students/sessions',
        method: 'GET',
        withCredentials: true,
      }),
      { defaultValue: [] },
    );
  }

  getTeacherSessions(): HttpResourceRef<SessionSummary[]> {
    return httpResource<SessionSummary[]>(
      () => ({
        url: '/api/teachers/sessions',
        method: 'GET',
        withCredentials: true,
      }),
      { defaultValue: [] },
    );
  }

  getStudentSession(id: () => string): HttpResourceRef<StudentSessionDetail | undefined> {
    return httpResource<StudentSessionDetail>(() => ({
      url: `/api/students/sessions/${id()}`,
      method: 'GET',
      withCredentials: true,
    }));
  }

  getTeacherSession(id: () => string): HttpResourceRef<SessionDetail | undefined> {
    return httpResource<SessionDetail>(() => ({
      url: `/api/teachers/sessions/${id()}`,
      method: 'GET',
      withCredentials: true,
    }));
  }

  getStudentGenerations(id: () => string): HttpResourceRef<SessionGeneration[]> {
    return httpResource<SessionGeneration[]>(
      () => ({
        url: `/api/students/sessions/${id()}/archives`,
        method: 'GET',
        withCredentials: true,
      }),
      { defaultValue: [] },
    );
  }

  getTeacherArchives(id: () => string): HttpResourceRef<SessionGeneration[]> {
    return httpResource<SessionGeneration[]>(
      () => ({
        url: `/api/teachers/sessions/${id()}/archives`,
        method: 'GET',
        withCredentials: true,
      }),
      { defaultValue: [] },
    );
  }

  getTeacherStatistics(id: () => string): HttpResourceRef<TeacherStatistics> {
    return httpResource<TeacherStatistics>(
      () => ({
        url: `/api/teachers/sessions/${id()}/statistics`,
        method: 'GET',
        withCredentials: true,
      }),
      {
        defaultValue: {
          physicalCount: 0,
          digitalCount: 0,
          helpedStudentCount: 0,
          averageWaitMinutes: null,
        },
      },
    );
  }

  getSessionStatus(id: () => string): HttpResourceRef<SessionStatus> {
    return httpResource<SessionStatus>(
      () => ({
        url: `/api/students/sessions/${id()}/queue/status`,
        method: 'GET',
        withCredentials: true,
      }),
      { defaultValue: { waitingCount: 0, estimatedWaitMinutes: null } },
    );
  }

  deleteSession(id: string): Observable<void> {
    return this.http.delete<void>(`/api/teachers/sessions/${id}`, {
      withCredentials: true,
    });
  }

  archiveSession(id: string, expectedGeneration: number, title: string): Observable<ArchiveResult> {
    return this.http.post<ArchiveResult>(
      `/api/teachers/sessions/${id}/archive`,
      { expectedGeneration, title },
      { withCredentials: true },
    );
  }

  clearSession(id: string, expectedGeneration: number): Observable<void> {
    return this.http.post<void>(
      `/api/teachers/sessions/${id}/clear`,
      { expectedGeneration },
      { withCredentials: true },
    );
  }

  joinSession(code: string): Observable<StudentSessionSummary> {
    return this.http.post<StudentSessionSummary>(
      '/api/students/sessions/join',
      { code },
      { withCredentials: true },
    );
  }

  joinTeacherSession(code: string): Observable<SessionDetail> {
    return this.http.post<SessionDetail>(
      '/api/teachers/sessions/join',
      { code },
      { withCredentials: true },
    );
  }

  createSession(title: string): Observable<SessionDetail> {
    return this.http.post<SessionDetail>(
      '/api/teachers/sessions',
      { title },
      { withCredentials: true },
    );
  }

  renameSession(id: string, title: string): Observable<SessionDetail> {
    return this.http.patch<SessionDetail>(
      `/api/teachers/sessions/${id}`,
      { title },
      { withCredentials: true },
    );
  }
}
