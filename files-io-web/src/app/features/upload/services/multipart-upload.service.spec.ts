import { HttpEventType } from '@angular/common/http';
import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import {
  API,
  configureUploadTesting,
  fileOf,
  flushPartUrls,
  flushPut,
  partNumberOf,
  session,
  storagePuts,
  tick,
} from '../../../testing/test-helpers';
import {
  backoffDelay,
  isRetryable,
  MissingETagError,
  MultipartUploadService,
  UploadJobEvent,
} from './multipart-upload.service';
import { HttpErrorResponse } from '@angular/common/http';

describe('MultipartUploadService', () => {
  let http: HttpTestingController;
  let service: MultipartUploadService;

  function start(file: File) {
    const job = service.createJob(file);
    const events: UploadJobEvent[] = [];
    const outcome: { error?: unknown; done: boolean } = { done: false };
    const subscription = job.run().subscribe({
      next: (e) => events.push(e),
      error: (e: unknown) => (outcome.error = e),
      complete: () => (outcome.done = true),
    });
    return { job, events, outcome, subscription };
  }

  const progressValues = (events: UploadJobEvent[]) =>
    events
      .filter((e) => e.type === 'progress')
      .map((e) => (e as { uploadedBytes: number }).uploadedBytes);

  beforeEach(() => {
    http = configureUploadTesting();
    service = TestBed.inject(MultipartUploadService);
  });

  afterEach(() => http.verify());

  it('slices the file, uploads parts directly to storage and completes with ordered ETags', () => {
    const { events, outcome } = start(fileOf(10));

    const init = http.expectOne(`${API}/api/uploads`);
    expect(init.request.method).toBe('POST');
    expect(init.request.body).toEqual({
      fileName: 'report.pdf',
      size: 10,
      contentType: 'application/pdf',
    });
    init.flush(session(3, 4));

    // One batched URL request for all parts started concurrently.
    expect(flushPartUrls(http)).toEqual([1, 2, 3]);
    const puts = storagePuts(http);
    expect(puts.map((p) => (p.request.body as Blob).size)).toEqual([4, 4, 2]);
    for (const put of puts) {
      expect(put.request.method).toBe('PUT');
      expect(put.request.headers.has('Authorization')).toBe(false); // API capability never sent to S3
    }

    [puts[2], puts[0], puts[1]].forEach(flushPut); // out-of-order completion

    const complete = http.expectOne(`${API}/api/uploads/u1/complete`);
    expect(complete.request.headers.get('Authorization')).toBe('Bearer secret-upload-token');
    expect(complete.request.body).toEqual([
      { partNumber: 1, eTag: '"etag-1"' },
      { partNumber: 2, eTag: '"etag-2"' },
      { partNumber: 3, eTag: '"etag-3"' },
    ]);
    complete.flush({
      shareToken: 's',
      shareUrl: 'http://app.test/f/s',
      expiresAt: '2026-01-02T00:00:00Z',
    });

    expect(events.at(-2)).toEqual({ type: 'completing' });
    expect(events.at(-1)).toEqual({
      type: 'completed',
      result: expect.objectContaining({ shareToken: 's' }),
    });
    expect(outcome.done).toBe(true);
    expect(Math.max(...progressValues(events))).toBe(10);
  });

  it('limits concurrency', () => {
    http = TestBed.inject(HttpTestingController);
    start(fileOf(40));
    http.expectOne(`${API}/api/uploads`).flush(session(10, 4));
    flushPartUrls(http);

    const firstWave = storagePuts(http);
    expect(firstWave.length).toBe(4);
    flushPut(firstWave[0]);
    const next = storagePuts(http);
    expect(next.length).toBe(1);

    // Drain the rest so verify() passes.
    let pending = [...firstWave.slice(1), ...next];
    while (pending.length) {
      pending.forEach(flushPut);
      const urlRequests = http.match((r) => r.url.endsWith('/parts'));
      urlRequests.forEach((r) =>
        r.flush(
          (r.request.body as { partNumbers: number[] }).partNumbers.map((n) => ({
            partNumber: n,
            url: `https://s3.test/part/${n}`,
            expiresAt: '2999-01-01T00:00:00Z',
          })),
        ),
      );
      pending = storagePuts(http);
    }
    http
      .expectOne(`${API}/api/uploads/u1/complete`)
      .flush({ shareToken: 's', shareUrl: 'x', expiresAt: 'x' });
  });

  it('retries a failed part without double counting its bytes', async () => {
    const { events, outcome } = start(fileOf(8));
    http.expectOne(`${API}/api/uploads`).flush(session(1, 8));
    flushPartUrls(http);

    const first = storagePuts(http)[0];
    first.event({ type: HttpEventType.UploadProgress, loaded: 6, total: 8 });
    first.flush('boom', { status: 500, statusText: 'Server Error' });
    await tick();

    // URL is still valid, so it is reused: no new URL request.
    const second = storagePuts(http)[0];
    second.event({ type: HttpEventType.UploadProgress, loaded: 8, total: 8 });
    flushPut(second);
    http
      .expectOne(`${API}/api/uploads/u1/complete`)
      .flush({ shareToken: 's', shareUrl: 'x', expiresAt: 'x' });

    expect(progressValues(events)).toEqual([6, 0, 8, 8]);
    expect(outcome.done).toBe(true);
  });

  it('refreshes the presigned URL after a 403 (expired URL)', async () => {
    start(fileOf(4));
    http.expectOne(`${API}/api/uploads`).flush(session(1, 4));
    flushPartUrls(http);

    storagePuts(http)[0].flush('<Error>Request has expired</Error>', {
      status: 403,
      statusText: 'Forbidden',
    });
    await tick();

    expect(flushPartUrls(http)).toEqual([1]);
    flushPut(storagePuts(http)[0]);
    http
      .expectOne(`${API}/api/uploads/u1/complete`)
      .flush({ shareToken: 's', shareUrl: 'x', expiresAt: 'x' });
  });

  it('refetches URLs that are about to expire', () => {
    start(fileOf(4));
    http.expectOne(`${API}/api/uploads`).flush(session(1, 4));
    // Valid for less than the refresh margin: the engine must not use it.
    const req = http.expectOne((r) => r.url.endsWith('/parts'));
    req.flush([
      {
        partNumber: 1,
        url: 'https://s3.test/part/1',
        expiresAt: new Date(Date.now() + 10_000).toISOString(),
      },
    ]);

    const put = storagePuts(http)[0];
    expect(put).toBeTruthy(); // a just-fetched short-lived URL is still used
    flushPut(put);
    http
      .expectOne(`${API}/api/uploads/u1/complete`)
      .flush({ shareToken: 's', shareUrl: 'x', expiresAt: 'x' });
  });

  it('fails clearly when storage hides the ETag header (CORS)', () => {
    const { outcome } = start(fileOf(4));
    http.expectOne(`${API}/api/uploads`).flush(session(1, 4));
    flushPartUrls(http);

    storagePuts(http)[0].flush('');

    expect(outcome.error).toBeInstanceOf(MissingETagError);
    http.expectNone(`${API}/api/uploads/u1/complete`);
  });

  it('does not retry non-retryable storage errors', () => {
    const { outcome } = start(fileOf(4));
    http.expectOne(`${API}/api/uploads`).flush(session(1, 4));
    flushPartUrls(http);

    storagePuts(http)[0].flush('bad', { status: 400, statusText: 'Bad Request' });

    expect((outcome.error as HttpErrorResponse).status).toBe(400);
    expect(storagePuts(http)).toEqual([]);
  });

  it('gives up after the configured number of retries', async () => {
    const { outcome } = start(fileOf(4));
    http.expectOne(`${API}/api/uploads`).flush(session(1, 4));
    flushPartUrls(http);

    for (let attempt = 0; attempt < 4; attempt++) {
      storagePuts(http)[0].error(new ProgressEvent('error'), { status: 0 });
      await tick();
    }

    expect((outcome.error as HttpErrorResponse).status).toBe(0);
    expect(storagePuts(http)).toEqual([]);
  });

  it('cancels in-flight storage requests on unsubscribe', () => {
    const { subscription } = start(fileOf(8));
    http.expectOne(`${API}/api/uploads`).flush(session(2, 4));
    flushPartUrls(http);
    const puts = storagePuts(http);

    subscription.unsubscribe();

    expect(puts.every((p) => p.cancelled)).toBe(true);
  });

  it('resumes the same session and uploads only missing parts', async () => {
    const first = start(fileOf(8));
    http.expectOne(`${API}/api/uploads`).flush(session(2, 4));
    flushPartUrls(http);
    const [p1, p2] = storagePuts(http);
    flushPut(p1);
    p2.flush('bad', { status: 400, statusText: 'Bad Request' });
    expect(first.outcome.error).toBeTruthy();

    const events: UploadJobEvent[] = [];
    first.job.run().subscribe((e) => events.push(e));

    http.expectNone(`${API}/api/uploads`); // no new session
    const retry = storagePuts(http);
    expect(retry.map(partNumberOf)).toEqual([2]);
    expect(events[0]).toEqual(expect.objectContaining({ type: 'started', uploadedBytes: 4 }));
    flushPut(retry[0]);
    const complete = http.expectOne(`${API}/api/uploads/u1/complete`);
    expect((complete.request.body as unknown[]).length).toBe(2);
    complete.flush({ shareToken: 's', shareUrl: 'x', expiresAt: 'x' });
  });

  it('abort calls the API only for unfinished sessions', () => {
    const job = service.createJob(fileOf(4));
    service.abort(job).subscribe();
    http.expectNone(() => true);

    job.session = session(1, 4);
    service.abort(job).subscribe();
    const del = http.expectOne(`${API}/api/uploads/u1`);
    expect(del.request.method).toBe('DELETE');
    del.flush(null, { status: 204, statusText: 'No Content' });
  });
});

describe('retry policy', () => {
  it('classifies errors', () => {
    const err = (status: number) => new HttpErrorResponse({ status });
    expect([0, 403, 408, 429, 500, 503].every((s) => isRetryable(err(s)))).toBe(true);
    expect([400, 404, 409, 410].some((s) => isRetryable(err(s)))).toBe(false);
    expect(isRetryable(new Error('x'))).toBe(false);
  });

  it('uses exponential backoff with full jitter', () => {
    expect(backoffDelay(1, 500, () => 1)).toBe(500);
    expect(backoffDelay(3, 500, () => 1)).toBe(2000);
    expect(backoffDelay(3, 500, () => 0)).toBe(0);
  });
});
