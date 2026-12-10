using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;

namespace NetScope
{
    struct FlowKey : IEquatable<FlowKey>
    {
        public Addr Local, Remote;
        public int Ports; // local << 16 | remote
        public byte Proto;

        public bool Equals(FlowKey o) { return Ports == o.Ports && Proto == o.Proto && Remote.Equals(o.Remote) && Local.Equals(o.Local); }
        public override bool Equals(object o) { return o is FlowKey && Equals((FlowKey)o); }
        public override int GetHashCode() { unchecked { return (Remote.GetHashCode() * 397) ^ (Local.GetHashCode() * 31) ^ Ports ^ (Proto << 24); } }
    }

    class ProcInfo
    {
        public int Pid;
        public string Name = "", Path, Service;
        public Image Icon;
        public string Display { get { return Service != null ? Name + " (" + Service + ")" : Name; } }
    }

    class Flow
    {
        public FlowKey Key;
        public IPAddress LocalIP, RemoteIP;
        public int LocalPort, RemotePort;
        public byte Proto;
        public long BytesIn, BytesOut, PktsIn, PktsOut;
        public DateTime First, Last;
        public char Initiator = '?'; // 'O' this PC opened it, 'I' remote opened it
        public bool Closed;
        public ProcInfo Proc;
        public int ProcTries;
        public string Host, HostSource;
        public string Service, Category;
        public GeoInfo Geo;
        public AsnInfo Asn;
        public double RateIn, RateOut;
        public long PrevIn, PrevOut;
        public bool NeedsClassify = true;
        // inspection state
        public int Inspected;
        public byte[] TlsBuf;
        public int TlsLen;
        public QuicState Quic;
        public bool PtrTried;

        public string ProtoName { get { return Proto == 6 ? "TCP" : Proto == 17 ? "UDP" : Proto == 1 ? "ICMP" : Proto == 58 ? "ICMPv6" : Proto == 2 ? "IGMP" : "IP/" + Proto; } }
        public string AppName { get { return Proc != null ? Proc.Name : ProcTries >= ProcessResolver.MaxTries ? (Initiator == 'I' ? "(no app listening)" : "(closed before lookup)") : "…"; } }
        public string AppKey { get { return Proc != null ? Proc.Name : ProcTries >= ProcessResolver.MaxTries ? (Initiator == 'I' ? "No app listening" : "Closed before lookup") : "Identifying…"; } }
        public string RemoteEndpoint
        {
            get
            {
                string ip = RemoteIP.AddressFamily == AddressFamily.InterNetworkV6 ? "[" + RemoteIP + "]" : RemoteIP.ToString();
                return RemotePort > 0 ? ip + ":" + RemotePort : ip;
            }
        }
        public string HostOrIp { get { return Host ?? RemoteIP.ToString(); } }
        public long Bytes { get { return BytesIn + BytesOut; } }
        public long Packets { get { return PktsIn + PktsOut; } }
    }

    class Totals
    {
        public string Key, Label;
        public long BytesIn, BytesOut, PktsIn, PktsOut;
        public int Flows;
        public HashSet<string> Distinct = new HashSet<string>();
        public Dictionary<string, long> Sub = new Dictionary<string, long>();
        public Image Icon;
        public long Bytes { get { return BytesIn + BytesOut; } }
        public string TopSub(int n)
        {
            return string.Join(", ", Sub.OrderByDescending(kv => kv.Value).Take(n).Select(kv => kv.Key));
        }
        public void Add(Flow f, string distinct, string sub)
        {
            BytesIn += f.BytesIn; BytesOut += f.BytesOut; PktsIn += f.PktsIn; PktsOut += f.PktsOut; Flows++;
            if (distinct != null) Distinct.Add(distinct);
            if (sub != null) { long v; Sub.TryGetValue(sub, out v); Sub[sub] = v + f.Bytes; }
        }
        public void AddTotals(Totals t)
        {
            BytesIn += t.BytesIn; BytesOut += t.BytesOut; PktsIn += t.PktsIn; PktsOut += t.PktsOut; Flows += t.Flows;
            Distinct.UnionWith(t.Distinct);
            foreach (var kv in t.Sub) { long v; Sub.TryGetValue(kv.Key, out v); Sub[kv.Key] = v + kv.Value; }
        }
    }

    /// <summary>Maps sockets to owning processes using the OS connection tables.</summary>
    class ProcessResolver
    {
        public const int MaxTries = 12;
        Dictionary<string, int> map = new Dictionary<string, int>();
        readonly ConcurrentDictionary<int, ProcInfo> procs = new ConcurrentDictionary<int, ProcInfo>();
        readonly Dictionary<string, Image> icons = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        DateTime lastProcPurge = DateTime.UtcNow;

