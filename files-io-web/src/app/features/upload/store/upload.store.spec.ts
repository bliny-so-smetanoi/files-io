import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import {
  API,
  configureUploadTesting,
  fileOf,
  flushPartUrls,
  flushPut,
  session,
  storagePuts,
} from '../../../testing/test-helpers';
import { UploadStore } from './upload.store';

describe('UploadStore', () => {
  let http: HttpTestingController;
  let store: UploadStore;

  beforeEach(() => {
    http = configureUploadTesting({ maxRetries: 0 });
    store = TestBed.inject(UploadStore);
  });

  afterEach(() => http.verify());

  it('walks through initiating → uploading → completing → completed', () => {
    store.start(fileOf(4));
    expect(store.view().status).toBe('initiating');

    http.expectOne(`${API}/api/uploads`).flush(session(1, 4));
    expect(store.view().status).toBe('uploading');

    flushPartUrls(http);
    flushPut(storagePuts(http)[0]);
    expect(store.view().status).toBe('completing');
    expect(store.canCancel()).toBe(false);

    http
      .expectOne(`${API}/api/uploads/u1/complete`)
      .flush({ shareToken: 's', shareUrl: 'http://app.test/f/s', expiresAt: 'x' });
    expect(store.view().status).toBe('completed');
    expect(store.view().result?.shareUrl).toBe('http://app.test/f/s');
    expect(store.progress()).toBe(100);
  });

  it('rejects empty and oversized files before contacting the API', () => {
    store.start(fileOf(0));
    expect(store.view().status).toBe('error');
    store.start(fileOf(1001));
    expect(store.view().error).toContain('больше');
    http.expectNone(`${API}/api/uploads`);
  });

  it('cancel aborts requests and the server session', () => {
    store.start(fileOf(8));
    http.expectOne(`${API}/api/uploads`).flush(session(2, 4));
    flushPartUrls(http);
    const puts = storagePuts(http);

    store.cancel();

    expect(puts.every((p) => p.cancelled)).toBe(true);
    expect(store.view().status).toBe('cancelled');
    const del = http.expectOne(`${API}/api/uploads/u1`);
    expect(del.request.method).toBe('DELETE');
    del.flush(null, { status: 204, statusText: 'No Content' });
  });

  it('shows API validation messages', () => {
    store.start(fileOf(4));
    http.expectOne(`${API}/api/uploads`).flush(
      {
        status: 400,
        code: 'validation_failed',
        errors: { fileName: ['File name is reserved.'] },
      },
      { status: 400, statusText: 'Bad Request' },
    );
    expect(store.view().status).toBe('error');
    expect(store.view().error).toBe('File name is reserved.');
  });

  it('retry resumes the same session after a transient failure', () => {
    store.start(fileOf(8));
    http.expectOne(`${API}/api/uploads`).flush(session(2, 4));
    flushPartUrls(http);
    const [p1, p2] = storagePuts(http);
    flushPut(p1);
    p2.flush('', { status: 503, statusText: 'Slow Down' });
    expect(store.view().status).toBe('error');
    expect(store.canRetry()).toBe(true);

    store.retry();

    http.expectNone(`${API}/api/uploads`);
    flushPut(storagePuts(http)[0]);
    http
      .expectOne(`${API}/api/uploads/u1/complete`)
      .flush({ shareToken: 's', shareUrl: 'x', expiresAt: 'x' });
    expect(store.view().status).toBe('completed');
  });

  it('retry starts over when the session cannot be resumed', () => {
    store.start(fileOf(4));
    http.expectOne(`${API}/api/uploads`).flush(session(1, 4));
    flushPartUrls(http);
    flushPut(storagePuts(http)[0]);
    http
      .expectOne(`${API}/api/uploads/u1/complete`)
      .flush(
        { status: 409, code: 'upload_lost', title: 'The upload no longer exists in storage.' },
        { status: 409, statusText: 'Conflict' },
      );

    store.retry();

    expect(store.view().status).toBe('initiating');
    http.expectOne(`${API}/api/uploads`).flush(session(1, 4));
    flushPartUrls(http);
    flushPut(storagePuts(http)[0]);
    http
      .expectOne(`${API}/api/uploads/u1/complete`)
      .flush({ shareToken: 's', shareUrl: 'x', expiresAt: 'x' });
  });
});
