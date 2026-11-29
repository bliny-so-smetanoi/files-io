# Files.io — инструкция по реализации загрузки файлов

## 1. Цель и стек

Реализовать демонстрационный сервис обмена файлами на AWS. Не передавать содержимое файлов через backend: браузер загружает данные непосредственно в S3, а API управляет сессиями, метаданными и доступом.

- Frontend: Angular 22, TypeScript, standalone components, Signals, RxJS, HttpClient.
- Backend: ASP.NET Core 10, AWS SDK for .NET.
- AWS: eu-central-1 (Frankfurt), EC2 t4g.small (ARM64), Docker, Nginx, EBS, Route 53, Elastic IP, S3, CloudFront, CloudWatch.
- Infrastructure as Code: Terraform; CI/CD: GitLab CI/CD (предложенный вариант).
- Метаданные: In-Memory Storage для прототипа; рекомендуемый вариант MVP — SQLite + EF Core на EBS.

## 2. Архитектура

```mermaid
flowchart LR
    U[Browser / Angular 22] --> W[CloudFront frontend]
    W --> S1[S3 web bucket]
    U --> A[EC2 / Nginx / ASP.NET Core]
    A --> M[Metadata storage]
    A -->|Presigned URL / HEAD| S2[S3 storage bucket]
    U -->|Direct PUT / multipart| S2
    U -->|Signed download URL| C[CloudFront download]
    C --> S2
    A --> L[CloudWatch]
```

Использовать два приватных bucket: `files-io-web` и `files-io-storage` (фактические имена должны быть глобально уникальны). CloudFront получает доступ к S3 через OAC. Пример доменов: `files.io`, `api.files.io`, `cdn.files.io`; заменить на фактический домен проекта.

## 3. Параметры MVP

| Параметр | Предлагаемое значение |
|---|---|
| Максимальный размер файла | 5 GiB |
| Multipart threshold | 100 MiB |
| Размер части | 16 MiB |
| Параллельность | 4–6 частей |
| Повторные попытки | 3 |
| Upload URL TTL | 30 минут |
| Download URL TTL | до 15 минут |
| Хранение | 24 часа |

Все значения вынести в конфигурацию. Это предлагаемые настройки, не обязательные ограничения AWS.

## 4. Одиночная загрузка

1. Angular отправляет имя, размер и MIME type в `POST /api/files/init-upload`.
2. API валидирует запрос, создаёт идентификатор и запись Pending, генерирует уникальный S3 key и Presigned PUT URL.
3. Angular отправляет File непосредственно в S3, отображая прогресс.
4. После успешного PUT Angular вызывает `POST /api/files/{id}/complete-upload`.
5. API выполняет HEAD объекта, проверяет размер и состояние сессии, переводит запись в Uploaded.
6. API возвращает постоянную ссылку приложения `/f/{id}`.

```mermaid
sequenceDiagram
    participant B as Angular
    participant A as ASP.NET API
    participant S as S3
    B->>A: POST init-upload
    A-->>B: fileId, uploadUrl
    B->>S: PUT file
    S-->>B: Success
    B->>A: POST complete-upload
    A->>S: HEAD object
    S-->>A: Metadata
    A-->>B: downloadUrl
```

### API contracts

```csharp
public record InitUploadRequest(string FileName, long Size, string ContentType);
public record InitUploadResponse(Guid FileId, string UploadUrl);
public record CompleteUploadResponse(string DownloadUrl);
public enum FileStatus { Pending, Uploaded, Expired }
```

FileMetadata: Id, FileName, ObjectKey, Size, ContentType, CreatedAt, ExpiresAt, Status. Для multipart дополнительно хранить UploadId и размер части. Не хранить подписанные URL как постоянные ссылки.

### AWS SDK

```bash
dotnet add package AWSSDK.S3
dotnet add package AWSSDK.Extensions.NETCore.Setup
```

