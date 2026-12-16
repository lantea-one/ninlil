#!/bin/sh
# Create a temporary realm inside the isolated container and acquire a client ticket.
# The matching DNS keytab and user ticket cache stay in /run for the .NET probe.
set -eu
umask 077
# The update client resolves the zone primary's service principal through the container's hosts file.
echo '127.0.0.1 dns.ninlil.test' >> /etc/hosts
kdb5_util create -s -P "$(cat /proc/sys/kernel/random/uuid)"
# Use a short service ticket to exercise the acceptor's provider-reported expiry.
kadmin.local -q 'addprinc -maxlife 2minutes -randkey DNS/dns.ninlil.test'
kadmin.local -q 'ktadd -k /run/dns.keytab DNS/dns.ninlil.test'
kadmin.local -q 'addprinc -randkey tester'
kadmin.local -q 'ktadd -k /run/tester.keytab tester'
krb5kdc -n &
kdc=$!
for _ in 1 2 3 4 5 6 7 8 9 10; do
    if kinit -k -t /run/tester.keytab tester@NINLIL.TEST; then
        echo 'Kerberos client ready'
        wait "$kdc"
        exit $?
    fi
    sleep 1
done
exit 1
