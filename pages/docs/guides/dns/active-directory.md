# Active Directory DNS with Windows or Samba

Use Ninlil as the authoritative DNS server for a single-domain forest. The example
uses `corp.example`, realm `CORP.EXAMPLE`, a Linux DNS server at `dns.corp.example`
(`192.0.2.53`) and a domain controller at `dc1.corp.example` (`192.0.2.10`).
Replace these values throughout. The controller provides Kerberos and the global
catalog. Ninlil stores the DNS zones in its configured database, outside AD replication.

Registration and locator lookups have been verified with Samba AD 4.17.12 in an
isolated domain. The Windows procedure follows Microsoft's documentation and
still needs verification against a live Windows domain.

Start with a test domain. Keep existing DNS available until the new server passes
the checks below. The template creates two new zones. It cannot import existing
AD-integrated zones or merge records into zones that already exist. For an existing
domain, plan the transfer of all other records, delegations and clients separately.
Use a relational database or a MongoDB deployment that supports transactions.

## 1. Prepare the DNS service identity

Synchronize the clocks on the controller, DNS host and clients. Resolve the controller
and reach its KDC before asking it to register records. Use a dedicated service
account for the DNS principal. Keep the keytab private and transfer it through a
protected channel. Never use a controller's machine account for the Ninlil service.

**Windows AD.** From an elevated Command Prompt with delegated rights, use an
existing dedicated account `CORP\svc-ninlil` configured for AES256. Use a restricted
working directory. Check the SPN before changing it.

```bat
setspn -Q DNS/dns.corp.example
```

Expect no existing registration for a new identity. If another account owns the
name, stop and resolve that conflict. Register it only once.

```bat
setspn -S DNS/dns.corp.example CORP\svc-ninlil
```

Expect a successful account update. Generate the keytab using an interactive
password prompt. This operation can change the account's password and principal
mapping. Coordinate replacement of existing keytabs before rotating a service account.
The `-desonly` switch clears the DES-only restriction so the account can use AES.

```bat
ktpass /out dns.keytab /princ DNS/dns.corp.example@CORP.EXAMPLE /mapuser CORP\svc-ninlil /pass * /crypto AES256-SHA1 /ptype KRB5_NT_PRINCIPAL -desonly
```

Expect a file named `dns.keytab` for the specified principal. Check the principal
and key version on the Linux host before switching traffic. See Microsoft's
[setspn](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/setspn)
and [ktpass](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/ktpass)
references.

**Samba AD.** On the controller, use a protected working directory and a new
dedicated account. If you already have a dedicated account, omit the first command.

```bash
samba-tool user create svc-ninlil --random-password
# Expected output includes User 'svc-ninlil' added successfully
samba-tool spn add DNS/dns.corp.example svc-ninlil
# Expected result is a successful exit. Check the mapping below.
samba-tool spn list svc-ninlil
# The list includes DNS/dns.corp.example
samba-tool domain exportkeytab ./dns.keytab --principal=DNS/dns.corp.example
# Expected output includes Export one principal
```