```csharp
builder.Services.AddDefaultAWSOptions(builder.Configuration.GetAWSOptions());
builder.Services.AddAWSService<IAmazonS3>();
```

```json
{"AWS":{"Region":"eu-central-1"},"S3":{"BucketName":"files-io-storage"}}
```

Использовать IAM instance role, не хранить AWS access keys в коде. Для контейнера проверить доступ AWS SDK к временным credentials EC2.

```csharp
var url = await s3.GetPreSignedURLAsync(new GetPreSignedUrlRequest
{
    BucketName = bucketName,
    Key = objectKey,
    Verb = HttpVerb.PUT,
    ContentType = contentType,
    Expires = DateTime.UtcNow.AddMinutes(30)
});

var metadata = await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest
{
    BucketName = bucketName,
    Key = objectKey
});
```

Проверять `metadata.ContentLength` относительно заявленного размера. Обрабатывать отсутствие объекта, ошибки AWS, истечение сессии и повторный complete. Не публиковать объект с неверным размером. Для прототипа допустим ConcurrentDictionary; для SQLite использовать scoped DbContext и постоянный Docker volume на EBS.

## 5. Angular 22

### Структура

```text
src/app/
  core/config/
  core/interceptors/
  features/upload/components/file-dropzone/
  features/upload/components/upload-progress/
  features/upload/components/upload-result/
  features/upload/services/upload.service.ts
  features/upload/services/multipart-upload.service.ts
  features/upload/models/
  features/upload/store/
  features/upload/upload.page.ts
  features/download/components/
  features/download/services/
  features/download/download.page.ts
  shared/
  app.config.ts
  app.routes.ts
```

### HttpClient

```typescript
import { ApplicationConfig } from '@angular/core';
import { provideHttpClient, withXhr } from '@angular/common/http';

export const appConfig: ApplicationConfig = {
  providers: [provideHttpClient(withXhr())]
};
```

Использовать XHR для событий UploadProgress. Для S3 создать отдельный HttpClient через HttpBackend, чтобы не отправлять JWT и заголовки API interceptors.

### UploadService — пример основной логики

```typescript
import { inject, Injectable, signal } from '@angular/core';
import { HttpClient, HttpBackend, HttpEventType } from '@angular/common/http';
import { defer, switchMap, tap, filter, catchError, throwError } from 'rxjs';

type UploadStatus = 'initializing' | 'uploading' | 'completing' | 'completed' | 'cancelled' | 'error';
interface UploadState {
  fileName: string;
  size: number;
  uploadedBytes: number;
  progress: number;
  status: UploadStatus;
  downloadUrl?: string;
  error?: string;
}
interface InitUploadResponse { fileId: string; uploadUrl: string; }
interface CompleteUploadResponse { downloadUrl: string; }

@Injectable({ providedIn: 'root' })
export class UploadService {
  private readonly http = inject(HttpClient);
  private readonly s3Http = new HttpClient(inject(HttpBackend));
  private readonly api = 'https://api.files.io/api/files'; // move to config
  private readonly current = signal<UploadState | null>(null);
  readonly state = this.current.asReadonly();

  upload(file: File) {
    return defer(() => {
      const contentType = file.type || 'application/octet-stream';
      this.current.set({ fileName: file.name, size: file.size,
        uploadedBytes: 0, progress: 0, status: 'initializing' });
      return this.http.post<InitUploadResponse>(`${this.api}/init-upload`, {
        fileName: file.name, size: file.size, contentType
      }).pipe(
        switchMap(session => {
          this.patch({ status: 'uploading' });
          return this.s3Http.put(session.uploadUrl, file, {
            headers: { 'Content-Type': contentType },
            observe: 'events', reportProgress: true, responseType: 'text'
          }).pipe(
            tap(event => {
              if (event.type === HttpEventType.UploadProgress) {
                this.patch({ uploadedBytes: event.loaded,
                  progress: Math.min(100, Math.round(event.loaded / file.size * 100)) });
              }
            }),
            filter(event => event.type === HttpEventType.Response),
            switchMap(() => {
              this.patch({ status: 'completing', progress: 100, uploadedBytes: file.size });
              return this.http.post<CompleteUploadResponse>(
                `${this.api}/${session.fileId}/complete-upload`, {});
            })
          );
        }),
        tap(result => this.patch({ status: 'completed', downloadUrl: result.downloadUrl })),
        catchError(error => {
          this.patch({ status: 'error', error: 'File upload failed' });
          return throwError(() => error);
        })
      );
    });
  }

  markCancelled() { this.patch({ status: 'cancelled' }); }
  private patch(value: Partial<UploadState>) {
    this.current.update(state => state ? { ...state, ...value } : state);
  }
}
```

