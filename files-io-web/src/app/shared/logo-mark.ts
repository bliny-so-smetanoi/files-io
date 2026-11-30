import { ChangeDetectionStrategy, Component } from '@angular/core';

/** FilesIO brand mark: a cloud with an upload arrow. */
@Component({
  selector: 'app-logo-mark',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { style: 'display: contents' },
  templateUrl: './logo-mark.html',
  styleUrl: './logo-mark.scss',
})
export class LogoMark {}
