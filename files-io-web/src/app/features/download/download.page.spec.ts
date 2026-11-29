import { HttpTestingController } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { API, uploadTestingProviders } from '../../testing/test-helpers';
import { BrowserNavigator, DownloadPage } from './download.page';

describe('DownloadPage', () => {
  let http: HttpTestingController;
  const navigator = { assign: vi.fn<(url: string) => void>() };

  async function render(token = 'share-token') {
    TestBed.configureTestingModule({ providers: [...uploadTestingProviders(), provideRouter([])] });
    TestBed.overrideComponent(DownloadPage, {
      set: { providers: [{ provide: BrowserNavigator, useValue: navigator }] },
    });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(DownloadPage);
    fixture.componentRef.setInput('token', token);
    fixture.detectChanges();
    return fixture;
  }

  afterEach(() => {
    http.verify();
    navigator.assign.mockReset();
  });

  it('shows metadata and navigates to the signed URL on download', async () => {
    const fixture = await render();
    http.expectOne(`${API}/api/files/share-token`).flush({
      fileName: 'report.pdf',
      size: 2048,
      contentType: 'application/pdf',
      expiresAt: '2026-01-02T12:00:00Z',
    });
    await fixture.whenStable();
    const element = fixture.nativeElement as HTMLElement;
    expect(element.querySelector('h1')?.textContent).toContain('report.pdf');
    expect(element.textContent).toContain('2.0 КиБ');
    expect(element.textContent).toContain('антивирусом');

    element.querySelector('button')!.click();
    const download = http.expectOne(`${API}/api/files/share-token/download`);
    expect(download.request.method).toBe('POST');
    download.flush({ url: 'https://files.test/files/abc?Signature=x', expiresAt: 'x' });

    expect(navigator.assign).toHaveBeenCalledWith('https://files.test/files/abc?Signature=x');
  });

  it('explains expired files', async () => {
    const fixture = await render();
    http
      .expectOne(`${API}/api/files/share-token`)
      .flush({ code: 'file_expired' }, { status: 410, statusText: 'Gone' });
    await fixture.whenStable();

    expect((fixture.nativeElement as HTMLElement).textContent).toContain(
      'Срок хранения файла истёк',
    );
  });

  it('explains unknown links', async () => {
    const fixture = await render();
    http
      .expectOne(`${API}/api/files/share-token`)
      .flush({ code: 'file_not_found' }, { status: 404, statusText: 'Not Found' });
    await fixture.whenStable();

    expect((fixture.nativeElement as HTMLElement).textContent).toContain('Ссылка неверна');
  });

  it('encodes the token in the API path', async () => {
    await render('a/b?c');
    http
      .expectOne(`${API}/api/files/a%2Fb%3Fc`)
      .flush({}, { status: 404, statusText: 'Not Found' });
  });
});
