# NetScope

Live view of every packet entering and leaving this PC: where it goes (map + list), which app sent it,
what kind of traffic it is, and totals per country, app and category.

A single ~280 KB exe for Windows 10/11. No installer, no driver, no runtime to install (it uses the .NET Framework 4.8 built into Windows).

## Download and setup
1. Download `NetScope.zip` from the [Releases](../../releases) page.
2. Open it and run `NetScope.exe`. If you run it straight from the zip, NetScope offers to install itself to
   `%LOCALAPPDATA%\Programs\NetScope` with a Start menu shortcut. Or unzip it (*Extract All…*) into any folder and run it from there. It asks for admin rights, which Windows requires for packet capture.
3. On first start a setup window asks:
   - **Where is this PC?** Type your city, click the map, or detect it from your internet address.
   - **Location database:** downloads DB-IP Lite (≈70 MB, free, updated monthly) into a `data` folder next to the exe.
   - **Windows Firewall:** adds an allow rule for NetScope, which is needed to see incoming packets.
   - **Start at sign-in:** optional. Creates a scheduled task so NetScope starts without a UAC prompt each time.
   - Reverse-DNS lookups and local-network traffic: on or off.

You can reopen it any time from **Options → Setup…**.

## Updates
NetScope checks this repository's latest release at start and every 6 hours. A new version is downloaded in the background,
its SHA-256 is checked against the digest GitHub publishes, and it replaces the exe when you close NetScope or click **Restart now**.
Turn it off with **Options → Install updates automatically** (you then get a notice and an *Update now* button),
or check by hand with **Options → Check for updates…**. Releases are tagged `vMAJOR.MINOR.PATCH` and must match `src\AssemblyInfo.cs`.

## Views
- **Map**: arcs from your PC to every destination. Blue dots travel toward you (download) and amber dots travel away (upload).
  Countries are shaded by traffic. Hover a marker for details, double-click it to list its connections.
  Scroll to zoom, drag to pan, right-click → *Set my location here*.
- **Connections**: one row per connection: app (with svchost service names), hostname, address, protocol, category,
  country/city, network owner (ASN), bytes and packets each way, live rate. Click column headers to sort, drag edges to resize.
- **Countries / Apps / Categories**: bytes and packets in/out, connection counts, share of traffic. Double-click to drill in.

## Filter box
Free text searches everything. You can also narrow by field: `app:chrome`, `country:US`, `cat:telemetry`, `proto:quic`,
`host:google`, `ip:142.250`, `port:443`. Combine terms with spaces.

## How it works (accuracy notes)
- Capture: Windows raw sockets (`SIO_RCVALL`), one per interface and IP family, IPv4 and IPv6. No driver install.
  Bytes are IP-level (headers included).
- Network adapters that offload segmentation can hand Windows one large segment in place of several wire packets,
  so packet counts can be slightly lower than on the wire. Byte counts are unaffected.
- App: live kernel network events (ETW, `Microsoft-Windows-Kernel-Network`). Windows reports the owning process with every
  TCP/UDP send and receive, so even connections lasting a few milliseconds are attributed. The TCP/UDP owner tables
  are the fallback. Traffic that no app owns is labelled by reason: **No app listening** (inbound broadcasts or probes
  Windows dropped because no program had that port open) or **Closed before lookup** (rare, fallback path only).
- Hostname: taken from the traffic itself. Sources are DNS answers, TLS SNI, HTTP Host, and QUIC/HTTP3 SNI
  (Initial packets are decrypted using the public keys from RFC 9001). Connections opened before NetScope started
  may show no hostname. *Options → Reverse-DNS* fills those in.
- Location: DB-IP Lite city + ASN databases, read locally. NetScope sends no lookups anywhere.
  Update them via *Options → Update location database*.
- Windows Firewall must allow NetScope inbound, or incoming TCP is invisible. The app detects this and offers a one-click fix.

## Build
`.\build.ps1` uses the C# compiler that ships with Windows (.NET Framework 4.8), so no SDK is needed.
Self-tests: `NetScope.exe --geotest 8.8.8.8`, `--quictest`, and `--selftest 20 out.txt` (needs admin).

If something goes wrong, details are written to `%APPDATA%\NetScope\crash.log`. Please attach it to an issue.

## License
MIT. See [LICENSE](LICENSE).
IP geolocation by [DB-IP](https://db-ip.com) (CC BY 4.0). Map: Natural Earth (public domain).
