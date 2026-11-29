import { provideHttpClient, withXhr } from '@angular/common/http';
import {
  HttpTestingController,
  provideHttpClientTesting,
  TestRequest,
} from '@angular/common/http/testing';
import { EnvironmentProviders, Provider } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { InitiateUploadResponse } from '../core/api/api.models';
import { APP_CONFIG } from '../core/config/app-config';
import {
  DEFAULT_MULTIPART_OPTIONS,
  MULTIPART_UPLOAD_OPTIONS,
  MultipartUploadOptions,
} from '../features/upload/services/multipart-upload.service';

export const API = 'http://api.test';
export const FUTURE = new Date(Date.now() + 15 * 60_000).toISOString();

export function uploadTestingProviders(
  options: Partial<MultipartUploadOptions> = {},
): (Provider | EnvironmentProviders)[] {
  return [
    provideHttpClient(withXhr()),
    provideHttpClientTesting(),
    { provide: APP_CONFIG, useValue: { apiBaseUrl: API, maxFileSizeBytes: 1000 } },
    {
      provide: MULTIPART_UPLOAD_OPTIONS,
      useValue: { ...DEFAULT_MULTIPART_OPTIONS, baseDelayMs: 0, ...options },
    },
  ];
}

export function configureUploadTesting(
  options: Partial<MultipartUploadOptions> = {},
): HttpTestingController {
  TestBed.configureTestingModule({ providers: uploadTestingProviders(options) });
  return TestBed.inject(HttpTestingController);
}

export function session(partCount: number, partSize: number): InitiateUploadResponse {
  return {
    uploadId: 'u1',
    uploadToken: 'secret-upload-token',
    partSize,
    partCount,
    expiresAt: FUTURE,
  };
}

export function fileOf(size: number, name = 'report.pdf', type = 'application/pdf'): File {
  return new File([new Uint8Array(size)], name, { type });
}

/** Answers the pending part-URL request with URLs for exactly the requested part numbers. */
export function flushPartUrls(http: HttpTestingController, expiresAt = FUTURE): number[] {
  const req = http.expectOne((r) => r.url === `${API}/api/uploads/u1/parts`);
  const numbers = (req.request.body as { partNumbers: number[] }).partNumbers;
  req.flush(numbers.map((n) => ({ partNumber: n, url: `https://s3.test/part/${n}`, expiresAt })));
  return numbers;
}

export function storagePuts(http: HttpTestingController): TestRequest[] {
  return http.match((r) => r.url.startsWith('https://s3.test/'));
}

export function partNumberOf(req: TestRequest): number {
  return Number(req.request.url.split('/').pop());
}

export function flushPut(req: TestRequest): void {
  req.flush('', { headers: { ETag: `"etag-${partNumberOf(req)}"` } });
}

export const tick = () => new Promise<void>((resolve) => setTimeout(resolve, 0));
