import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { of, Subject, throwError } from 'rxjs';
import {
  DnsLookupResult,
  DnsLookupService,
  DnsLookupTransport,
  DnsResourceRecordTypeEnum,
} from '../../../api-client';
import { DnsLookupFormComponent } from './dns-lookup-form.component';

/** Provides a controllable API and exercises the rendered lookup form and reply panel. */
describe('DnsLookupFormComponent', () => {
  const post = vi.fn<DnsLookupService['apiDnsLookupPost']>();

  /** Mounts the page with no DNS request sent. */
  function open() {
    post.mockReset();
    TestBed.configureTestingModule({
      imports: [DnsLookupFormComponent],
      providers: [{ provide: DnsLookupService, useValue: { apiDnsLookupPost: post } }],
    });
    const fixture = TestBed.createComponent(DnsLookupFormComponent);
    fixture.detectChanges();
    return fixture;
  }

  /** Submits through the same form event produced by a keyboard or button submission. */
  function submit(page: HTMLElement): void {
    page.querySelector('form')!.dispatchEvent(new Event('submit', { bubbles: true }));
  }

  it('defaults to an address question over UDP and waits for the operator', () => {
    const fixture = open();
    const page: HTMLElement = fixture.nativeElement;
    expect(post).not.toHaveBeenCalled();
    expect(page.querySelector<HTMLSelectElement>('#lookup-type')?.value).toBe('A');
    expect(page.querySelector<HTMLSelectElement>('#lookup-transport')?.value).toBe('Udp');
    expect(
      [...page.querySelectorAll<HTMLOptionElement>('#lookup-type option')].map(
        ({ value }) => value,
      ),
    ).not.toEqual(expect.arrayContaining(['OPT', 'TKEY', 'TSIG', 'AXFR', 'IXFR']));
    for (const type of ['OPT', 'TKEY', 'TSIG', 'AXFR', 'IXFR']) {
      expect(page.querySelector('#lookup-type option[value="' + type + '"]')).toBeNull();
    }
  });

  it('submits a root question to the selected server and blocks a duplicate submission', async () => {
    const fixture = open();
    const page: HTMLElement = fixture.nativeElement;
    const response = new Subject<DnsLookupResult>();
    post.mockReturnValue(response);
    fixture.componentInstance.form.patchValue({
      name: ' . ',
      server: ' [2001:db8::53]:5353 ',
      type: DnsResourceRecordTypeEnum.Ns,
      transport: DnsLookupTransport.Tcp,
    });
    submit(page);
    submit(page);
    fixture.detectChanges();

    expect(post).toHaveBeenCalledExactlyOnceWith({
      body: { name: '.', server: '[2001:db8::53]:5353', type: 'NS', transport: 'Tcp' },
    });
    expect(page.querySelector('fieldset')?.disabled).toBe(true);
    expect(page.querySelector('[role="status"]')?.textContent).toContain('Waiting');
    response.next({
      name: '.',
      type: DnsResourceRecordTypeEnum.Ns,
      responseCode: 'NOERROR',
      serverAddress: '2001:db8::53',
      port: 5353,
      transport: DnsLookupTransport.Tcp,
      elapsedMilliseconds: 0,
      authoritative: true,
      truncated: true,
      recursionAvailable: true,
      authenticData: true,
    });
    await Promise.resolve();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(page.querySelector('[role="status"]')?.textContent).toContain('NOERROR');
    expect(page.querySelector('fieldset')?.disabled).toBe(false);
    expect(page.textContent).toContain('[2001:db8::53]:5353');
    expect(page.textContent).toContain('0 ms');
    expect([...page.querySelectorAll('abbr')].map((flag) => flag.textContent)).toEqual([
      'AA',
      'TC',
      'RA',
      'AD',
    ]);
  });

  it('renders NXDOMAIN, authority and additional records as text and preserves a zero TTL', async () => {
    const fixture = open();
    const page: HTMLElement = fixture.nativeElement;
    const data = '<img src="text-only" onerror="alert(1)">';
    fixture.componentInstance.form.patchValue({
      name: '_sip._tcp.example.test.',
      server: 'resolver',
    });
    post.mockReturnValue(
      of({
        name: '_sip._tcp.example.test.',
        type: DnsResourceRecordTypeEnum.A,
        responseCode: 'NXDOMAIN',
        answers: [],
        authority: [{ name: 'example.test.', type: 'SOA', recordClass: 'IN', ttl: 0, data }],
        additional: [
          { name: 'ns.example.test.', type: 'A', recordClass: 'IN', ttl: 60, data: '192.0.2.53' },
        ],
      }),
    );
    await fixture.componentInstance.lookup();
    fixture.detectChanges();

    expect(page.querySelector('[role="status"]')?.textContent).toContain('NXDOMAIN');
    expect(page.querySelector('#lookup-answer')?.textContent).toContain('No records');
    const authority = page.querySelector('#lookup-authority tbody');
    expect(authority?.textContent).toContain(data);
    expect(authority?.querySelector('img')).toBeNull();
    expect(authority?.querySelector('[data-label="TTL (s)"]')?.textContent?.trim()).toBe('0');
    expect(page.querySelector('#lookup-additional')?.textContent).toContain('192.0.2.53');
    expect(page.querySelector('[role="alert"]')).toBeNull();
  });

  it('requires both inputs and clears the previous reply when the operator edits a question', async () => {
    const fixture = open();
    const page: HTMLElement = fixture.nativeElement;
    await fixture.componentInstance.lookup();
    fixture.detectChanges();
    expect(post).not.toHaveBeenCalled();
    expect(page.querySelector('[role="alert"]')?.textContent).toContain('Enter a name');
    fixture.componentInstance.form.patchValue({ name: 'example.test', server: 'resolver' });
    post.mockReturnValue(of({ responseCode: 'NOERROR' }));
    await fixture.componentInstance.lookup();
    fixture.detectChanges();
    expect(page.querySelector('#lookup-answer')).not.toBeNull();
    fixture.componentInstance.form.controls.name.setValue('other.example.test');
    fixture.detectChanges();
    expect(page.querySelector('#lookup-answer')).toBeNull();
  });

  it.each([
    [401, 'Sign in again'],
    [403, 'does not have permission'],
    [429, 'too many lookups'],
    [504, 'The DNS lookup timed out.'],
  ])('shows the API failure for HTTP %s instead of a DNS reply', async (status, message) => {
    const fixture = open();
    const page: HTMLElement = fixture.nativeElement;
    fixture.componentInstance.form.patchValue({ name: 'example.test', server: 'resolver' });
    post.mockReturnValue(
      throwError(
        () => new HttpErrorResponse({ status, error: { detail: 'The DNS lookup timed out.' } }),
      ),
    );
    await fixture.componentInstance.lookup();
    fixture.detectChanges();
    expect(page.querySelector('[role="alert"]')?.textContent).toContain(message);
    expect(page.querySelector('#lookup-answer')).toBeNull();
    expect(page.querySelector('fieldset')?.disabled).toBe(false);
  });
});
