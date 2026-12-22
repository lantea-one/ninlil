import type { Mock } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { BrandingSettingsService as BrandingApiService } from '../../api-client';
import { BrandingService } from './branding.service';

/**
 * This fake supplies responses from `BrandingApiService` for the service tests.
 */
interface FakeBrandingApiService {
  apiBrandingSettingsEffectiveGet: Mock;
}

/**
 * These tests cover `BrandingService.initialize`: the configured title on success and the
 * default title when the read fails or no title is set. TestBed with a fake `BrandingApiService`;
 * the tests check `document.title`.
 */
describe('BrandingService', () => {
  let service: BrandingService;
  let brandingApiSpy: FakeBrandingApiService;
  const originalTitle = document.title;

  beforeEach(() => {
    brandingApiSpy = {
      apiBrandingSettingsEffectiveGet: vi.fn(),
    };

    TestBed.configureTestingModule({
      providers: [BrandingService, { provide: BrandingApiService, useValue: brandingApiSpy }],
    });

    service = TestBed.inject(BrandingService);
  });

  afterEach(() => {
    document.title = originalTitle;
  });

  it('starts with document.title untouched until initialize() actually runs', () => {
    expect(service.siteTitle()).toBeNull();
    expect(service.logoDataUri()).toBeNull();
  });

  it("initialize() falls back to this app's own compiled-in title when the read fails (e.g. an anonymous caller pre-sign-in)", async () => {
    brandingApiSpy.apiBrandingSettingsEffectiveGet.mockReturnValue(
      throwError(() => new Error('401 Unauthorized')),
    );

    await service.initialize();

    expect(document.title).toBe('Ninlil Admin');
    expect(service.siteTitle()).toBeNull();
    expect(service.logoDataUri()).toBeNull();
  });

  it('initialize() applies a real configured site title to document.title on success', async () => {
    brandingApiSpy.apiBrandingSettingsEffectiveGet.mockReturnValue(
      of({ siteTitle: 'Acme Corp DNS', logoDataUri: 'data:image/png;base64,AAAA' }),
    );

    await service.initialize();

    expect(document.title).toBe('Acme Corp DNS');
    expect(service.siteTitle()).toBe('Acme Corp DNS');
    expect(service.logoDataUri()).toBe('data:image/png;base64,AAAA');
  });

  it('initialize() falls back to the compiled-in title when no custom title is configured', async () => {
    brandingApiSpy.apiBrandingSettingsEffectiveGet.mockReturnValue(
      of({ siteTitle: null, logoDataUri: null }),
    );

    await service.initialize();

    expect(document.title).toBe('Ninlil Admin');
  });
});
