import { Routes } from '@angular/router';

export const routes: Routes = [
  {
    path: '',
    pathMatch: 'full',
    title: 'FilesIO — Share temporary files',
    loadComponent: () => import('./features/upload/upload.page').then((m) => m.UploadPage),
  },
  {
    path: 'about',
    title: 'About — FilesIO',
    loadComponent: () => import('./features/about/about.page').then((m) => m.AboutPage),
  },
  {
    path: 'f/:token',
    title: 'Download file — FilesIO',
    loadComponent: () => import('./features/download/download.page').then((m) => m.DownloadPage),
  },
  { path: '**', redirectTo: '' },
];
