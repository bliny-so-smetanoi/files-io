import { ChangeDetectionStrategy, Component } from '@angular/core';
import { Icon } from '../../shared/icon/icon';
import { ArchitectureDiagram } from './architecture-diagram';

export const SOURCE_REPOSITORY = 'github.com/bliny-so-smetanoi/files-io';

@Component({
  selector: 'app-about-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [ArchitectureDiagram, Icon],
  templateUrl: './about.page.html',
  styleUrl: './about.page.scss',
})
export class AboutPage {
  protected readonly repository = SOURCE_REPOSITORY;
  protected readonly stack = [
    { area: 'Backend', value: 'ASP.NET Core (C#, .NET 10)' },
    { area: 'Frontend', value: 'Angular (TypeScript)' },
    { area: 'Infrastructure', value: 'AWS (S3, CloudFront, EC2)' },
    { area: 'IaC', value: 'Terraform' },
    { area: 'CI/CD', value: 'GitHub Actions' },
  ];
}