Always specify the principal so the file contains only the DNS service keys.
See [samba-tool](https://www.samba.org/samba/docs/current/man-html/samba-tool.8.html).

## 2. Configure Ninlil

Install the MIT Kerberos libraries on the Linux host or use the Ninlil container
image, which includes them. Put the keytab at `/etc/ninlil/dns.keytab` with read
access limited to the service and administrators. For Docker, mount the file
read-only and allow UID 1654 to read it. With the MIT Kerberos tools installed,
check the keytab as the service user.

```bash
klist -k /etc/ninlil/dns.keytab
```

Expect a key version and `DNS/dns.corp.example@CORP.EXAMPLE`. Configure these
environment variables and restart Ninlil. The advertised hostname determines the
SOA primary and must agree with the service principal.

```dotenv
NINLIL_DNS_SERVER_AUTHORITATIVE_HOSTNAME_STRING=dns.corp.example
NINLIL_DNS_SERVER_TSIG_GSS_ENABLE=true
NINLIL_DNS_SERVER_TSIG_GSS_KEYTAB_PATH=/etc/ninlil/dns.keytab
NINLIL_DNS_SERVER_TSIG_GSS_SERVICE_PRINCIPAL_NAME=DNS/dns.corp.example@CORP.EXAMPLE
```

## 3. Create the zones and check update permissions

In **Zones**, select **New Active Directory zone**. Enter `corp.example` and
`CORP.EXAMPLE`. Select **Add DC locator records** for a first controller that
needs DNS to discover its KDC. Enter `dc1.corp.example` and `192.0.2.10`.
This creates static addresses and locator records. Use this option only for
controllers that offer the global catalog. Leave it off when the controllers can
already reach a KDC and will register their own records.

Check that both `corp.example` and `_msdcs.corp.example` exist. In the parent
zone add an A record for `dns.corp.example` pointing to `192.0.2.53`. Arrange
delegation and any necessary glue at the parent of `corp.example`. Keep TCP and UDP
port 53 reachable from clients and controllers.

In **Dynamic updates & transfers**, review both zones before directing clients
to the server. The template allows `*@CORP.EXAMPLE`. Narrow this case-sensitive
pattern to the intended registration identities. The first accepted Kerberos
update claims an unowned name. For shared names, list trusted registration
services in both the allowed and proxy lists. Proxies can change other principals'
records. Keep unsigned networks empty for secure-only registration. If explicitly
allowed, unsigned clients can change only unowned names.

Ordinary zones default to aging off. The template enables it with seven days of
no-refresh followed by seven days of refresh. The records page shows the last
refresh of dynamic records. Static records do not expire. Review stale registrations
before running **Scavenge now**.

## 4. Register the controller and clients

First point one controller's DNS resolver at `192.0.2.53`. Check that its KDC is
still discoverable. Move other controllers and clients only after verification.
Avoid mixing authoritative servers that have different copies of the zone.

**Samba.** Use a controller configured for external DNS. A newly provisioned
Samba domain with `--dns-backend=NONE` can use the static locator records above
to bootstrap registration. Do not reprovision an existing controller. Merely
stopping Samba's DNS listener can leave the controller registering itself as
a name server. Check both NS answers below.

```bash
samba_dnsupdate --use-nsupdate --verbose
```

Expect a successful exit and successful updates on the first pass. A repeat with
unchanged records should report `No DNS updates needed`. For periodic registration,
configure Samba's [dns update command](https://www.samba.org/samba/docs/current/man-html/smb.conf.5.html#DNSUPDATECOMMAND)
in the global section of `smb.conf`, adjusting the executable path for the distribution.

```ini
[global]
    dns update command = /usr/sbin/samba_dnsupdate --use-nsupdate
```

**Windows.** On a domain-joined client with DNS registration enabled, use an
elevated Command Prompt after setting its DNS server to `192.0.2.53`.

```bat
ipconfig /registerdns
```

Expect a message that registration has started. Check the client record separately
after the request completes. Windows can first send an unsigned update, receive
`REFUSED`, then retry with Kerberos. Keep unsigned access disabled for this test.
See [Windows dynamic updates](https://learn.microsoft.com/en-us/windows-server/networking/dns/dynamic-update)
and [ipconfig](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/ipconfig).

## 5. Verify the answers

Query Ninlil directly. In this single-controller example the PDC locator is
registered by the controller, so it checks more than the static template.

```bash
dig @192.0.2.53 +short corp.example NS
# dns.corp.example.
dig @192.0.2.53 +short _msdcs.corp.example NS
# dns.corp.example.
dig @192.0.2.53 +short _ldap._tcp.dc._msdcs.corp.example SRV
# 0 100 389 dc1.corp.example.
dig @192.0.2.53 +short _kerberos._tcp.corp.example SRV
# 0 100 88 dc1.corp.example.
dig @192.0.2.53 +short _ldap._tcp.pdc._msdcs.corp.example SRV
# 0 100 389 dc1.corp.example.
dig @192.0.2.53 +short dc1.corp.example A
# 192.0.2.10
```

In **Zones**, open the records for both zones. Verify each expected target, the
client's address and the refresh time on newly registered dynamic records. An
unexpected controller in the NS answers can send queries to a host without DNS.
Correct the controller's registration settings before removing stale NS records.

## Troubleshooting

- **KDC unavailable or clock skew.** Verify the controller's address, the Kerberos
  SRV records and synchronized time. Check which Kerberos configuration the update
  process reads. A working interactive ticket alone does not prove that Samba can
  discover its KDC.
- **BADKEY or TKEY negotiation failure.** Check the exact service name, realm,
  key version and keytab permissions. Keep the exchange on one Ninlil process.
  A restart expires negotiated contexts. Start a new exchange.
- **BADSIG.** Check the signing identity and shared secret for HMAC updates.
  A failed GSS integrity check can return BADKEY under
  [RFC 3645 §5.2](https://www.rfc-editor.org/rfc/rfc3645.html#section-5.2).
- **REFUSED after authentication.** Check both zones' principal lists, name
  ownership and any required proxy grant.
- **Missing GSSAPI library.** Verify `libgssapi_krb5.so.2` and `libkrb5.so.3`
  are available in the server's Linux environment, then restart the service.
