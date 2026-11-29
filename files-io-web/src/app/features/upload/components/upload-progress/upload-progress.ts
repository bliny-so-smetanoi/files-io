import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { formatBytes, formatSpeed } from '../../../../shared/format';
import { UploadViewState } from '../../store/upload.store';

@Component({
  selector: 'app-upload-progress',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="card">
      <div class="row">
        <strong class="truncate" [title]="state().fileName">{{ state().fileName }}</strong>
        <span class="muted">{{ size() }}</span>
      </div>

      <div
        class="progress"
        role="progressbar"
        aria-label="Прогресс загрузки"
        [attr.aria-valuenow]="progress()"
        aria-valuemin="0"
        aria-valuemax="100"
      >
        <div class="progress__bar" [style.width.%]="progress()"></div>
      </div>

      <div class="row muted" data-testid="progress-text">
        @switch (state().status) {
          @case ('initiating') {
            <span>Подготовка…</span>
          }
          @case ('uploading') {
            <span>{{ progress() }}% · {{ uploaded() }} из {{ size() }}</span>
            <span>{{ speed() }}</span>
          }
          @case ('completing') {
            <span>Проверка файла на сервере…</span>
          }
          @case ('cancelled') {
            <span>Загрузка отменена</span>
          }
          @case ('error') {
            <span>{{ uploaded() }} из {{ size() }}</span>
          }
        }
      </div>

      @if (state().error) {
        <p class="error" role="alert">{{ state().error }}</p>
      }

      <div class="actions">
        @if (canCancel()) {
          <button type="button" class="button button--secondary" (click)="cancel.emit()">
            Отменить
          </button>
        }
        @if (canRetry()) {
          <button type="button" class="button" (click)="retry.emit()">Повторить</button>
        }
        @if (state().status === 'error' || state().status === 'cancelled') {
          <button type="button" class="button button--secondary" (click)="reset.emit()">
            Выбрать другой файл
          </button>
        }
      </div>
    </div>
  `,
})
export class UploadProgress {
  readonly state = input.required<UploadViewState>();
  readonly progress = input.required<number>();
  readonly canCancel = input(false);
  readonly canRetry = input(false);
  readonly cancel = output();
  readonly retry = output();
  readonly reset = output();

  protected readonly size = computed(() => formatBytes(this.state().size));
  protected readonly uploaded = computed(() => formatBytes(this.state().uploadedBytes));
  protected readonly speed = computed(() => formatSpeed(this.state().bytesPerSecond));
}
