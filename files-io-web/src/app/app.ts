import { ChangeDetectionStrategy, Component, signal } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { Icon } from './shared/icon/icon';
import { LogoMark } from './shared/logo-mark';

@Component({
  selector: 'app-root',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterOutlet, RouterLink, RouterLinkActive, Icon, LogoMark],
  templateUrl: './app.html',
  styleUrl: './app.scss',
})
export class App {
  /** Mobile navigation menu. */
  protected readonly menuOpen = signal(false);
}
