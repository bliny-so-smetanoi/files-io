import { ChangeDetectionStrategy, Component, input, output, signal } from '@angular/core';
import { Icon } from '../../../../shared/icon/icon';

/** "Upload files" call to action that also accepts drag-and-drop. Emits exactly one file. */
@Component({
  selector: 'app-file-dropzone',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon],
  templateUrl: './file-dropzone.html',
  styleUrl: './file-dropzone.scss',
})
export class FileDropzone {
  readonly disabled = input(false);
  /** Human-readable size limit shown in the hint, e.g. `40 MiB`. */
  readonly maxSize = input<string | null>(null);
  readonly fileSelected = output<File>();
  protected readonly dragOver = signal(false);

  protected onDragOver(event: DragEvent): void {
    event.preventDefault();
    if (!this.disabled()) {
      this.dragOver.set(true);
    }
  }

  protected onDrop(event: DragEvent): void {
    event.preventDefault();
    this.dragOver.set(false);
    const file = event.dataTransfer?.files?.item(0);
    if (file && !this.disabled()) {
      this.fileSelected.emit(file);
    }
  }

  protected onPick(event: Event): void {
    const input = event.target as HTMLInputElement;
    const file = input.files?.item(0);
    if (file) {
      this.fileSelected.emit(file);
    }
    input.value = ''; // allow choosing the same file again
  }
}
