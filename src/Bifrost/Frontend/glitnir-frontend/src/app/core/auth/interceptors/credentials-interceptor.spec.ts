import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { firstValueFrom } from 'rxjs';
import { credentialsInterceptor } from './credentials-interceptor';

describe('credentialsInterceptor', () => {
  let httpClient: HttpClient;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(withInterceptors([credentialsInterceptor])), provideHttpClientTesting()],
    });
    httpClient = TestBed.inject(HttpClient);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    http.verify();
  });

  it('sets withCredentials on /api/ requests', async () => {
    const promise = firstValueFrom(httpClient.get('/api/students/me'));

    const req = http.expectOne('/api/students/me');
    expect(req.request.withCredentials).toBe(true);
    req.flush({});

    await promise;
  });

  it('does not modify non-API requests', async () => {
    const promise = firstValueFrom(httpClient.get('/assets/config.json'));

    const req = http.expectOne('/assets/config.json');
    expect(req.request.withCredentials).toBe(false);
    req.flush({});

    await promise;
  });
});