Компонент подписывается на upload(file), использует takeUntilDestroyed и хранит Subscription для отмены. При отмене отписаться, обновить статус и вызвать backend abort, если сессия уже создана. Для одной активной загрузки достаточно Signals; для очереди выделить UploadStore или NgRx SignalStore. Если загрузка должна продолжаться при навигации, владение подпиской перенести из компонента в сервис/store.

UI: drag-and-drop, выбор файла, имя, размер, progress bar, cancel, retry, статус проверки, ссылка и copy button. Использовать @if/@switch. 100% передачи не означает завершение проверки backend.

## 6. Multipart Upload

| Endpoint | Назначение |
|---|---|
| POST /api/uploads/init | Создать сессию и S3 multipart upload |
| POST /api/uploads/{id}/parts | Выдать URL для указанных частей |
| POST /api/uploads/{id}/complete | Завершить multipart |
| DELETE /api/uploads/{id} | Abort |
| GET /api/uploads/{id} | Получить состояние |

Backend использует InitiateMultipartUploadAsync, GetPreSignedURLAsync (с UploadId и PartNumber), ListPartsAsync, CompleteMultipartUploadAsync, AbortMultipartUploadAsync. Проверять принадлежность сессии и допустимые номера частей. При завершении передать упорядоченные PartNumber и ETag, проверить фактический размер итогового объекта.

Angular делит File через Blob.slice, отправляет части с mergeMap с ограничением concurrency, повторяет только неудачные части с retry/backoff, сохраняет ETag из ответа. Не загружать весь файл в ArrayBuffer. Общий прогресс — сумма байтов завершённых и активных частей; при retry сбрасывать прогресс соответствующей части, не считать байты дважды.

```typescript
const chunkSize = 16 * 1024 * 1024;
const totalParts = Math.ceil(file.size / chunkSize);
const parts = Array.from({ length: totalParts }, (_, i) => ({
  partNumber: i + 1,
  blob: file.slice(i * chunkSize, Math.min((i + 1) * chunkSize, file.size))
}));
```

Для возобновления после перезагрузки страницы сохранить session ID в IndexedDB, запросить список частей и предложить повторно выбрать исходный файл. Проверить соответствие файла сессии. Не считать IndexedDB источником истины для загруженных частей.

## 7. Скачивание

Пользователь открывает `/f/{id}` в Angular. API возвращает доступные метаданные; по запросу скачивания проверяет Uploaded и ExpiresAt, затем генерирует CloudFront Signed URL. Срок ссылки не должен выходить за срок доступности файла. CloudFront скачивает объект из приватного S3 через OAC. Настроить Trusted Key Group, хранить приватный ключ безопасно, отдавать файлы как attachment с безопасным именем. Не передавать содержимое через EC2.

## 8. Terraform и AWS

Настроить приватные S3 bucket, Block Public Access, OAC и bucket policies, CloudFront distributions/behaviors, Route 53, HTTPS, EC2 ARM64 с instance profile, EBS, security groups, CloudWatch и AWS Budget Alerts. Frontend собирать в статические файлы, разместить в web bucket; обеспечить SPA routing для `/f/{id}`. Backend image должен поддерживать linux/arm64. Не добавлять дорогие managed-сервисы без необходимости.

