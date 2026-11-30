import { ChangeDetectionStrategy, Component } from '@angular/core';

/** Decorative hero artwork: a glowing upload cloud above image, video and document cards. */
@Component({
  selector: 'app-hero-illustration',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { style: 'display: contents' },
  templateUrl: './hero-illustration.html',
  styleUrl: './hero-illustration.scss',
})
export class HeroIllustration {}
