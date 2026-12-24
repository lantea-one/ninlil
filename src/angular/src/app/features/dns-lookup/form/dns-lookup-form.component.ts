import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NonNullableFormBuilder, ReactiveFormsModule } from '@angular/forms';
import {
  ButtonDirective,
  CardBodyComponent,
  CardComponent,
  FormControlDirective,
  FormLabelDirective,
  FormSelectDirective,
  TableDirective,
} from '@coreui/angular';
import { firstValueFrom } from 'rxjs';
import {
  DnsLookupResult,
  DnsLookupService,
  DnsLookupTransport,
  DnsResourceRecordTypeEnum,
} from '../../../api-client';
import { extractErrorMessage } from '../../../shared/http-error/http-error.util';

/** Query types the diagnostic endpoint accepts for a single IN question. */
const QUERY_TYPES = Object.values(DnsResourceRecordTypeEnum)
  .filter((value) => !['OPT', 'TKEY', 'TSIG', 'AXFR', 'IXFR'].includes(value))
  .sort();

/** Transport labels and endpoint formats for the lookup form. */
const TRANSPORTS = {
  [DnsLookupTransport.Udp]: {
    label: 'UDP (TCP fallback)',
    help: 'Enter a host, with an optional port. UDP retries a truncated reply over TCP.',
    placeholder: '192.0.2.53',
  },
  [DnsLookupTransport.Tcp]: {
    label: 'TCP',
    help: 'Enter a host, with an optional port. Use [address]:port for IPv6 with a port.',
    placeholder: '[2001:db8::53]:5353',
  },
  [DnsLookupTransport.Tls]: {
    label: 'DNS over TLS',
    help: 'Enter a host that matches the server certificate, with an optional port.',
    placeholder: 'resolver.example.test:853',
  },
  [DnsLookupTransport.Https]: {
    label: 'DNS over HTTPS',
    help: 'Enter the full HTTPS URL. Omit credentials, query parameters and fragments.',
    placeholder: 'https://resolver.example.test/dns-query',
  },
  [DnsLookupTransport.Quic]: {
    label: 'DNS over QUIC',
    help: 'Enter a host that matches the server certificate, with an optional port.',
    placeholder: 'resolver.example.test:853',
  },
  [DnsLookupTransport.DnsCrypt]: {
    label: 'DNSCrypt',
    help: 'Enter the full DNSCrypt server stamp.',
    placeholder: 'sdns://…',
  },
} satisfies Record<DnsLookupTransport, { label: string; help: string; placeholder: string }>;

/** DNS resource record sections in reply order, including empty sections. */
const SECTIONS = [
  { key: 'answers', id: 'lookup-answer', label: 'Answer' },
  { key: 'authority', id: 'lookup-authority', label: 'Authority' },
  { key: 'additional', id: 'lookup-additional', label: 'Additional' },
] as const;

/** Flags from the upstream reply, displayed by their DNS header abbreviations. */
const FLAGS = [
  { key: 'authoritative', label: 'AA', name: 'Authoritative answer' },
  { key: 'truncated', label: 'TC', name: 'Truncated reply' },
  { key: 'recursionAvailable', label: 'RA', name: 'Recursion available' },
  { key: 'authenticData', label: 'AD', name: 'Authentic data reported by the server' },
] as const;

/** Sends an operator's one-off question through the DNS lookup API and displays the upstream reply. */
@Component({
  selector: 'app-dns-lookup-form',
  imports: [
    ButtonDirective,
    CardBodyComponent,
    CardComponent,
    FormControlDirective,
    FormLabelDirective,
    FormSelectDirective,
    ReactiveFormsModule,
    TableDirective,
  ],
  templateUrl: './dns-lookup-form.component.html',
  styleUrl: './dns-lookup-form.component.scss',
})
export class DnsLookupFormComponent {
  private readonly api = inject(DnsLookupService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly formBuilder = inject(NonNullableFormBuilder);

  /** Inputs for one diagnostic lookup, with a default address question over UDP. */
  readonly form = this.formBuilder.group({
    name: '',
    server: '',
    type: this.formBuilder.control<DnsResourceRecordTypeEnum>(DnsResourceRecordTypeEnum.A),
    transport: this.formBuilder.control<DnsLookupTransport>(DnsLookupTransport.Udp),
  });

  /** Available selections and result sections for the template. */
  protected readonly queryTypes = QUERY_TYPES;
  protected readonly transports = Object.values(DnsLookupTransport);
  protected readonly transportInfo = TRANSPORTS;
  protected readonly sections = SECTIONS;
  protected readonly flags = FLAGS;

  /** Reply to the submitted query. Clears when the operator edits the form or runs another lookup. */
  protected readonly reply = signal<DnsLookupResult | null>(null);
  /** Disables duplicate submissions and announces the lookup in progress. */
  protected readonly pending = signal(false);
  /** Explains input problems and failures that occur before a DNS reply. */
  protected readonly errorMessage = signal<string | null>(null);

  constructor() {
    this.form.valueChanges.pipe(takeUntilDestroyed()).subscribe(() => {
      this.reply.set(null);
      this.errorMessage.set(null);
    });
  }

  /** Sends one question and keeps network failures separate from returned DNS response codes. */
  async lookup(): Promise<void> {
    if (this.pending()) return;
    this.reply.set(null);
    this.errorMessage.set(null);

    const { name: rawName, server: rawServer, type, transport } = this.form.getRawValue();
    const name = rawName.trim();
    const server = rawServer.trim();
    if (!name || !server) {
      this.errorMessage.set('Enter a name and a DNS server.');
      return;
    }

    this.pending.set(true);
    try {
      const result = await firstValueFrom(
        this.api
          .apiDnsLookupPost({ body: { name, server, type, transport } })
          .pipe(takeUntilDestroyed(this.destroyRef)),
        { defaultValue: null },
      );
      if (result) this.reply.set(result);
    } catch (error) {
      this.errorMessage.set(this.lookupError(error));
    } finally {
      this.pending.set(false);
    }
  }

  /** Formats the responding address and port unambiguously for IPv4 and IPv6. */
  protected peer({ serverAddress, port }: DnsLookupResult): string {
    if (!serverAddress) return 'Unknown';
    if (port === undefined) return serverAddress;
    return serverAddress.includes(':')
      ? '[' + serverAddress + ']:' + port
      : serverAddress + ':' + port;
  }

  private lookupError(error: unknown): string {
    if (error instanceof HttpErrorResponse) {
      switch (error.status) {
        case 401:
          return 'Sign in again to run a DNS lookup.';
        case 403:
          return 'Your account does not have permission to run a DNS lookup.';
        case 429:
          return 'The server is handling too many lookups. Try again shortly.';
      }
    }
    return extractErrorMessage(error, 'Could not run the DNS lookup.');
  }
}