        public void Refresh()
        {
            var m = new Dictionary<string, int>(4096);
            ReadTcp(Native.AF_INET, m);
            ReadTcp(Native.AF_INET6, m);
            ReadUdp(Native.AF_INET, m);
            ReadUdp(Native.AF_INET6, m);
            map = m;
            if ((DateTime.UtcNow - lastProcPurge).TotalMinutes > 2)
            {
                lastProcPurge = DateTime.UtcNow;
                var live = new HashSet<int>(m.Values);
                foreach (var pid in procs.Keys.ToList()) if (!live.Contains(pid)) { ProcInfo x; procs.TryRemove(pid, out x); }
            }
        }

        static byte[] GetTable(bool tcp, int af)
        {
            int size = 0;
            uint r = tcp ? Native.GetExtendedTcpTable(IntPtr.Zero, ref size, false, af, Native.TCP_TABLE_OWNER_PID_ALL, 0)
                         : Native.GetExtendedUdpTable(IntPtr.Zero, ref size, false, af, Native.UDP_TABLE_OWNER_PID, 0);
            for (int attempt = 0; attempt < 3; attempt++)
            {
                size += 4096;
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    r = tcp ? Native.GetExtendedTcpTable(buf, ref size, false, af, Native.TCP_TABLE_OWNER_PID_ALL, 0)
                            : Native.GetExtendedUdpTable(buf, ref size, false, af, Native.UDP_TABLE_OWNER_PID, 0);
                    if (r == 0)
                    {
                        var b = new byte[size];
                        Marshal.Copy(buf, b, 0, size);
                        return b;
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            return null;
        }

        static int Port(byte[] b, int o) { return (b[o] << 8) | b[o + 1]; }
        static int U32(byte[] b, int o) { return BitConverter.ToInt32(b, o); }

        static void ReadTcp(int af, Dictionary<string, int> m)
        {
            byte[] b = GetTable(true, af);
            if (b == null) return;
            int n = U32(b, 0);
            int rowSize = af == Native.AF_INET ? 24 : 56;
            for (int i = 0; i < n; i++)
            {
                int o = 4 + i * rowSize;
                if (o + rowSize > b.Length) break;
                Addr la, ra; int lp, rp, pid;
                if (af == Native.AF_INET)
                {
                    la = Addr.FromV4(b, o + 4); lp = Port(b, o + 8); ra = Addr.FromV4(b, o + 12); rp = Port(b, o + 16); pid = U32(b, o + 20);
                }
                else
                {
                    la = Addr.FromV6(b, o); lp = Port(b, o + 20); ra = Addr.FromV6(b, o + 24); rp = Port(b, o + 44); pid = U32(b, o + 52);
                }
                if (pid == 0) continue; // TIME_WAIT rows have no owner
                m["T" + lp + "|" + ra.Hi + ":" + ra.Lo + "|" + rp] = pid;
                string any = "T" + lp;
                if (!m.ContainsKey(any) || rp == 0) m[any] = pid;
            }
        }

        static void ReadUdp(int af, Dictionary<string, int> m)
        {
            byte[] b = GetTable(false, af);
            if (b == null) return;
            int n = U32(b, 0);
            int rowSize = af == Native.AF_INET ? 12 : 28;
            for (int i = 0; i < n; i++)
            {
                int o = 4 + i * rowSize;
                if (o + rowSize > b.Length) break;
                int lp, pid;
                if (af == Native.AF_INET) { lp = Port(b, o + 4); pid = U32(b, o + 8); }
                else { lp = Port(b, o + 20); pid = U32(b, o + 24); }
                m["U" + lp] = pid;
            }
        }

        public int Lookup(Flow f)
        {
            var m = map;
            int pid;
            if (f.Proto == 6)
            {
                Addr r = f.Key.Remote;
                if (m.TryGetValue("T" + f.LocalPort + "|" + r.Hi + ":" + r.Lo + "|" + f.RemotePort, out pid)) return pid;
                // IPv4 connections may be listed on a dual-stack socket as IPv4-mapped (same Addr form), already covered.
                if (m.TryGetValue("T" + f.LocalPort, out pid)) return pid;
            }
            else if (f.Proto == 17)
            {
                if (m.TryGetValue("U" + f.LocalPort, out pid)) return pid;
            }
            return -1;
        }

        public ProcInfo Info(int pid)
        {
            ProcInfo p;
            if (procs.TryGetValue(pid, out p)) return p;
            p = new ProcInfo { Pid = pid };
            if (pid == 0) p.Name = "System Idle";
            else if (pid == 4) p.Name = "System";
            else
            {
                p.Path = Native.ProcessPath(pid);
                if (p.Path != null) p.Name = System.IO.Path.GetFileName(p.Path);
                else
                {
                    try { p.Name = Process.GetProcessById(pid).ProcessName + ".exe"; }
                    catch { p.Name = "PID " + pid; }
                }
                if (p.Name.Equals("svchost.exe", StringComparison.OrdinalIgnoreCase)) p.Service = ServicesFor(pid);
                if (p.Path != null) p.Icon = IconFor(p.Path);
            }
            procs[pid] = p;
            return p;
        }

        static string ServicesFor(int pid)
        {
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT Name FROM Win32_Service WHERE ProcessId = " + pid))
                {
                    var names = new List<string>();
                    foreach (ManagementObject o in s.Get()) names.Add((string)o["Name"]);
                    if (names.Count == 0) return null;
                    names.Sort(StringComparer.OrdinalIgnoreCase);
                    return names.Count <= 2 ? string.Join(", ", names) : names[0] + " +" + (names.Count - 1);
                }
            }
            catch { return null; }
        }

        Image IconFor(string path)
        {
            lock (icons)
            {
                Image img;
                if (icons.TryGetValue(path, out img)) return img;
                try
                {
                    using (var ico = Icon.ExtractAssociatedIcon(path))
                    using (var big = ico.ToBitmap())
                    {
                        var bmp = new Bitmap(16, 16);
                        using (var g = Graphics.FromImage(bmp))
                        {
                            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                            g.DrawImage(big, 0, 0, 16, 16);
                        }
                        img = bmp;
                    }
                }
                catch { img = null; }
                icons[path] = img;
                return img;
            }
        }
    }

