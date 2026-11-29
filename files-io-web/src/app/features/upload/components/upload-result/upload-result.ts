import { ChangeDetectionStrategy, Component, computed, input, output, signal } from '@angular/core';
import { CompleteUploadResponse } from '../../../../core/api/api.models';
import { formatDateTime } from '../../../../shared/format';

@Component({
  selector: 'app-upload-result',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="card">
      <h2>Файл загружен</h2>
      <p class="muted">Любой, у кого есть ссылка, сможет скачать файл до {{ expires() }}.</p>
      <div class="share">
        <input
          class="share__input"
          readonly
          [value]="result().shareUrl"
          aria-label="Ссылка для скачивания"
        />
        <button type="button" class="button" (click)="copy()">
          {{ copied() ? 'Скопировано' : 'Копировать' }}
        </button>
      </div>
      <div class="actions">
        <button type="button" class="button button--secondary" (click)="another.emit()">
          Загрузить ещё
        </button>
      </div>
    </div>
  `,
})
export class UploadResult {
  readonly result = input.required<CompleteUploadResponse>();
  readonly another = output();
  protected readonly copied = signal(false);
  protected readonly expires = computed(() => formatDateTime(this.result().expiresAt));

  protected async copy(): Promise<void> {
    try {
      await navigator.clipboard.writeText(this.result().shareUrl);
      this.copied.set(true);
      setTimeout(() => this.copied.set(false), 2000);
    } catch {
      // Clipboard may be unavailable (non-secure context); the link stays selectable.
    }
  }
}
