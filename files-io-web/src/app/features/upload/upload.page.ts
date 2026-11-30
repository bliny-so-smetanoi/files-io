import { ChangeDetectionStrategy, Component, HostListener, inject } from '@angular/core';
import { APP_CONFIG } from '../../core/config/app-config';
import { formatLimit } from '../../shared/format';
import { Icon } from '../../shared/icon/icon';
import { FileDropzone } from './components/file-dropzone/file-dropzone';
import { HeroIllustration } from './components/hero-illustration/hero-illustration';
import { UploadProgress } from './components/upload-progress/upload-progress';
import { UploadResult } from './components/upload-result/upload-result';
import { UploadStore } from './store/upload.store';

/** Home page: hero with the upload call to action and the active upload's progress or result. */
@Component({
  selector: 'app-upload-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FileDropzone, HeroIllustration, Icon, UploadProgress, UploadResult],
  templateUrl: './upload.page.html',
  styleUrl: './upload.page.scss',
})
export class UploadPage {
  protected readonly store = inject(UploadStore);
  protected readonly maxSize = formatLimit(inject(APP_CONFIG).maxFileSizeBytes);

  /** A reload loses the in-memory upload token, so warn before leaving mid-upload. */
  @HostListener('window:beforeunload', ['$event'])
  protected onBeforeUnload(event: BeforeUnloadEvent): void {
    if (this.store.isActive()) {
      event.preventDefault();
    }
  }
}