    /// <summary>Collects every packet into per-connection flows.</summary>
    class Aggregator
    {
        public readonly object Sync = new object();
        readonly Dictionary<FlowKey, Flow> flows = new Dictionary<FlowKey, Flow>();
        readonly List<Flow> order = new List<Flow>();
        public readonly ConcurrentDictionary<Addr, string> DnsNames = new ConcurrentDictionary<Addr, string>();
        public readonly GeoService Geo;
        public readonly AutoResetEvent NewFlow = new AutoResetEvent(false);

        public long TotalIn, TotalOut, PktIn, PktOut, TcpIn, TcpOut;
        long secIn, secOut;
        public const int HistLen = 180;
        public readonly double[] HistIn = new double[HistLen], HistOut = new double[HistLen];
        public int HistPos;
        public double RateIn, RateOut;
        DateTime lastTick = DateTime.UtcNow;
        public DateTime Started = DateTime.Now;

        // Totals of flows dropped from memory so country/app/category stats stay complete.
        public readonly Dictionary<string, Totals> RetiredCountry = new Dictionary<string, Totals>();
        public readonly Dictionary<string, Totals> RetiredApp = new Dictionary<string, Totals>();
        public readonly Dictionary<string, Totals> RetiredCat = new Dictionary<string, Totals>();
        public int MaxFlows = 20000;

        public Aggregator(GeoService geo) { Geo = geo; }