### CORS storage bucket

```json
[
  {
    "AllowedHeaders": ["*"],
    "AllowedMethods": ["PUT"],
    "AllowedOrigins": ["https://files.io"],
    "ExposeHeaders": ["ETag"],
    "MaxAgeSeconds": 3600
  }
]
```

Настроить отдельно CORS API для frontend. Не использовать CORS как механизм авторизации.

### S3 Lifecycle

```json
{"Rules":[{"ID":"DeleteExpiredFiles","Status":"Enabled","Filter":{"Prefix":"uploads/"},"Expiration":{"Days":1},"AbortIncompleteMultipartUpload":{"DaysAfterInitiation":1}}]}
```

Lifecycle работает асинхронно и не гарантирует удаление ровно через 24 часа. API обязан проверять ExpiresAt. Предусмотреть очистку просроченных метаданных.

## 9. Безопасность и ограничения

- Rate limiting, лимиты активных сессий и объёма загрузок; AWS Budget Alerts не являются жёстким лимитом расходов.
- Presigned PUT не гарантирует заявленный размер. Для строгого ограничения одиночной загрузки рассмотреть Presigned POST с content-length-range.
- Presigned URL может использоваться повторно до истечения срока. Дополнительное требование безопасности: исключить перезапись уже опубликованного объекта, например через отдельный staging key и публикацию проверенной версии; выбрать и протестировать механизм до публичного запуска.
- Использовать непредсказуемые ключи, отдельный секрет управления загрузкой для анонимных пользователей, не путать его с публичной ссылкой скачивания.
- Проверять файлы на вредоносное содержимое перед публичной выдачей; конкретный механизм в чате не выбран.
- Не логировать подписанные URL, credentials или секреты сессий.

## 10. Порядок реализации и критерии готовности

- [ ] Создать backend API и абстракцию хранения метаданных.
- [ ] Реализовать init/complete, прямой PUT и Angular UI с прогрессом.
- [ ] Реализовать страницу скачивания и CloudFront Signed URL.
- [ ] Настроить S3, IAM, CORS, lifecycle и Terraform deployment.
- [ ] Проверить загрузку больших файлов без передачи тела через EC2.
- [ ] Реализовать multipart, ограниченную параллельность, retry и abort.
- [ ] Реализовать восстановление сессии и очередь загрузок при необходимости.
- [ ] Проверить неверный размер, истёкшую сессию, повторный complete, отмену, сбой сети, перезапуск backend, приватность bucket и срок доступа.
- [ ] Добавить README с запуском, конфигурацией, архитектурой и тестами.

## 11. Указания для Claude Code

Реализовывать по этапам, сначала изучить существующий репозиторий и не переписывать рабочие компоненты без причины. Использовать Angular 22, а не React. Не вводить новые AWS сервисы или зависимости без обоснования. Не хранить секреты в репозитории. После каждого этапа запускать build и тесты, проверять контракты frontend/backend. Если обнаружены несовместимости SDK или Angular API, исправлять по фактическим версиям пакетов и документировать изменения. Не считать инфраструктуру развёрнутой до реальной проверки.

## 12. Примечания к источнику

Инструкция объединяет обсуждение загрузки файлов и последующее уточнение Angular 22 из текущего чата. SQLite, сроки, лимиты, отдельный CDN и GitLab CI/CD — рекомендации, а не окончательно утверждённые требования. Добавлены уточнения по безопасности повторного PUT, владению подпиской и проверкам сессий. Исходная диаграмма повторно не анализировалась: архитектура изложена по обсуждению в чате. Примеры кода не компилировались и не проверялись в AWS; точные API пакетов необходимо подтвердить при реализации. Это инструкция по загрузке, а не полный Terraform-проект.
