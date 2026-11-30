import { ChangeDetectionStrategy, Component, input } from '@angular/core';

export type IconName =
  | 'upload'
  | 'download'
  | 'bolt'
  | 'shield'
  | 'clock'
  | 'check'
  | 'menu'
  | 'close'
  | 'github'
  | 'external'
  | 'file'
  | 'copy';

/** Small decorative stroke icon set on a 24×24 grid. */
@Component({
  selector: 'app-icon',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { style: 'display: contents' },
  templateUrl: './icon.html',
})
export class Icon {
  readonly name = input.required<IconName>();
}