        public void OnPacket(bool outgoing, Addr local, Addr remote, byte proto, int lport, int rport, int length,
                             int tcpFlags, byte[] buf, int payOff, int payLen)
        {
            Flow f;
            bool created = false;
            var key = new FlowKey { Local = local, Remote = remote, Proto = proto, Ports = (lport << 16) | rport };
            lock (Sync)
            {
                if (!flows.TryGetValue(key, out f))
                {
                    f = new Flow
                    {
                        Key = key, LocalIP = local.ToIP(), RemoteIP = remote.ToIP(), LocalPort = lport, RemotePort = rport, Proto = proto,
                        First = DateTime.Now
                    };
                    if (proto == 6)
                    {
                        if ((tcpFlags & 0x12) == 0x02) f.Initiator = outgoing ? 'O' : 'I';
                        else if ((tcpFlags & 0x12) == 0x12) f.Initiator = outgoing ? 'I' : 'O';
                    }
                    else if (proto == 17) f.Initiator = outgoing || (lport >= 49152 && rport < 49152 && !local.IsLocalScope) ? 'O' : 'I'; // first packet inbound on an ephemeral port = reply to us
                    if (f.Initiator == '?' && proto == 6) f.Initiator = (lport >= 49152 || lport > rport) ? 'O' : 'I';
                    f.Geo = Geo.Lookup(remote);
                    f.Asn = Geo.LookupAsn(remote);
                    string dn;
                    if (DnsNames.TryGetValue(remote, out dn)) { f.Host = dn; f.HostSource = "DNS"; }
                    f.Service = Classifier.Service(proto, lport, rport, f.Initiator);
                    flows[key] = f;
                    order.Add(f);
                    created = true;
                }
                if (outgoing) { f.BytesOut += length; f.PktsOut++; TotalOut += length; PktOut++; secOut += length; }
                else { f.BytesIn += length; f.PktsIn++; TotalIn += length; PktIn++; secIn += length; }
                f.Last = DateTime.Now;
                if (proto == 6) { if (outgoing) TcpOut++; else TcpIn++; }
                if (proto == 6 && (tcpFlags & 0x05) != 0) f.Closed = true;
                else if (proto == 6 && (tcpFlags & 0x02) != 0) f.Closed = false;

                if (payLen > 0 && f.Inspected < 6 && f.HostSource != "SNI" && f.HostSource != "HTTP")
                    InspectPayload(f, outgoing, buf, payOff, payLen);
            }
            if (created) NewFlow.Set();

            if (!outgoing && proto == 17 && rport == 53 && payLen > 12)
                Inspect.ParseDnsResponse(buf, payOff, payLen, OnDnsAnswer);
        }

        void OnDnsAnswer(Addr ip, string name)
        {
            DnsNames[ip] = name;
        }

        void InspectPayload(Flow f, bool outgoing, byte[] b, int off, int len)
        {
            if (!outgoing) return;
            f.Inspected++;
            string host = null, src = null;
            if (f.Proto == 6)
            {
                if (f.TlsBuf != null)
                {
                    int n = Math.Min(len, f.TlsBuf.Length - f.TlsLen);
                    Buffer.BlockCopy(b, off, f.TlsBuf, f.TlsLen, n);
                    f.TlsLen += n;
                    host = Inspect.ParseClientHelloSni(f.TlsBuf, 5, f.TlsLen - 5);
                    if (host != null || f.TlsLen >= f.TlsBuf.Length) f.TlsBuf = null;
                    src = "SNI";
                }
                else
                {
                    int rec = Inspect.TlsRecordLength(b, off, len);
                    if (rec > 0)
                    {
                        host = Inspect.ParseClientHelloSni(b, off + 5, len - 5);
                        src = "SNI";
                        if (host == null && rec > len && rec < 16384)
                        {
                            // ClientHello split across segments (common with post-quantum key shares)
                            f.TlsBuf = new byte[rec];
                            Buffer.BlockCopy(b, off, f.TlsBuf, 0, len);
                            f.TlsLen = len;
                        }
                    }
                    else if (Inspect.LooksLikeHttpRequest(b, off, len))
                    {
                        host = Inspect.ParseHttpHost(b, off, len);
                        src = "HTTP";
                    }
                    else if (f.Inspected >= 2) f.Inspected = 99; // not TLS/HTTP; stop looking
                }
            }
            else if (f.Proto == 17 && f.RemotePort == 443)
            {
                if (f.Quic == null) f.Quic = new QuicState();
                if (++f.Quic.Packets > 5) { f.Quic = null; f.Inspected = 99; return; }
                host = Inspect.FeedQuicInitial(f.Quic, b, off, len);
                src = "QUIC SNI";
                if (host != null) f.Quic = null;
            }
            else f.Inspected = 99;

            IPAddress lit;
            if (host != null && IPAddress.TryParse(host.Trim('[', ']'), out lit)) host = null;
            if (host != null && host.Length > 0 && host.Length < 256)
            {
                f.Host = host;
                f.HostSource = src == "QUIC SNI" ? "SNI" : src;
                f.NeedsClassify = true;
                f.Inspected = 99;
            }
        }

        public List<Flow> Snapshot()
        {
            lock (Sync) return new List<Flow>(order);
        }

        public void Reset()
        {
            lock (Sync)
            {
                flows.Clear(); order.Clear();
                TotalIn = TotalOut = PktIn = PktOut = 0;
                Array.Clear(HistIn, 0, HistLen); Array.Clear(HistOut, 0, HistLen);
                RetiredApp.Clear(); RetiredCat.Clear(); RetiredCountry.Clear();
                Started = DateTime.Now;
            }
        }

