/** Contracts of the FilesIo API (`FilesIoBackend/FilesIo/Endpoints`). */

export interface InitiateUploadRequest {
  fileName: string;
  size: number;
  contentType: string;
}

export interface InitiateUploadResponse {
  uploadId: string;
  /** Secret capability for mutating this upload. Kept in memory only. */
  uploadToken: string;
  partSize: number;
  partCount: number;
  expiresAt: string;
}

export interface PartUrl {
  partNumber: number;
  /** Presigned S3 URL: a bearer secret, never log it. */
  url: string;
  expiresAt: string;
}

export interface CompletedPart {
  partNumber: number;
  eTag: string;
}

export interface CompleteUploadResponse {
  shareToken: string;
  shareUrl: string;
  expiresAt: string;
}

export interface FileMetadata {
  fileName: string;
  size: number;
  contentType: string;
  expiresAt: string;
}

export interface DownloadUrl {
  url: string;
  expiresAt: string;
}

/** RFC 9457 problem details as returned by the API. */
export interface ApiProblem {
  status?: number;
  title?: string;
  code?: string;
  errors?: Record<string, string[]>;
}
