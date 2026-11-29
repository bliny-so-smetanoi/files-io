import { ChangeDetectionStrategy, Component, HostListener, inject } from '@angular/core';
import { FileDropzone } from './components/file-dropzone/file-dropzone';
import { UploadProgress } from './components/upload-progress/upload-progress';
import { UploadResult } from './components/upload-result/upload-result';
import { UploadStore } from './store/upload.store';

@Component({
  selector: 'app-upload-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FileDropzone, UploadProgress, UploadResult],
  template: `
    <section class="page">
      <h1>Поделиться файлом</h1>
      <p class="muted">
        Файл передаётся напрямую в хранилище и доступен по ссылке 24 часа. Файлы не проверяются
        антивирусом — открывайте полученные файлы с осторожностью.
      </p>

      @let view = store.view();
      @switch (view.status) {
        @case ('idle') {
          <app-file-dropzone (fileSelected)="store.start($event)" />
        }
        @case ('completed') {
          <app-upload-result [result]="view.result!" (another)="store.reset()" />
        }
        @default {
          <app-upload-progress
            [state]="view"
            [progress]="store.progress()"
            [canCancel]="store.canCancel()"
            [canRetry]="store.canRetry()"
            (cancel)="store.cancel()"
            (retry)="store.retry()"
            (reset)="store.reset()"
          />
        }
      }

      @if (store.isActive()) {
        <p class="muted small">
          Не закрывайте и не обновляйте страницу до завершения — загрузку придётся начать заново.
        </p>
      }
    </section>
  `,
})
export class UploadPage {
  protected readonly store = inject(UploadStore);

  /** A reload loses the in-memory upload token, so warn before leaving mid-upload. */
  @HostListener('window:beforeunload', ['$event'])
  protected onBeforeUnload(event: BeforeUnloadEvent): void {
    if (this.store.isActive()) {
      event.preventDefault();
    }
  }
}
