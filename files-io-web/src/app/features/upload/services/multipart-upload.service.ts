import {
  HttpBackend,
  HttpClient,
  HttpErrorResponse,
  HttpEvent,
  HttpEventType,
  HttpResponse,
} from '@angular/common/http';
import { inject, Injectable, InjectionToken } from '@angular/core';
import {
  defer,
  filter,
  finalize,
  from,
  map,
  mergeMap,
  Observable,
  of,
  retry,
  shareReplay,
  switchMap,
  tap,
  throwError,
  timer,
  toArray,
} from 'rxjs';
import {
  CompletedPart,
  CompleteUploadResponse,
  InitiateUploadResponse,
} from '../../../core/api/api.models';
import { FilesApiService } from '../../../core/api/files-api.service';

export interface MultipartUploadOptions {
  /** Parts uploaded in parallel. */
  concurrency: number;
  /** Retries per part after the first attempt. */
  maxRetries: number;
  /** Base for exponential backoff with full jitter. */
  baseDelayMs: number;
  /** Part URLs requested per API call. */
  urlBatchSize: number;
  /** Refresh a cached part URL when it expires within this window. */
  urlRefreshMarginMs: number;
}

export const DEFAULT_MULTIPART_OPTIONS: MultipartUploadOptions = {
  concurrency: 4,
  maxRetries: 3,
  baseDelayMs: 500,
  urlBatchSize: 10,
  urlRefreshMarginMs: 60_000,
};

export const MULTIPART_UPLOAD_OPTIONS = new InjectionToken<MultipartUploadOptions>(
  'MULTIPART_UPLOAD_OPTIONS',
  {
    factory: () => DEFAULT_MULTIPART_OPTIONS,
  },
);

export type UploadJobEvent =
  | { type: 'started'; session: InitiateUploadResponse; uploadedBytes: number }
  | { type: 'progress'; uploadedBytes: number }
  | { type: 'completing' }
  | { type: 'completed'; result: CompleteUploadResponse };

/** Thrown when S3 does not expose the ETag header (bucket CORS must list `ETag` in ExposeHeaders). */
export class MissingETagError extends Error {
  constructor() {
    super('Storage response has no ETag header. Check the bucket CORS ExposeHeaders setting.');
    this.name = 'MissingETagError';
  }
}

/**
 * One file upload. Keeps the session and finished parts, so `run()` can be called again after a
 * failure to resume: only parts without an ETag are uploaded again.
 */
export class UploadJob {
  session: InitiateUploadResponse | null = null;
  completed = false;

  private readonly etags = new Map<number, string>();
  private readonly inFlight = new Map<number, number>();
  private readonly urls = new Map<number, { url: string; expiresAt: number }>();
  private readonly urlRequests = new Map<number, Observable<void>>();
  private finishedBytes = 0;

  constructor(
    readonly file: File,
    private readonly api: FilesApiService,
    /** HttpClient without interceptors: S3 must never receive API headers. */
    private readonly storageHttp: HttpClient,
    private readonly options: MultipartUploadOptions,
    private readonly now: () => number = Date.now,
  ) {}

  /** Bytes confirmed by storage plus bytes of parts currently in flight. */
  get uploadedBytes(): number {
    let total = this.finishedBytes;
    for (const loaded of this.inFlight.values()) {
      total += loaded;
    }
    return Math.min(total, this.file.size);
  }

  run(): Observable<UploadJobEvent> {
    return new Observable<UploadJobEvent>((subscriber) => {
      const emitProgress = () =>
        subscriber.next({ type: 'progress', uploadedBytes: this.uploadedBytes });
      const subscription = this.ensureSession()
        .pipe(
          tap((session) =>
            subscriber.next({ type: 'started', session, uploadedBytes: this.uploadedBytes }),
          ),
          switchMap((session) =>
            from(this.pendingParts(session)).pipe(
              mergeMap(
                (partNumber) => this.uploadPart(session, partNumber, emitProgress),
                this.options.concurrency,
              ),
              toArray(),
              tap(() => subscriber.next({ type: 'completing' })),
              // Complete only after every part succeeded.
              switchMap(() =>
                this.api.complete(session.uploadId, session.uploadToken, this.completedParts()),
              ),
            ),
          ),
        )
        .subscribe({
          next: (result) => {
            this.completed = true;
            subscriber.next({ type: 'completed', result });
            subscriber.complete();
          },
          error: (error: unknown) => subscriber.error(error),
        });
      return () => subscription.unsubscribe();
    });
  }

  private ensureSession(): Observable<InitiateUploadResponse> {
    if (this.session) {
      return of(this.session);
    }
    return this.api
      .initiate({
        fileName: this.file.name,
        size: this.file.size,
        contentType: this.file.type || 'application/octet-stream',
      })
      .pipe(tap((session) => (this.session = session)));
  }

  private pendingParts(session: InitiateUploadResponse): number[] {
    const parts: number[] = [];
    for (let n = 1; n <= session.partCount; n++) {
      if (!this.etags.has(n)) {
        parts.push(n);
      }
    }
    return parts;
  }

  private completedParts(): CompletedPart[] {
    return [...this.etags.entries()]
      .sort(([a], [b]) => a - b)
      .map(([partNumber, eTag]) => ({ partNumber, eTag }));
  }

