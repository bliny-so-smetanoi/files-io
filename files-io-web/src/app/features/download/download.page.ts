import { HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  input,
  OnInit,
  signal,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { FileMetadata } from '../../core/api/api.models';
import { FilesApiService } from '../../core/api/files-api.service';
import { formatBytes, formatDateTime } from '../../shared/format';
import { Icon } from '../../shared/icon/icon';

/** Location API behind an injectable seam so tests can observe navigation. */
export class BrowserNavigator {
  assign(url: string): void {
    window.location.assign(url);
  }
}

@Component({
  selector: 'app-download-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, Icon],
  providers: [BrowserNavigator],
  templateUrl: './download.page.html',
  styleUrl: './download.page.scss',
})
export class DownloadPage implements OnInit {
  /** Bound from the `/f/:token` route parameter. */
  readonly token = input.required<string>();

  private readonly api = inject(FilesApiService);
  private readonly navigator = inject(BrowserNavigator);
  protected readonly loading = signal(true);
  protected readonly downloading = signal(false);
  protected readonly file = signal<FileMetadata | null>(null);
  protected readonly error = signal<string | null>(null);
  protected readonly size = computed(() => formatBytes(this.file()?.size ?? 0));
  protected readonly expires = computed(() =>
    this.file() ? formatDateTime(this.file()!.expiresAt) : '',
  );

  ngOnInit(): void {
    this.api.metadata(this.token()).subscribe({
      next: (metadata) => {
        this.file.set(metadata);
        this.loading.set(false);
      },
      error: (error: unknown) => {
        this.error.set(describe(error));
        this.loading.set(false);
      },
    });
  }

  protected download(): void {
    this.downloading.set(true);
    this.error.set(null);
    this.api.downloadUrl(this.token()).subscribe({
      // Browser navigation streams the file; nothing is buffered in JS. The URL is never logged.
      next: (result) => {
        this.downloading.set(false);
        this.navigator.assign(result.url);
      },
      error: (error: unknown) => {
        this.downloading.set(false);
        this.error.set(describe(error));
        if (error instanceof HttpErrorResponse && (error.status === 404 || error.status === 410)) {
          this.file.set(null);
        }
      },
    });
  }
}

function describe(error: unknown): string {
  if (error instanceof HttpErrorResponse) {
    switch (error.status) {
      case 404:
        return 'The link is invalid or the file has been deleted.';
      case 410:
        return 'This file has expired.';
      case 429:
        return 'Too many requests. Please try again later.';
      case 0:
        return 'Cannot reach the server.';
    }
  }
  return 'Could not get the file. Please try again later.';
}
