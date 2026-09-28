# Third-party notices

EventPump uses the following third-party package:

## NetMQ

- Package: NetMQ 4.0.4.3
- Project: https://github.com/zeromq/netmq
- License: GNU Lesser General Public License, version 3 (LGPL-3.0), with the special linking exception granted by its copyright holders
- License text and exception: https://github.com/zeromq/netmq/blob/master/COPYING.LESSER
- GNU GPL version 3, incorporated by LGPL-3.0: https://www.gnu.org/licenses/gpl-3.0.html

NetMQ provides the interprocess sockets used by GlobalPump and GlobalPumpClient. EventPump references NetMQ as a separate NuGet dependency; NetMQ's code is not included in the EventPump package. NetMQ remains under its own license. EventPump's Apache-2.0 license applies to EventPump's own code.

If you redistribute an application containing NetMQ, include the applicable license texts and preserve its notices. If you modify NetMQ itself, its license governs those modifications. Consult the license texts for the full terms.