        /// <summary>Call once per second: computes rates, history and prunes old flows.</summary>
        public void Tick()
        {
            lock (Sync)
            {
                var now = DateTime.UtcNow;
                double dt = Math.Max(0.2, (now - lastTick).TotalSeconds);
                lastTick = now;
                RateIn = secIn / dt; RateOut = secOut / dt;
                secIn = secOut = 0;
                HistPos = (HistPos + 1) % HistLen;
                HistIn[HistPos] = RateIn; HistOut[HistPos] = RateOut;
                foreach (var f in order)
                {
                    f.RateIn = (f.BytesIn - f.PrevIn) / dt;
                    f.RateOut = (f.BytesOut - f.PrevOut) / dt;
                    f.PrevIn = f.BytesIn; f.PrevOut = f.BytesOut;
                }
                if (order.Count > MaxFlows)
                {
                    var cutoff = DateTime.Now.AddMinutes(-2);
                    var victims = order.Where(x => x.Last < cutoff).OrderBy(x => x.Last).Take(order.Count - MaxFlows * 9 / 10).ToList();
                    var gone = new HashSet<Flow>(victims);
                    foreach (var f in victims)
                    {
                        flows.Remove(f.Key);
                        Retire(RetiredCountry, f.Geo.CountryCode, f.Geo.CountryName, f, f.RemoteIP.ToString(), f.AppKey);
                        Retire(RetiredApp, f.AppKey, f.AppKey, f, f.Geo.CountryCode, f.Category);
                        Retire(RetiredCat, f.Category ?? Classifier.Other, f.Category ?? Classifier.Other, f, f.RemoteIP.ToString(), f.AppKey);
                    }
                    order.RemoveAll(gone.Contains);
                }
            }
        }

        static void Retire(Dictionary<string, Totals> d, string key, string label, Flow f, string distinct, string sub)
        {
            Totals t;
            if (!d.TryGetValue(key, out t)) { t = new Totals { Key = key, Label = label }; d[key] = t; }
            t.Add(f, distinct, sub);
        }
    }

    /// <summary>Background worker: attributes flows to processes, attaches DNS names, classifies, optional reverse DNS.</summary>
    class Enricher
    {
        readonly Aggregator agg;
        public readonly ProcessResolver Procs = new ProcessResolver();
        public volatile bool ReverseDns;
        Thread thread;
        volatile bool stop;
        int ptrInFlight;

        readonly EtwNetwork etw;
        public Enricher(Aggregator a, EtwNetwork etw) { agg = a; this.etw = etw; }

        public void Start()
        {
            thread = new Thread(Run) { IsBackground = true, Name = "enricher", Priority = ThreadPriority.BelowNormal };
            thread.Start();
        }

        public void Stop() { stop = true; }

        void Run()
        {
            DateTime lastRefresh = DateTime.MinValue, lastPrune = DateTime.UtcNow;
            while (!stop)
            {
                agg.NewFlow.WaitOne(400);
                try
                {
                    if (etw != null)
                    {
                        int npid;
                        while (etw.NewPids.TryDequeue(out npid)) Procs.Info(npid); // name it while the process is still alive
                        if ((DateTime.UtcNow - lastPrune).TotalSeconds > 30) { etw.Prune(); lastPrune = DateTime.UtcNow; }
                    }
                    var all = agg.Snapshot();
                    var pending = all.Where(f => f.Proc == null && f.ProcTries < ProcessResolver.MaxTries && (f.Proto == 6 || f.Proto == 17)).ToList();
                    if (pending.Count > 0 || (DateTime.UtcNow - lastRefresh).TotalSeconds > 5)
                    {
                        Procs.Refresh();
                        lastRefresh = DateTime.UtcNow;
                    }
                    foreach (var f in pending)
                    {
                        int pid = etw != null ? etw.Lookup(f.Key) : -1;
                        if (pid < 0) pid = Procs.Lookup(f);
                        if (pid >= 0) { f.Proc = Procs.Info(pid); f.NeedsClassify = true; }
                        else if ((DateTime.Now - f.First).TotalSeconds > 8) { f.ProcTries = ProcessResolver.MaxTries; f.NeedsClassify = true; }
                    }
                    foreach (var f in all)
                    {
                        if (f.Proto != 6 && f.Proto != 17 && f.Proc == null && f.ProcTries < ProcessResolver.MaxTries)
                        {
                            f.ProcTries = ProcessResolver.MaxTries;
                            f.Proc = Procs.Info(4); // ICMP/IGMP are handled by the kernel
                        }
                        if (f.Host == null)
                        {
                            string dn;
                            if (agg.DnsNames.TryGetValue(f.Key.Remote, out dn)) { f.Host = dn; f.HostSource = "DNS"; f.NeedsClassify = true; }
                            else if (ReverseDns && !f.PtrTried && !f.Geo.IsLocal && ptrInFlight < 8)
                            {
                                f.PtrTried = true;
                                StartPtr(f);
                            }
                        }
                        if (f.NeedsClassify)
                        {
                            f.NeedsClassify = false;
                            f.Category = Classifier.Category(f);
                        }
                    }
                }
                catch (Exception ex) { Debug.WriteLine(ex); }
                Thread.Sleep(100);
            }
        }

