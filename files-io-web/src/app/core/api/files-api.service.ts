import { HttpClient, HttpErrorResponse, HttpHeaders } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { Observable } from 'rxjs';
import { APP_CONFIG } from '../config/app-config';
import {
  ApiProblem,
  CompletedPart,
  CompleteUploadResponse,
  DownloadUrl,
  FileMetadata,
  InitiateUploadRequest,
  InitiateUploadResponse,
  PartUrl,
} from './api.models';

/** Typed client for the FilesIo control API. File bytes never go through here. */
@Injectable({ providedIn: 'root' })
export class FilesApiService {
  private readonly http = inject(HttpClient);
  private readonly base = inject(APP_CONFIG).apiBaseUrl;

  initiate(request: InitiateUploadRequest): Observable<InitiateUploadResponse> {
    return this.http.post<InitiateUploadResponse>(`${this.base}/api/uploads`, request);
  }

  partUrls(uploadId: string, uploadToken: string, partNumbers: number[]): Observable<PartUrl[]> {
    return this.http.post<PartUrl[]>(
      `${this.base}/api/uploads/${encodeURIComponent(uploadId)}/parts`,
      { partNumbers },
      { headers: bearer(uploadToken) },
    );
  }

  complete(
    uploadId: string,
    uploadToken: string,
    parts: CompletedPart[],
  ): Observable<CompleteUploadResponse> {
    return this.http.post<CompleteUploadResponse>(
      `${this.base}/api/uploads/${encodeURIComponent(uploadId)}/complete`,
      parts,
      { headers: bearer(uploadToken) },
    );
  }

  abort(uploadId: string, uploadToken: string): Observable<void> {
    return this.http.delete<void>(`${this.base}/api/uploads/${encodeURIComponent(uploadId)}`, {
      headers: bearer(uploadToken),
    });
  }

  metadata(shareToken: string): Observable<FileMetadata> {
    return this.http.get<FileMetadata>(`${this.base}/api/files/${encodeURIComponent(shareToken)}`);
  }

  downloadUrl(shareToken: string): Observable<DownloadUrl> {
    return this.http.post<DownloadUrl>(
      `${this.base}/api/files/${encodeURIComponent(shareToken)}/download`,
      null,
    );
  }
}

function bearer(token: string): HttpHeaders {
  return new HttpHeaders({ Authorization: `Bearer ${token}` });
}

/** Extracts the API problem body, if any. */
export function apiProblem(error: unknown): ApiProblem | null {
  if (error instanceof HttpErrorResponse && error.error && typeof error.error === 'object') {
    return error.error as ApiProblem;
  }
  return null;
}
