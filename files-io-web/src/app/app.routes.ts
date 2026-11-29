import { Routes } from '@angular/router';

export const routes: Routes = [
  {
    path: '',
    pathMatch: 'full',
    title: 'Files.io — поделиться файлом',
    loadComponent: () => import('./features/upload/upload.page').then((m) => m.UploadPage),
  },
  {
    path: 'f/:token',
    title: 'Files.io — скачать файл',
    loadComponent: () => import('./features/download/download.page').then((m) => m.DownloadPage),
  },
  { path: '**', redirectTo: '' },
];
