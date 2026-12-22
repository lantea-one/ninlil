import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap } from '@angular/router';
import { of, throwError } from 'rxjs';
import { FilterCheckService } from '../../../api-client-legacy';
import { FilterCheckFormComponent } from './filter-check-form.component';

/** Covers a linked domain check and the verdict, rule explanations, schedule and API error shown in the form. */
describe('FilterCheckFormComponent', () => {
  let post: jasmine.Spy;

  /** Opens the checker on a domain supplied by the query log and provides a controllable API. */
  function open() {
    post = jasmine.createSpy('apiFilterCheckPost');
    TestBed.configureTestingModule({
      imports: [FilterCheckFormComponent],
      providers: [
        { provide: FilterCheckService, useValue: { apiFilterCheckPost: post } },
        {
          provide: ActivatedRoute,
          useValue: { queryParamMap: of(convertToParamMap({ domain: 'ads.example.test.' })) },
        },
      ],
    });
    const fixture = TestBed.createComponent(FilterCheckFormComponent);
    fixture.detectChanges();
    return fixture;
  }

  it('starts with the linked domain and posts the requested client and list scope', async () => {
    const fixture = open();
    const page: HTMLElement = fixture.nativeElement;
    expect(page.querySelector<HTMLInputElement>('#check-domain')?.value).toBe('ads.example.test.');
    expect(post).not.toHaveBeenCalled();
    fixture.componentInstance.form.patchValue({
      clientAddress: ' 192.0.2.17 ',
      clientId: ' kitchen ',
      allLists: true,
    });
    post.and.returnValue(
      of({
        verdict: 'Blocked',
        filteringEnabled: false,
        scheduleBlock: 'ClientPause',
        matches: [
          {
            listId: 'list1',
            listName: 'Ads',
            action: 'Block',
            rule: '*.example.test',
            cancelledByException: true,
          },
        ],
      }),
    );
    await fixture.componentInstance.check();
    fixture.detectChanges();

    expect(post).toHaveBeenCalledOnceWith({
      filterCheckRequest: {
        domain: 'ads.example.test.',
        clientAddress: '192.0.2.17',
        clientId: 'kitchen',
        allLists: true,
      },
    });
    expect(page.querySelector('c-badge')?.textContent).toContain('Blocked');
    expect(page.textContent).toContain('Client is paused');
    expect(page.textContent).toContain('List filtering is inactive');
    expect(page.textContent).toContain('may not apply to the client');
    const row = page.querySelector('tbody tr');
    expect(row?.textContent).toContain('Ads');
    expect(row?.textContent).toContain('Block');
    expect(row?.textContent).toContain('*.example.test');
    expect(row?.textContent).toContain('Cancels this match');
  });

  it('shows an empty result and handles a permission error on a later check', async () => {
    const fixture = open();
    const page: HTMLElement = fixture.nativeElement;
    post.and.returnValue(of({ verdict: 'Allowed', filteringEnabled: true, matches: [] }));
    await fixture.componentInstance.check();
    fixture.detectChanges();
    expect(page.textContent).toContain('Allowed');
    expect(page.textContent).toContain('No domain list matches');
    expect(page.textContent).not.toContain('List filtering is inactive');

    post.and.returnValue(
      throwError(
        () => new HttpErrorResponse({ status: 403, error: { detail: 'Permission denied.' } }),
      ),
    );
    await fixture.componentInstance.check();
    fixture.detectChanges();
    expect(page.querySelector('[role="alert"]')?.textContent).toContain('Permission denied.');
    expect(page.querySelector('c-badge')).toBeNull();
  });
});