        void StartPtr(Flow f)
        {
            Interlocked.Increment(ref ptrInFlight);
            var ip = f.RemoteIP;
            Dns.BeginGetHostEntry(ip, ar =>
            {
                try
                {
                    var e = Dns.EndGetHostEntry(ar);
                    if (f.Host == null && !string.IsNullOrEmpty(e.HostName) && e.HostName != ip.ToString())
                    {
                        f.Host = e.HostName.ToLowerInvariant();
                        f.HostSource = "Reverse DNS";
                        f.NeedsClassify = true;
                    }
                }
                catch { }
                finally { Interlocked.Decrement(ref ptrInFlight); }
            }, null);
        }
    }

    /// <summary>
    /// Captures every IP packet in and out of this machine using Windows raw sockets (SIO_RCVALL).
    /// Needs administrator rights; no driver install required.
    /// </summary>
    class RawCapture
    {
        class Listener
        {
            public string Iface;
            public IPAddress Bound;
            public Socket Sock;
            public Thread Thread;
            public volatile bool Stop;
            public long Packets, Bad;
            public int Faults;
            public string Sample;
        }

        readonly Aggregator agg;
        readonly List<Listener> listeners = new List<Listener>();
        volatile HashSet<Addr> locals = new HashSet<Addr>();
        public volatile string LastError;
        public long Dropped;
        static readonly object V6InitLock = new object();
        System.Threading.Timer rebindTimer;

        public RawCapture(Aggregator a) { agg = a; }

        public int ActiveInterfaces { get { lock (listeners) return listeners.Select(l => l.Iface).Distinct().Count(); } }
        public string Diag() { lock (listeners) return string.Join("\n", listeners.Select(l => l.Iface + " " + l.Bound + " pkts=" + l.Packets + " sample=" + l.Sample)); }

        public bool IsLocal(Addr a) { return locals.Contains(a); }

        public string[] InterfaceNames { get { lock (listeners) return listeners.Select(l => l.Iface).Distinct().ToArray(); } }

        public void Start()
        {
            Rebind();
            NetworkChange.NetworkAddressChanged += (s, e) =>
            {
                if (rebindTimer != null) rebindTimer.Dispose();
                rebindTimer = new System.Threading.Timer(_ => Rebind(), null, 1500, Timeout.Infinite);
            };
        }

        public void StopAll()
        {
            lock (listeners)
            {
                foreach (var l in listeners) Close(l);
                listeners.Clear();
            }
        }

        void Close(Listener l)
        {
            l.Stop = true;
            try { l.Sock.Close(); } catch { }
        }

        public void Rebind()
        {
            var wanted = new List<KeyValuePair<string, IPAddress>>();
            var loc = new HashSet<Addr>();
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                IPInterfaceProperties props;
                try { props = ni.GetIPProperties(); } catch { continue; }
                IPAddress v4 = null, v6 = null;
                foreach (var ua in props.UnicastAddresses)
                {
                    var a = ua.Address;
                    loc.Add(Addr.FromIP(a));
                    if (a.AddressFamily == AddressFamily.InterNetwork && v4 == null) v4 = a;
                    else if (a.AddressFamily == AddressFamily.InterNetworkV6)
                    {
                        // Prefer a global address; fall back to link-local.
                        if (v6 == null || (v6.IsIPv6LinkLocal && !a.IsIPv6LinkLocal)) v6 = a;
                    }
                }
                // One socket per interface and family: SIO_RCVALL already sees all traffic on the interface,
                // binding more addresses would count packets twice.
                if (v4 != null) wanted.Add(new KeyValuePair<string, IPAddress>(ni.Name, v4));
                if (v6 != null) wanted.Add(new KeyValuePair<string, IPAddress>(ni.Name, v6));
            }
            locals = loc;

            lock (listeners)
            {
                foreach (var l in listeners.ToList())
                {
                    if (!wanted.Any(w => w.Value.Equals(l.Bound)) || l.Thread == null || !l.Thread.IsAlive)
                    {
                        Close(l);
                        listeners.Remove(l);
                    }
                }
                foreach (var w in wanted)
                {
                    if (listeners.Any(x => x.Bound.Equals(w.Value))) continue;
                    var nl = Open(w.Key, w.Value);
                    if (nl != null) listeners.Add(nl);
                }
            }
        }

