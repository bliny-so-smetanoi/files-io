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

/** Location API behind an injectable seam so tests can observe navigation. */
export class BrowserNavigator {
  assign(url: string): void {
    window.location.assign(url);
  }
}

@Component({
  selector: 'app-download-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  providers: [BrowserNavigator],
  template: `
    <section class="page">
      @if (loading()) {
        <p class="muted">Загрузка…</p>
      } @else if (file(); as f) {
        <div class="card">
          <h1 class="truncate" [title]="f.fileName">{{ f.fileName }}</h1>
          <p class="muted">{{ size() }} · доступен до {{ expires() }}</p>
          <p class="warning">Файл загружен анонимным пользователем и не проверялся антивирусом.</p>
          <div class="actions">
            <button type="button" class="button" [disabled]="downloading()" (click)="download()">
              {{ downloading() ? 'Подготовка…' : 'Скачать' }}
            </button>
          </div>
          @if (error()) {
            <p class="error" role="alert">{{ error() }}</p>
          }
        </div>
      } @else {
        <div class="card">
          <h1>Файл недоступен</h1>
          <p class="error" role="alert">{{ error() }}</p>
          <a routerLink="/">Загрузить свой файл</a>
        </div>
      }
    </section>
  `,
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
        return 'Ссылка неверна или файл удалён.';
      case 410:
        return 'Срок хранения файла истёк.';
      case 429:
        return 'Слишком много запросов. Повторите позже.';
      case 0:
        return 'Нет соединения с сервером.';
    }
  }
  return 'Не удалось получить файл. Повторите позже.';
}
