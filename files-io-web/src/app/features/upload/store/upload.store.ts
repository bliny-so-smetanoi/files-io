import { HttpErrorResponse } from '@angular/common/http';
import { computed, DestroyRef, inject, Injectable, signal } from '@angular/core';
import { Subscription } from 'rxjs';
import { CompleteUploadResponse } from '../../../core/api/api.models';
import { apiProblem } from '../../../core/api/files-api.service';
import { APP_CONFIG } from '../../../core/config/app-config';
import {
  MissingETagError,
  MultipartUploadService,
  UploadJob,
} from '../services/multipart-upload.service';

/** idle → initiating → uploading → completing → completed; error and cancelled from any active state. */
export type UploadStatus =
  'idle' | 'initiating' | 'uploading' | 'completing' | 'completed' | 'cancelled' | 'error';

export interface UploadViewState {
  status: UploadStatus;
  fileName: string | null;
  size: number;
  uploadedBytes: number;
  bytesPerSecond: number;
  result: CompleteUploadResponse | null;
  error: string | null;
}

const INITIAL: UploadViewState = {
  status: 'idle',
  fileName: null,
  size: 0,
  uploadedBytes: 0,
  bytesPerSecond: 0,
  result: null,
  error: null,
};

/** API error codes after which the same session cannot be resumed. */
const TERMINAL_CODES = new Set([
  'upload_lost',
  'size_mismatch',
  'invalid_upload_state',
  'parts_mismatch',
  'upload_expired',
]);

/**
 * Owns the single active upload. Provided in root so the upload keeps running while the user
 * navigates inside the app. A page reload loses the upload token, so the upload must be restarted.
 */
@Injectable({ providedIn: 'root' })
export class UploadStore {
  private readonly uploads = inject(MultipartUploadService);
  private readonly maxFileSize = inject(APP_CONFIG).maxFileSizeBytes;
  private readonly state = signal<UploadViewState>(INITIAL);
  private job: UploadJob | null = null;
  private subscription: Subscription | null = null;
  private samples: { at: number; bytes: number }[] = [];
  private canResume = false;

  readonly view = this.state.asReadonly();
  readonly progress = computed(() => {
    const s = this.state();
    return s.size === 0 ? 0 : Math.min(100, Math.floor((s.uploadedBytes / s.size) * 100));
  });
  readonly isActive = computed(() =>
    ['initiating', 'uploading', 'completing'].includes(this.state().status),
  );
  /** Cancelling during completion would race with the server finishing the upload. */
  readonly canCancel = computed(() => ['initiating', 'uploading'].includes(this.state().status));
  /** Plain method (not computed): `job` is not a signal. Templates re-evaluate it on each status change. */
  canRetry(): boolean {
    return this.state().status === 'error' && this.job !== null;
  }

  constructor() {
    inject(DestroyRef).onDestroy(() => this.subscription?.unsubscribe());
  }

  /** Returns a validation message, or null when the file can be uploaded. */
  validate(file: File): string | null {
    if (file.size === 0) {
      return 'Пустые файлы не поддерживаются.';
    }
    if (file.size > this.maxFileSize) {
      return `Файл больше допустимого размера (${formatLimit(this.maxFileSize)}).`;
    }
    return null;
  }

  start(file: File): void {
    if (this.isActive()) {
      return;
    }
    const invalid = this.validate(file);
    if (invalid) {
      this.state.set({
        ...INITIAL,
        status: 'error',
        fileName: file.name,
        size: file.size,
        error: invalid,
      });
      this.job = null;
      return;
    }
    this.job = this.uploads.createJob(file);
    this.state.set({ ...INITIAL, status: 'initiating', fileName: file.name, size: file.size });
    this.run();
  }

  /** Resumes the same session when possible (only missing parts are sent), otherwise starts over. */
  retry(): void {
    if (!this.canRetry() || !this.job) {
      return;
    }
    if (!this.canResume) {
      this.start(this.job.file);
      return;
    }
    this.patch({ status: this.job.session ? 'uploading' : 'initiating', error: null });
    this.run();
  }

  cancel(): void {
    if (!this.canCancel() || !this.job) {
      return;
    }
    this.subscription?.unsubscribe(); // aborts in-flight XHRs
    this.subscription = null;
    const job = this.job;
    this.uploads.abort(job).subscribe({ error: () => undefined });
    this.job = null;
    this.patch({ status: 'cancelled', bytesPerSecond: 0 });
  }

  reset(): void {
    if (this.isActive()) {
      return;
    }
    this.job = null;
    this.state.set(INITIAL);
  }

  private run(): void {
    const job = this.job!;
    this.samples = [];
    this.subscription?.unsubscribe();
    this.subscription = job.run().subscribe({
      next: (event) => {
        switch (event.type) {
          case 'started':
            this.patch({ status: 'uploading', uploadedBytes: event.uploadedBytes });
            break;
          case 'progress':
            this.patch({
              uploadedBytes: event.uploadedBytes,
              bytesPerSecond: this.speed(event.uploadedBytes),
            });
            break;
          case 'completing':
            this.patch({ status: 'completing', uploadedBytes: job.file.size, bytesPerSecond: 0 });
            break;
          case 'completed':
            this.patch({ status: 'completed', result: event.result });
            break;
        }
      },
      error: (error: unknown) => {
        this.canResume = isResumable(error);
        this.patch({
          status: 'error',
          error: describe(error),
          bytesPerSecond: 0,
          uploadedBytes: job.uploadedBytes,
        });
      },
    });
  }

  /** Average speed over the last 5 seconds. */
  private speed(bytes: number): number {
    const now = performance.now();
    this.samples.push({ at: now, bytes });
    while (this.samples.length > 2 && now - this.samples[0].at > 5000) {
      this.samples.shift();
    }
    const first = this.samples[0];
    const elapsed = (now - first.at) / 1000;
    return elapsed > 0.5
      ? Math.max(0, (bytes - first.bytes) / elapsed)
      : this.state().bytesPerSecond;
  }

  private patch(value: Partial<UploadViewState>): void {
    this.state.update((s) => ({ ...s, ...value }));
  }
}

function isResumable(error: unknown): boolean {
  if (error instanceof MissingETagError) {
    return false;
  }
  const problem = apiProblem(error);
  if (problem?.code && TERMINAL_CODES.has(problem.code)) {
    return false;
  }
  return !(
    error instanceof HttpErrorResponse &&
    (error.status === 404 || error.status === 410 || error.status === 400)
  );
}

function describe(error: unknown): string {
  if (error instanceof MissingETagError) {
    return 'Хранилище не вернуло ETag. Проверьте CORS бакета (ExposeHeaders: ETag).';
  }
  const problem = apiProblem(error);
  if (problem?.errors) {
    return Object.values(problem.errors).flat().join(' ');
  }
  if (problem?.title) {
    return problem.title;
  }
  if (error instanceof HttpErrorResponse) {
    if (error.status === 0) {
      return 'Нет соединения с сервером или хранилищем.';
    }
    if (error.status === 429) {
      return 'Слишком много запросов. Повторите позже.';
    }
    return `Ошибка загрузки (HTTP ${error.status}).`;
  }
  return 'Не удалось загрузить файл.';
}

function formatLimit(bytes: number): string {
  return bytes >= 1024 ** 3
    ? `${(bytes / 1024 ** 3).toFixed(0)} ГиБ`
    : `${(bytes / 1024 ** 2).toFixed(0)} МиБ`;
}
