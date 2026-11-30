import { ChangeDetectionStrategy, Component, computed, input, output, signal } from '@angular/core';
import { CompleteUploadResponse } from '../../../../core/api/api.models';
import { formatDateTime } from '../../../../shared/format';
import { Icon } from '../../../../shared/icon/icon';

@Component({
  selector: 'app-upload-result',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon],
  templateUrl: './upload-result.html',
  styleUrl: './upload-result.scss',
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
