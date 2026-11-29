import { ChangeDetectionStrategy, Component, input, output, signal } from '@angular/core';

/** File picker with drag-and-drop. Emits exactly one file. */
@Component({
  selector: 'app-file-dropzone',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <label
      class="dropzone"
      [class.dropzone--over]="dragOver()"
      [class.dropzone--disabled]="disabled()"
      (dragover)="onDragOver($event)"
      (dragleave)="dragOver.set(false)"
      (drop)="onDrop($event)"
    >
      <input
        type="file"
        class="visually-hidden"
        data-testid="file-input"
        [disabled]="disabled()"
        (change)="onPick($event)"
      />
      <span class="dropzone__title">Перетащите файл сюда</span>
      <span class="dropzone__hint">или нажмите, чтобы выбрать</span>
    </label>
  `,
})
export class FileDropzone {
  readonly disabled = input(false);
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
