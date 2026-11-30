import { ChangeDetectionStrategy, Component } from '@angular/core';

type NodeKind = 'user' | 'cdn' | 'ec2' | 's3' | 'db';

interface DiagramNode {
  kind: NodeKind;
  label: string;
  caption: string;
  x: number;
  y: number;
}

interface DiagramLayout {
  id: 'wide' | 'tall';
  viewBox: string;
  logo: { x: number; y: number };
  nodes: DiagramNode[];
  edges: { d: string; dashed?: boolean }[];
}

const LABELS: Record<NodeKind, [string, string]> = {
  user: ['User', '(Browser)'],
  cdn: ['CloudFront', '(CDN)'],
  ec2: ['EC2', '(API)'],
  s3: ['S3', '(File storage)'],
  db: ['SQLite', '(EBS volume)'],
};

function node(kind: NodeKind, x: number, y: number): DiagramNode {
  const [label, caption] = LABELS[kind];
  return { kind, label, caption, x, y };
}

/**
 * The deployed topology: the browser loads the app and downloads files through CloudFront, calls
 * the API on EC2 for control requests and uploads bytes straight to S3 with presigned URLs.
 */
const LAYOUTS: DiagramLayout[] = [
  {
    id: 'wide',
    viewBox: '0 0 420 240',
    logo: { x: 18, y: 30 },
    nodes: [
      node('user', 45, 120),
      node('cdn', 170, 62),
      node('ec2', 170, 178),
      node('s3', 322, 62),
      node('db', 322, 178),
    ],
    edges: [
      { d: 'M68 120H104V62H142' },
      { d: 'M104 120V178H142' },
      { d: 'M194 62H294' },
      { d: 'M194 178H294' },
      { d: 'M192 162L298 84', dashed: true },
    ],
  },
  {
    id: 'tall',
    viewBox: '0 0 300 330',
    logo: { x: 14, y: 28 },
    nodes: [
      node('user', 150, 40),
      node('cdn', 75, 150),
      node('ec2', 225, 150),
      node('s3', 75, 270),
      node('db', 225, 270),
    ],
    edges: [
      { d: 'M150 96V106H75V122' },
      { d: 'M150 106H225V122' },
      { d: 'M75 204V242' },
      { d: 'M225 204V242' },
      { d: 'M205 170L100 248', dashed: true },
    ],
  },
];

@Component({
  selector: 'app-architecture-diagram',
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './architecture-diagram.html',
  styleUrl: './architecture-diagram.scss',
})
export class ArchitectureDiagram {
  protected readonly layouts = LAYOUTS;
}