  private blobFor(session: InitiateUploadResponse, partNumber: number): Blob {
    const start = (partNumber - 1) * session.partSize;
    // Blob.slice is lazy: the file is never read into memory as a whole.
    return this.file.slice(start, Math.min(start + session.partSize, this.file.size));
  }

  private uploadPart(
    session: InitiateUploadResponse,
    partNumber: number,
    onProgress: () => void,
  ): Observable<string> {
    const blob = this.blobFor(session, partNumber);
    return defer(() => this.partUrl(session, partNumber)).pipe(
      switchMap((url) =>
        this.storageHttp.put(url, blob, {
          observe: 'events',
          reportProgress: true,
          responseType: 'text',
        }),
      ),
      tap((event: HttpEvent<string>) => {
        if (event.type === HttpEventType.UploadProgress) {
          this.inFlight.set(partNumber, Math.min(event.loaded, blob.size));
          onProgress();
        }
      }),
      filter((event): event is HttpResponse<string> => event.type === HttpEventType.Response),
      map((response) => {
        const etag = response.headers.get('ETag');
        if (!etag) {
          throw new MissingETagError();
        }
        return etag; // kept verbatim, quotes included
      }),
      tap((etag) => {
        this.etags.set(partNumber, etag);
        this.inFlight.delete(partNumber);
        this.finishedBytes += blob.size;
        onProgress();
      }),
      retry({
        count: this.options.maxRetries,
        delay: (error: unknown, attempt: number) => {
          // A retried part restarts from zero: never count its bytes twice.
          this.inFlight.delete(partNumber);
          onProgress();
          if (!isRetryable(error)) {
            return throwError(() => error);
          }
          if (error instanceof HttpErrorResponse && error.status === 403) {
            this.urls.delete(partNumber); // most likely an expired presigned URL
          }
          return timer(backoffDelay(attempt, this.options.baseDelayMs));
        },
      }),
    );
  }

  /**
   * Returns a valid presigned URL. Missing URLs are fetched in batches for upcoming parts; parts
   * started concurrently share one in-flight batch request instead of each issuing their own.
   */
  private partUrl(session: InitiateUploadResponse, partNumber: number): Observable<string> {
    // After a fetch, use the URL even if it is short-lived: it is the freshest one the API will issue.
    const cachedUrl = () => {
      const url = this.urls.get(partNumber)?.url;
      if (!url) {
        throw new Error(`API returned no URL for part ${partNumber}`);
      }
      return url;
    };

    const fresh = this.freshUrl(partNumber);
    if (fresh) {
      return of(fresh);
    }

    const pending = this.urlRequests.get(partNumber);
    if (pending) {
      return pending.pipe(map(cachedUrl));
    }

    const batch = [partNumber];
    for (
      let n = partNumber + 1;
      n <= session.partCount && batch.length < this.options.urlBatchSize;
      n++
    ) {
      if (!this.etags.has(n) && !this.urlRequests.has(n) && !this.freshUrl(n)) {
        batch.push(n);
      }
    }

    const request = this.api.partUrls(session.uploadId, session.uploadToken, batch).pipe(
      tap((urls) => {
        for (const u of urls) {
          this.urls.set(u.partNumber, { url: u.url, expiresAt: Date.parse(u.expiresAt) });
        }
      }),
      map(() => undefined),
      finalize(() => batch.forEach((n) => this.urlRequests.delete(n))),
      // refCount: cancelling every waiting part also cancels the request.
      shareReplay({ bufferSize: 1, refCount: true }),
    );
    batch.forEach((n) => this.urlRequests.set(n, request));
    return request.pipe(map(cachedUrl));
  }

  private freshUrl(partNumber: number): string | null {
    const cached = this.urls.get(partNumber);
    return cached && cached.expiresAt - this.now() > this.options.urlRefreshMarginMs
      ? cached.url
      : null;
  }
}

/** Network errors, timeouts, throttling, server errors and expired URLs are retried; validation errors are not. */
export function isRetryable(error: unknown): boolean {
  if (!(error instanceof HttpErrorResponse)) {
    return false;
  }
  return (
    error.status === 0 ||
    error.status === 403 ||
    error.status === 408 ||
    error.status === 429 ||
    error.status >= 500
  );
}

/** Exponential backoff with full jitter. */
export function backoffDelay(
  attempt: number,
  baseDelayMs: number,
  random: () => number = Math.random,
): number {
  const ceiling = baseDelayMs * 2 ** (attempt - 1);
  return Math.round(random() * ceiling);
}

@Injectable({ providedIn: 'root' })
export class MultipartUploadService {
  private readonly api = inject(FilesApiService);
  private readonly options = inject(MULTIPART_UPLOAD_OPTIONS);
  /** Bypasses interceptors (no API headers to S3); uses the XHR backend for upload progress. */
  private readonly storageHttp = new HttpClient(inject(HttpBackend));

  createJob(file: File): UploadJob {
    return new UploadJob(file, this.api, this.storageHttp, this.options);
  }

  /** Best-effort abort of an unfinished session; errors are ignored (lifecycle cleans up). */
  abort(job: UploadJob): Observable<void> {
    if (!job.session || job.completed) {
      return of(undefined);
    }
    return this.api.abort(job.session.uploadId, job.session.uploadToken);
  }
}