        Listener Open(string iface, IPAddress ip)
        {
            Socket s = null;
            try
            {
                bool v6 = ip.AddressFamily == AddressFamily.InterNetworkV6;
                // Windows only delivers IPv6 to protocol 0 raw sockets, and strips the IPv6 header.
                s = new Socket(ip.AddressFamily, SocketType.Raw, ProtocolType.IP);
                s.ReceiveBufferSize = 8 * 1024 * 1024;
                s.Bind(new IPEndPoint(ip, 0));
                if (!v6) s.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.HeaderIncluded, true);
                else s.SetSocketOption(SocketOptionLevel.IPv6, SocketOptionName.PacketInformation, true);
                s.IOControl(IOControlCode.ReceiveAll, BitConverter.GetBytes(1), new byte[4]);
                var l = new Listener { Iface = iface, Bound = ip, Sock = s };
                l.Thread = new Thread(() => Loop(l)) { IsBackground = true, Name = "capture " + ip, Priority = ThreadPriority.AboveNormal };
                l.Thread.Start();
                return l;
            }
            catch (Exception ex)
            {
                LastError = iface + " (" + ip + "): " + ex.Message;
                if (s != null) try { s.Close(); } catch { }
                return null;
            }
        }

        void Loop(Listener l)
        {
            var buf = new byte[65536 + 64];
            if (l.Bound.AddressFamily == AddressFamily.InterNetworkV6)
            {
                // Initialise ReceiveMessageFrom on one thread at a time (see the catch below).
                lock (V6InitLock)
                {
                    try
                    {
                        l.Sock.ReceiveTimeout = 300;
                        EndPoint ep = new IPEndPoint(IPAddress.IPv6Any, 0);
                        SocketFlags sf = SocketFlags.None;
                        IPPacketInformation pi;
                        int n0 = l.Sock.ReceiveMessageFrom(buf, 0, buf.Length, ref sf, ref ep, out pi);
                        if (n0 > 0) { l.Packets++; HandleV6(buf, n0, ((IPEndPoint)ep).Address, pi.Address); }
                    }
                    catch { }
                    try { l.Sock.ReceiveTimeout = 0; } catch { }
                }
            }
            while (!l.Stop)
            {
                int n;
                IPAddress v6src = null, v6dst = null;
                try
                {
                    if (l.Bound.AddressFamily == AddressFamily.InterNetwork) n = l.Sock.Receive(buf, 0, buf.Length, SocketFlags.None);
                    else
                    {
                        EndPoint ep = new IPEndPoint(IPAddress.IPv6Any, 0);
                        SocketFlags sf = SocketFlags.None;
                        IPPacketInformation pi;
                        n = l.Sock.ReceiveMessageFrom(buf, 0, buf.Length, ref sf, ref ep, out pi);
                        v6src = ((IPEndPoint)ep).Address;
                        v6dst = pi.Address;
                    }
                }
                catch (SocketException ex)
                {
                    if (l.Stop) return;
                    if (ex.SocketErrorCode == SocketError.MessageSize) { Interlocked.Increment(ref Dropped); continue; }
                    LastError = l.Iface + ": " + ex.Message;
                    return;
                }
                catch (ObjectDisposedException) { return; }
                catch (Exception ex)
                {
                    // .NET Framework's ReceiveMessageFrom can throw NullReferenceException while it lazily
                    // initialises WSARecvMsg on several threads at once. Retry rather than let the thread die.
                    if (l.Stop) return;
                    if (++l.Faults > 50) { LastError = l.Iface + ": " + ex.Message; return; }
                    Thread.Sleep(20);
                    continue;
                }
                l.Faults = 0;
                if (n <= 0) continue;
                l.Packets++;
                if (l.Sample == null) l.Sample = n + ":" + BitConverter.ToString(buf, 0, Math.Min(24, n)) + (v6src != null ? " " + v6src + " -> " + v6dst : "");
                try { if (v6src == null) Handle(buf, n); else HandleV6(buf, n, v6src, v6dst); } catch (Exception ex) { Debug.WriteLine(ex); }
            }
        }

