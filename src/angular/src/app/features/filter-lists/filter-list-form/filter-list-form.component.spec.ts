import type { Mock } from 'vitest';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap, provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { HttpErrorResponse } from '@angular/common/http';
import {
  DnsFilterListActionEnum,
  DnsFilterListKindEnum,
  DnsFilterListSourceEnum,
  FilterListsService,
} from '../../../api-client';
import { NotificationService } from '../../../shared/notification/notification.service';
import { FilterListFormComponent } from './filter-list-form.component';

function flushMicrotasks(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

/**
 * These tests cover the filter list form: the refresh interval format, the subscription fields,
 * create and edit, validation and errors, and bulk subscribe (appending, naming, one call per
 * line, partial failure). TestBed with a spy-backed `FilterListsService` and a stubbed route.
 */
describe('FilterListFormComponent', () => {
  let filterListsApiSpy: {
    apiFilterListsIdGet: Mock;
    apiFilterListsPost: Mock;
    apiFilterListsIdPut: Mock;
  };
  let notificationSpy: { success: Mock; error: Mock };
  let navigateSpy: Mock;

  /**
   * This helper builds fresh spies, applies `configureApis` and creates the component.
   * `configureApis` must run first because `ngOnInit` calls the APIs at once.
   */
  async function createComponent(listId: string | null, configureApis?: () => void) {
    filterListsApiSpy = {
      apiFilterListsIdGet: vi.fn(),
      apiFilterListsPost: vi.fn(),
      apiFilterListsIdPut: vi.fn(),
    };
    notificationSpy = { success: vi.fn(), error: vi.fn() };

    configureApis?.();

    await TestBed.configureTestingModule({
      imports: [FilterListFormComponent],
      providers: [
        provideRouter([]),
        { provide: FilterListsService, useValue: filterListsApiSpy },
        { provide: NotificationService, useValue: notificationSpy },
        {
          provide: ActivatedRoute,
          useValue: {
            snapshot: { paramMap: convertToParamMap(listId ? { listId } : {}) },
          },
        },
      ],
    }).compileComponents();

    navigateSpy = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);

    const fixture = TestBed.createComponent(FilterListFormComponent);
    fixture.detectChanges();
    await flushMicrotasks();
    fixture.detectChanges();
    return fixture;
  }

  it('accepts a refreshIntervalText value with a days prefix, a real TimeSpan "c" format shape the backend accepts', async () => {
    const fixture = await createComponent(null);

    fixture.componentInstance.form.controls.refreshIntervalText.setValue('2.12:00:00');
    expect(fixture.componentInstance.form.controls.refreshIntervalText.hasError('pattern')).toBe(
      false,
    );
  });

  it('rejects a refreshIntervalText under one hour with belowMinimum, as the backend does', async () => {
    const fixture = await createComponent(null);
    const control = fixture.componentInstance.form.controls.refreshIntervalText;

    control.setValue('00:59:59');
    expect(control.hasError('belowMinimum')).toBe(true);

    control.setValue('01:00:00');
    expect(control.hasError('belowMinimum')).toBe(false);

    control.setValue('1.00:00:00');
    expect(control.hasError('belowMinimum')).toBe(false);
  });

  it('accepts a blank refreshIntervalText, which the backend reads as every 24 hours', async () => {
    const fixture = await createComponent(null);
    const control = fixture.componentInstance.form.controls.refreshIntervalText;

    control.setValue('');
    expect(control.valid).toBe(true);
  });

  it('create mode: defaults to Local source, with no owning list to load', async () => {
    const fixture = await createComponent(null);

    expect(fixture.componentInstance.isEditMode).toBe(false);
    expect(fixture.componentInstance.selectedSource()).toBe(DnsFilterListSourceEnum.Local);
    expect(filterListsApiSpy.apiFilterListsIdGet).not.toHaveBeenCalled();
  });

  it('showSubscriptionSection() is true only when source is Subscribed', async () => {
    const fixture = await createComponent(null);

    expect(fixture.componentInstance.showSubscriptionSection()).toBe(false);
    fixture.componentInstance.form.controls.source.setValue(DnsFilterListSourceEnum.Subscribed);
    expect(fixture.componentInstance.showSubscriptionSection()).toBe(true);
  });

  it('edit mode: loads the existing filter list and populates every field', async () => {
    const fixture = await createComponent('list-1', () => {
      filterListsApiSpy.apiFilterListsIdGet.mockReturnValue(
        of({
          id: 'list-1',
          name: 'threat-intel',
          kind: DnsFilterListKindEnum.Domain,
          action: DnsFilterListActionEnum.Block,
          source: DnsFilterListSourceEnum.Subscribed,
          subscriptionUrl: 'https://example.com/list.txt',
          refreshInterval: '01:00:00',
          isDisabled: false,
        }),
      );
    });

    expect(fixture.componentInstance.isEditMode).toBe(true);
    expect(fixture.componentInstance.selectedSource()).toBe(DnsFilterListSourceEnum.Subscribed);
    expect(fixture.componentInstance.form.controls.subscriptionUrl.value).toBe(
      'https://example.com/list.txt',
    );
  });

  it('save() rejects a Subscribed source with no subscription URL before ever calling the API', async () => {
    const fixture = await createComponent(null);
    fixture.componentInstance.form.patchValue({
      name: 'threat-intel',
      source: DnsFilterListSourceEnum.Subscribed,
    });

    await fixture.componentInstance.save();

    expect(filterListsApiSpy.apiFilterListsPost).not.toHaveBeenCalled();
    expect(fixture.componentInstance.errorMessage()).toContain('subscriptionUrl');
  });

  it('save() in create mode POSTs the built request and navigates to the list', async () => {
    const fixture = await createComponent(null, () => {
      filterListsApiSpy.apiFilterListsPost.mockReturnValue(of({ id: 'new-list' }));
    });

    fixture.componentInstance.form.patchValue({ name: 'threat-intel' });
    await fixture.componentInstance.save();

    expect(filterListsApiSpy.apiFilterListsPost).toHaveBeenCalledWith({
      body: expect.objectContaining({ name: 'threat-intel' }),
    });
    expect(navigateSpy).toHaveBeenCalledWith(['/filter-lists']);
  });

  it('save() in edit mode PUTs the built request and navigates back to the list', async () => {
    const fixture = await createComponent('list-1', () => {
      filterListsApiSpy.apiFilterListsIdGet.mockReturnValue(
        of({ id: 'list-1', name: 'threat-intel', source: DnsFilterListSourceEnum.Local }),
      );
      filterListsApiSpy.apiFilterListsIdPut.mockReturnValue(of(undefined));
    });

    await fixture.componentInstance.save();

    expect(filterListsApiSpy.apiFilterListsIdPut).toHaveBeenCalledWith({
      id: 'list-1',
      body: expect.objectContaining({ name: 'threat-intel' }),
    });
    expect(navigateSpy).toHaveBeenCalledWith(['/filter-lists']);
  });

  it('shows an error message and does not navigate when saving fails', async () => {
    const fixture = await createComponent(null, () => {
      filterListsApiSpy.apiFilterListsPost.mockReturnValue(
        throwError(
          () =>
            new HttpErrorResponse({ status: 409, error: 'A filter list named x already exists.' }),
        ),
      );
    });
    fixture.componentInstance.form.patchValue({ name: 'threat-intel' });

    await fixture.componentInstance.save();

    expect(fixture.componentInstance.errorMessage()).toBe('A filter list named x already exists.');
    expect(navigateSpy).not.toHaveBeenCalled();
  });

  it('save() does nothing while the form is invalid', async () => {
    const fixture = await createComponent(null);
    fixture.componentInstance.form.patchValue({ name: '' });

    await fixture.componentInstance.save();

    expect(filterListsApiSpy.apiFilterListsPost).not.toHaveBeenCalled();
  });

  it('isBulkSubscriptionMode() is true for a new Subscribed list', async () => {
    const fixture = await createComponent(null);
    expect(fixture.componentInstance.isBulkSubscriptionMode()).toBe(false);
    fixture.componentInstance.form.controls.source.setValue(DnsFilterListSourceEnum.Subscribed);
    expect(fixture.componentInstance.isBulkSubscriptionMode()).toBe(true);
  });

  it('isBulkSubscriptionMode() is false in edit mode, even for a Subscribed list', async () => {
    const fixture = await createComponent('list-1', () => {
      filterListsApiSpy.apiFilterListsIdGet.mockReturnValue(
        of({ id: 'list-1', name: 'threat-intel', source: DnsFilterListSourceEnum.Subscribed }),
      );
    });
    expect(fixture.componentInstance.isBulkSubscriptionMode()).toBe(false);
  });

  it('appendLine() adds a known block-list URL as a new textarea line without replacing existing content', async () => {
    const fixture = await createComponent(null);
    fixture.componentInstance.form.controls.source.setValue(DnsFilterListSourceEnum.Subscribed);
    fixture.componentInstance.form.controls.subscriptionUrl.setValue(
      'https://example.com/custom.txt',
    );

    fixture.componentInstance.appendLine('https://big.oisd.nl/');

    expect(fixture.componentInstance.form.controls.subscriptionUrl.value).toBe(
      'https://example.com/custom.txt\nhttps://big.oisd.nl/',
    );
  });

  it("save() in bulk-subscription create mode with a line matching a known block list derives that list's own name", async () => {
    const fixture = await createComponent(null, () => {
      filterListsApiSpy.apiFilterListsPost.mockReturnValue(of({ id: 'new-list' }));
    });
    fixture.componentInstance.form.patchValue({
      name: 'ignored',
      source: DnsFilterListSourceEnum.Subscribed,
      subscriptionUrl: 'https://big.oisd.nl/',
    });

    await fixture.componentInstance.save();

    expect(filterListsApiSpy.apiFilterListsPost).toHaveBeenCalledWith({
      body: expect.objectContaining({
        name: 'OISD Big',
        subscriptionUrl: 'https://big.oisd.nl/',
        source: DnsFilterListSourceEnum.Subscribed,
      }),
    });
    expect(navigateSpy).toHaveBeenCalledWith(['/filter-lists']);
  });

  it('save() in bulk-subscription create mode with multiple lines POSTs one filter list per non-blank line', async () => {
    const fixture = await createComponent(null, () => {
      filterListsApiSpy.apiFilterListsPost.mockReturnValue(of({ id: 'created' }));
    });
    fixture.componentInstance.form.patchValue({
      name: 'custom',
      source: DnsFilterListSourceEnum.Subscribed,
      subscriptionUrl: 'https://big.oisd.nl/\nhttps://example.com/a.txt\nhttps://example.com/b.txt',
    });

    await fixture.componentInstance.save();

    expect(filterListsApiSpy.apiFilterListsPost).toHaveBeenCalledTimes(3);
    expect(filterListsApiSpy.apiFilterListsPost.mock.calls[0][0].body).toEqual(
      expect.objectContaining({ name: 'OISD Big', subscriptionUrl: 'https://big.oisd.nl/' }),
    );
    expect(filterListsApiSpy.apiFilterListsPost.mock.calls[1][0].body).toEqual(
      expect.objectContaining({
        name: 'custom 2',
        subscriptionUrl: 'https://example.com/a.txt',
      }),
    );
    expect(filterListsApiSpy.apiFilterListsPost.mock.calls[2][0].body).toEqual(
      expect.objectContaining({
        name: 'custom 3',
        subscriptionUrl: 'https://example.com/b.txt',
      }),
    );
    expect(navigateSpy).toHaveBeenCalledWith(['/filter-lists']);
  });

  it('save() in bulk-subscription create mode with multiple lines reports a partial failure clearly and keeps only the failed lines for retry', async () => {
    const fixture = await createComponent(null, () => {
      filterListsApiSpy.apiFilterListsPost.mockImplementation(
        (args: { body: { subscriptionUrl: string } }) =>
          args.body.subscriptionUrl === 'https://example.com/a.txt'
            ? throwError(
                () =>
                  new HttpErrorResponse({
                    status: 409,
                    error: "A filter list named 'custom 2' already exists.",
                  }),
              )
            : of({ id: 'created' }),
      );
    });
    fixture.componentInstance.form.patchValue({
      name: 'custom',
      source: DnsFilterListSourceEnum.Subscribed,
      subscriptionUrl: 'https://big.oisd.nl/\nhttps://example.com/a.txt',
    });

    await fixture.componentInstance.save();

    expect(filterListsApiSpy.apiFilterListsPost).toHaveBeenCalledTimes(2);
    expect(navigateSpy).not.toHaveBeenCalled();
    expect(fixture.componentInstance.errorMessage()).toContain('1 of 2 filter lists created');
    expect(fixture.componentInstance.errorMessage()).toContain('https://example.com/a.txt');
    expect(fixture.componentInstance.errorMessage()).toContain(
      "A filter list named 'custom 2' already exists.",
    );
    expect(fixture.componentInstance.form.controls.subscriptionUrl.value).toBe(
      'https://example.com/a.txt',
    );
    expect(notificationSpy.success).toHaveBeenCalledWith('1 of 2 filter lists created.');
  });

  it('save() retrying the failed line of a three-line bulk subscribe reuses the number the line had, not its new position', async () => {
    let failSecond = true;
    const fixture = await createComponent(null, () => {
      filterListsApiSpy.apiFilterListsPost.mockImplementation(
        (args: { body: { subscriptionUrl: string } }) =>
          args.body.subscriptionUrl === 'https://example.com/b.txt' && failSecond
            ? throwError(() => new HttpErrorResponse({ status: 500, error: 'boom' }))
            : of({ id: 'created' }),
      );
    });
    fixture.componentInstance.form.patchValue({
      name: 'custom',
      source: DnsFilterListSourceEnum.Subscribed,
      subscriptionUrl:
        'https://example.com/a.txt\nhttps://example.com/b.txt\nhttps://example.com/c.txt',
    });
    await fixture.componentInstance.save();
    expect(fixture.componentInstance.form.controls.subscriptionUrl.value).toBe(
      'https://example.com/b.txt',
    );

    failSecond = false;
    filterListsApiSpy.apiFilterListsPost.mockClear();
    await fixture.componentInstance.save();

    expect(filterListsApiSpy.apiFilterListsPost).toHaveBeenCalledTimes(1);
    expect(filterListsApiSpy.apiFilterListsPost).toHaveBeenCalledWith({
      body: expect.objectContaining({
        name: 'custom 2',
        subscriptionUrl: 'https://example.com/b.txt',
      }),
    });
  });
});
