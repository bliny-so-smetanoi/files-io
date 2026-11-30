import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { formatBytes, formatSpeed } from '../../../../shared/format';
import { Icon } from '../../../../shared/icon/icon';
import { UploadViewState } from '../../store/upload.store';

@Component({
  selector: 'app-upload-progress',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon],
  templateUrl: './upload-progress.html',
  styleUrl: './upload-progress.scss',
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