        void Handle(byte[] b, int n)
        {
            int ver = b[0] >> 4;
            Addr src, dst;
            int proto, l4, total;
            if (ver == 4)
            {
                if (n < 20) return;
                int ihl = (b[0] & 15) * 4;
                total = (b[2] << 8) | b[3];
                if (total == 0 || total < n) total = n; // TSO / offloaded segments report 0
                proto = b[9];
                src = Addr.FromV4(b, 12);
                dst = Addr.FromV4(b, 16);
                int frag = ((b[6] & 0x1F) << 8) | b[7];
                l4 = frag != 0 ? -1 : ihl;
            }
            else if (ver == 6)
            {
                if (n < 40) return;
                int plen = (b[4] << 8) | b[5];
                total = plen == 0 ? n : 40 + plen;
                if (total < n) total = n;
                proto = b[6];
                src = Addr.FromV6(b, 8);
                dst = Addr.FromV6(b, 24);
                l4 = 40;
                // skip extension headers
                for (int guard = 0; guard < 8 && l4 + 8 <= n; guard++)
                {
                    if (proto == 0 || proto == 43 || proto == 60) { proto = b[l4]; l4 += (b[l4 + 1] + 1) * 8; }
                    else if (proto == 44) { int fo = ((b[l4 + 2] << 8) | b[l4 + 3]) >> 3; proto = b[l4]; l4 = fo != 0 ? -1 : l4 + 8; if (l4 < 0) break; }
                    else if (proto == 51) { proto = b[l4]; l4 += (b[l4 + 1] + 2) * 4; }
                    else break;
                }
            }
            else return;
            Deliver(b, n, ver, src, dst, proto, l4, total);
        }

        /// <summary>IPv6 packet whose header was stripped by Windows: addresses come from the socket API,
        /// the transport protocol is recognised from the transport header itself.</summary>
        void HandleV6(byte[] b, int n, IPAddress srcIp, IPAddress dstIp)
        {
            if (dstIp == null || dstIp.Equals(IPAddress.IPv6Any)) return;
            Addr src = Addr.FromIP(srcIp), dst = Addr.FromIP(dstIp);
            int proto = GuessProto(b, n);
            Deliver(b, n, 6, src, dst, proto, proto == 0 ? -1 : 0, n + 40);
        }

        static int GuessProto(byte[] b, int n)
        {
            if (n >= 8 && ((b[4] << 8) | b[5]) == n) return 17; // UDP length field matches exactly
            bool tcp = n >= 20 && (b[12] >> 4) >= 5 && (b[12] >> 4) * 4 <= n && (b[13] & 0x12) != 0 && (b[13] & 0xC0) == 0;
            int ty = b[0];
            bool icmp = n >= 4 && b[1] == 0 && ((ty >= 1 && ty <= 4) || (ty >= 128 && ty <= 143));
            if (tcp && !icmp) return 6;
            if (icmp && !tcp) return 58;
            if (tcp) return 6;
            return 0;
        }

        void Deliver(byte[] b, int n, int ver, Addr src, Addr dst, int proto, int l4, int total)
        {
            var loc = locals;
            bool sl = loc.Contains(src), dl = loc.Contains(dst);
            bool outgoing;
            if (sl) outgoing = true;
            else if (dl) outgoing = false;
            else if (dst.IsLocalScope && dst.IsMulticast) outgoing = false;
            else return; // not ours (promiscuous noise)
            if (sl && dl) return; // traffic between our own addresses never leaves the machine

            Addr local = outgoing ? src : dst, remote = outgoing ? dst : src;
            int sport = 0, dport = 0, flags = 0, payOff = 0, payLen = 0;
            if (l4 >= 0 && l4 < n)
            {
                if (proto == 6 && l4 + 20 <= n)
                {
                    sport = (b[l4] << 8) | b[l4 + 1];
                    dport = (b[l4 + 2] << 8) | b[l4 + 3];
                    int doff = (b[l4 + 12] >> 4) * 4;
                    flags = b[l4 + 13];
                    payOff = l4 + doff;
                    int ipEnd = ver == 4 && l4 > 0 ? Math.Min(n, (b[2] << 8) | b[3]) : n;
                    if (ipEnd == 0) ipEnd = n;
                    payLen = Math.Max(0, ipEnd - payOff);
                }
                else if (proto == 17 && l4 + 8 <= n)
                {
                    sport = (b[l4] << 8) | b[l4 + 1];
                    dport = (b[l4 + 2] << 8) | b[l4 + 3];
                    payOff = l4 + 8;
                    payLen = Math.Max(0, Math.Min(n, l4 + ((b[l4 + 4] << 8) | b[l4 + 5])) - payOff);
                }
            }
            int lport = outgoing ? sport : dport, rport = outgoing ? dport : sport;
            agg.OnPacket(outgoing, local, remote, (byte)proto, lport, rport, total, flags, b, payOff, payLen);
        }
    }
}
