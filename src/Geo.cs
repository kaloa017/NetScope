using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Net;
using System.Text;

namespace NetScope
{
    /// <summary>Compact, hashable IP address (IPv4 stored as IPv4-mapped IPv6).</summary>
    struct Addr : IEquatable<Addr>
    {
        public ulong Hi, Lo;

        public static Addr FromV4(byte[] b, int off)
        {
            Addr a;
            a.Hi = 0;
            a.Lo = 0x0000FFFF00000000UL | ((ulong)b[off] << 24) | ((ulong)b[off + 1] << 16) | ((ulong)b[off + 2] << 8) | b[off + 3];
            return a;
        }

        public static Addr FromV6(byte[] b, int off)
        {
            Addr a;
            a.Hi = BE64(b, off);
            a.Lo = BE64(b, off + 8);
            // Treat IPv4-mapped IPv6 the same as IPv4
            return a;
        }

        public static Addr FromIP(IPAddress ip)
        {
            byte[] b = ip.GetAddressBytes();
            return b.Length == 4 ? FromV4(b, 0) : FromV6(b, 0);
        }

        static ulong BE64(byte[] b, int o)
        {
            ulong v = 0;
            for (int i = 0; i < 8; i++) v = (v << 8) | b[o + i];
            return v;
        }

        public bool IsV4 { get { return Hi == 0 && (Lo >> 32) == 0xFFFF; } }
        public uint V4 { get { return (uint)Lo; } }

        public IPAddress ToIP()
        {
            if (IsV4)
            {
                uint v = V4;
                return new IPAddress(new byte[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v });
            }
            var b = new byte[16];
            for (int i = 0; i < 8; i++) { b[i] = (byte)(Hi >> (56 - 8 * i)); b[8 + i] = (byte)(Lo >> (56 - 8 * i)); }
            return new IPAddress(b);
        }

        /// <summary>Private, link-local, loopback, multicast or otherwise non-routable.</summary>
        public bool IsLocalScope
        {
            get
            {
                if (IsV4)
                {
                    uint v = V4;
                    byte a = (byte)(v >> 24), b = (byte)(v >> 16);
                    if (a == 10 || a == 127 || a == 0) return true;
                    if (a == 172 && b >= 16 && b <= 31) return true;
                    if (a == 192 && b == 168) return true;
                    if (a == 169 && b == 254) return true;
                    if (a == 100 && b >= 64 && b <= 127) return true; // carrier-grade NAT
                    if (a >= 224) return true; // multicast + reserved + broadcast
                    return false;
                }
                ushort top = (ushort)(Hi >> 48);
                if ((top & 0xFFC0) == 0xFE80) return true; // link-local
                if ((top & 0xFE00) == 0xFC00) return true; // unique local
                if ((top & 0xFF00) == 0xFF00) return true; // multicast
                if (Hi == 0 && (Lo == 1 || Lo == 0)) return true;
                return false;
            }
        }

        public bool IsMulticast
        {
            get
            {
                if (IsV4) { uint v = V4; return (v >> 28) == 0xE || v == 0xFFFFFFFF || (v & 0xFF) == 0xFF; }
                return (Hi >> 56) == 0xFF;
            }
        }

        public bool Equals(Addr o) { return Hi == o.Hi && Lo == o.Lo; }
        public override bool Equals(object o) { return o is Addr && Equals((Addr)o); }
        public override int GetHashCode() { unchecked { ulong h = Hi * 0x9E3779B97F4A7C15UL ^ Lo; return (int)(h ^ (h >> 32)); } }
        public override string ToString() { return ToIP().ToString(); }
    }

    class GeoInfo
    {
        public string CountryCode = "??", CountryName = "Unknown", City = "", Region = "", Continent = "";
        public double Lat = double.NaN, Lon = double.NaN;
        public bool HasLocation { get { return !double.IsNaN(Lat); } }
        public bool IsLocal;
        public string Place
        {
            get
            {
                if (City.Length > 0 && Region.Length > 0 && Region != City) return City + ", " + Region;
                return City.Length > 0 ? City : Region;
            }
        }
    }

    class AsnInfo
    {
        public long Number;
        public string Org = "";
        public override string ToString() { return Number > 0 ? "AS" + Number + " " + Org : Org; }
    }

    /// <summary>Minimal MaxMind DB (.mmdb) reader over a memory-mapped file.</summary>
    unsafe sealed class MaxMindReader : IDisposable
    {
        readonly MemoryMappedFile mmf;
        readonly MemoryMappedViewAccessor view;
        readonly byte* p;
        readonly long length;
        readonly long nodeCount, treeSize, dataStart;
        readonly int recordSize, ipVersion;
        readonly long ipv4Start;
        public readonly Dictionary<string, object> Metadata;
        public readonly DateTime BuildDate;
        public readonly string DatabaseType;

        static readonly byte[] Marker = { 0xAB, 0xCD, 0xEF, (byte)'M', (byte)'a', (byte)'x', (byte)'M', (byte)'i', (byte)'n', (byte)'d', (byte)'.', (byte)'c', (byte)'o', (byte)'m' };

        public MaxMindReader(string path)
        {
            var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            length = fs.Length;
            mmf = MemoryMappedFile.CreateFromFile(fs, null, 0, MemoryMappedFileAccess.Read, null, HandleInheritability.None, false);
            view = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            byte* b = null;
            view.SafeMemoryMappedViewHandle.AcquirePointer(ref b);
            p = b + view.PointerOffset;

            long metaStart = -1;
            long stop = Math.Max(0, length - 128 * 1024);
            for (long i = length - Marker.Length; i >= stop; i--)
            {
                bool ok = true;
                for (int j = 0; j < Marker.Length; j++) if (p[i + j] != Marker[j]) { ok = false; break; }
                if (ok) { metaStart = i + Marker.Length; break; }
            }
            if (metaStart < 0) throw new InvalidDataException("Not a MaxMind DB file: " + path);

            long pos = metaStart;
            Metadata = (Dictionary<string, object>)Decode(ref pos, metaStart);
            nodeCount = Convert.ToInt64(Metadata["node_count"]);
            recordSize = Convert.ToInt32(Metadata["record_size"]);
            ipVersion = Convert.ToInt32(Metadata["ip_version"]);
            DatabaseType = Metadata.ContainsKey("database_type") ? (string)Metadata["database_type"] : "";
            if (Metadata.ContainsKey("build_epoch"))
                BuildDate = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(Convert.ToDouble(Metadata["build_epoch"]));
            treeSize = (recordSize * 2 / 8) * nodeCount;
            dataStart = treeSize + 16;

            long node = 0;
            if (ipVersion == 6)
                for (int i = 0; i < 96 && node < nodeCount; i++) node = ReadNode(node, 0);
            ipv4Start = node;
        }

        long ReadNode(long node, int bit)
        {
            byte* b;
            switch (recordSize)
            {
                case 24:
                    b = p + node * 6 + bit * 3;
                    return (b[0] << 16) | (b[1] << 8) | b[2];
                case 28:
                    b = p + node * 7;
                    if (bit == 0) return ((long)(b[3] & 0xF0) << 20) | ((long)b[0] << 16) | ((long)b[1] << 8) | b[2];
                    return ((long)(b[3] & 0x0F) << 24) | ((long)b[4] << 16) | ((long)b[5] << 8) | b[6];
                case 32:
                    b = p + node * 8 + bit * 4;
                    return ((long)b[0] << 24) | ((long)b[1] << 16) | ((long)b[2] << 8) | b[3];
            }
            throw new InvalidDataException("Unsupported record size " + recordSize);
        }

        public object Lookup(IPAddress ip)
        {
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            byte[] a = ip.GetAddressBytes();
            if (a.Length == 16 && ipVersion == 4) return null;
            long node = a.Length == 4 ? ipv4Start : 0;
            int bits = a.Length * 8;
            for (int i = 0; i < bits && node < nodeCount; i++)
            {
                int bit = (a[i >> 3] >> (7 - (i & 7))) & 1;
                node = ReadNode(node, bit);
            }
            if (node <= nodeCount) return null; // == nodeCount means "no data"
            long pos = treeSize + (node - nodeCount); // = dataStart + (node - nodeCount - 16)
            if (pos >= length) return null;
            return Decode(ref pos, dataStart);
        }

        object Decode(ref long pos, long baseOff)
        {
            int ctrl = p[pos++];
            int type = ctrl >> 5;
            if (type == 1)
            {
                int ss = (ctrl >> 3) & 3;
                long v = ctrl & 7, ptr;
                if (ss == 0) { ptr = (v << 8) | p[pos]; pos += 1; }
                else if (ss == 1) { ptr = ((v << 16) | ((long)p[pos] << 8) | p[pos + 1]) + 2048; pos += 2; }
                else if (ss == 2) { ptr = ((v << 24) | ((long)p[pos] << 16) | ((long)p[pos + 1] << 8) | p[pos + 2]) + 526336; pos += 3; }
                else { ptr = ((long)p[pos] << 24) | ((long)p[pos + 1] << 16) | ((long)p[pos + 2] << 8) | p[pos + 3]; pos += 4; }
                long q = baseOff + ptr;
                return Decode(ref q, baseOff);
            }
            if (type == 0) type = 7 + p[pos++];
            long size = ctrl & 31;
            if (size == 29) size = 29 + p[pos++];
            else if (size == 30) { size = 285 + ((p[pos] << 8) | p[pos + 1]); pos += 2; }
            else if (size == 31) { size = 65821 + ((p[pos] << 16) | (p[pos + 1] << 8) | p[pos + 2]); pos += 3; }

            switch (type)
            {
                case 2:
                    {
                        string s = size == 0 ? "" : Encoding.UTF8.GetString(p + pos, (int)size);
                        pos += size;
                        return s;
                    }
                case 3:
                    {
                        ulong u = ReadUInt(ref pos, 8);
                        return BitConverter.Int64BitsToDouble((long)u);
                    }
                case 15:
                    {
                        uint u = (uint)ReadUInt(ref pos, 4);
                        return (double)BitConverter.ToSingle(BitConverter.GetBytes(u), 0);
                    }
                case 4:
                    {
                        var bytes = new byte[size];
                        for (int i = 0; i < size; i++) bytes[i] = p[pos + i];
                        pos += size;
                        return bytes;
                    }
                case 5:
                case 6:
                case 9:
                    return (long)ReadUInt(ref pos, (int)size);
                case 10:
                    {
                        // uint128: keep low 64 bits
                        ulong lo = 0;
                        for (int i = 0; i < size; i++) lo = (lo << 8) | p[pos + i];
                        pos += size;
                        return (long)lo;
                    }
                case 8:
                    {
                        uint u = (uint)ReadUInt(ref pos, (int)size);
                        return (long)(int)u;
                    }
                case 7:
                    {
                        var map = new Dictionary<string, object>((int)size);
                        for (long i = 0; i < size; i++)
                        {
                            string key = (string)Decode(ref pos, baseOff);
                            map[key] = Decode(ref pos, baseOff);
                        }
                        return map;
                    }
                case 11:
                    {
                        var list = new List<object>((int)size);
                        for (long i = 0; i < size; i++) list.Add(Decode(ref pos, baseOff));
                        return list;
                    }
                case 14:
                    return size != 0;
                case 12:
                case 13:
                    return null;
            }
            throw new InvalidDataException("Unknown MMDB type " + type);
        }

        ulong ReadUInt(ref long pos, int size)
        {
            ulong v = 0;
            for (int i = 0; i < size; i++) v = (v << 8) | p[pos + i];
            pos += size;
            return v;
        }

        public void Dispose()
        {
            view.SafeMemoryMappedViewHandle.ReleasePointer();
            view.Dispose();
            mmf.Dispose();
        }
    }

    /// <summary>IP → location / network owner, with caching. Uses DB-IP Lite databases (CC BY 4.0).</summary>
    class GeoService
    {
        MaxMindReader city, asn;
        readonly ConcurrentDictionary<Addr, GeoInfo> geoCache = new ConcurrentDictionary<Addr, GeoInfo>();
        readonly ConcurrentDictionary<Addr, AsnInfo> asnCache = new ConcurrentDictionary<Addr, AsnInfo>();
        public string DataDir;
        public string Status = "";
        public bool HasCity { get { return city != null; } }

        public static readonly GeoInfo LocalGeo = new GeoInfo { CountryCode = "LAN", CountryName = "Local network", IsLocal = true };
        public static readonly GeoInfo MulticastGeo = new GeoInfo { CountryCode = "LAN", CountryName = "Local network", City = "Multicast/broadcast", IsLocal = true };

        public GeoService(string dataDir)
        {
            DataDir = dataDir;
            Load();
        }

        public void Load()
        {
            lock (this)
            {
                try
                {
                    string c = FindDb("city");
                    string a = FindDb("asn");
                    var oldC = city; var oldA = asn;
                    city = c != null ? new MaxMindReader(c) : null;
                    asn = a != null ? new MaxMindReader(a) : null;
                    geoCache.Clear(); asnCache.Clear();
                    if (oldC != null) oldC.Dispose();
                    if (oldA != null) oldA.Dispose();
                    Status = city != null ? "DB-IP Lite " + city.BuildDate.ToString("yyyy-MM") : "No GeoIP database";
                }
                catch (Exception ex)
                {
                    city = null; asn = null;
                    Status = "GeoIP error: " + ex.Message;
                }
            }
        }

        string FindDb(string kind)
        {
            if (!Directory.Exists(DataDir)) return null;
            foreach (var f in Directory.GetFiles(DataDir, "*.mmdb"))
            {
                string n = Path.GetFileName(f).ToLowerInvariant();
                if (n.Contains(kind)) return f;
            }
            return null;
        }

        public GeoInfo Lookup(Addr a)
        {
            if (a.IsLocalScope) return a.IsMulticast ? MulticastGeo : LocalGeo;
            GeoInfo g;
            if (geoCache.TryGetValue(a, out g)) return g;
            g = new GeoInfo();
            var db = city;
            if (db != null)
            {
                try
                {
                    var rec = db.Lookup(a.ToIP()) as Dictionary<string, object>;
                    if (rec != null) Fill(g, rec);
                }
                catch { }
            }
            geoCache[a] = g;
            return g;
        }

        public AsnInfo LookupAsn(Addr a)
        {
            if (a.IsLocalScope) return null;
            AsnInfo r;
            if (asnCache.TryGetValue(a, out r)) return r;
            r = new AsnInfo();
            var db = asn;
            if (db != null)
            {
                try
                {
                    var rec = db.Lookup(a.ToIP()) as Dictionary<string, object>;
                    if (rec != null)
                    {
                        object v;
                        if (rec.TryGetValue("autonomous_system_number", out v)) r.Number = Convert.ToInt64(v);
                        if (rec.TryGetValue("autonomous_system_organization", out v)) r.Org = (string)v;
                    }
                }
                catch { }
            }
            asnCache[a] = r;
            return r;
        }

        static void Fill(GeoInfo g, Dictionary<string, object> rec)
        {
            var country = Get(rec, "country");
            if (country != null)
            {
                g.CountryCode = Str(country, "iso_code") ?? "??";
                g.CountryName = Name(country) ?? g.CountryCode;
            }
            var cont = Get(rec, "continent");
            if (cont != null) g.Continent = Name(cont) ?? "";
            var c = Get(rec, "city");
            if (c != null) g.City = Name(c) ?? "";
            object subs;
            if (rec.TryGetValue("subdivisions", out subs))
            {
                var list = subs as List<object>;
                if (list != null && list.Count > 0) g.Region = Name(list[0] as Dictionary<string, object>) ?? "";
            }
            var loc = Get(rec, "location");
            if (loc != null)
            {
                object la, lo;
                if (loc.TryGetValue("latitude", out la) && loc.TryGetValue("longitude", out lo))
                {
                    g.Lat = Convert.ToDouble(la);
                    g.Lon = Convert.ToDouble(lo);
                }
            }
        }

        static Dictionary<string, object> Get(Dictionary<string, object> d, string k)
        {
            object v;
            return d != null && d.TryGetValue(k, out v) ? v as Dictionary<string, object> : null;
        }

        static string Str(Dictionary<string, object> d, string k)
        {
            object v;
            return d != null && d.TryGetValue(k, out v) ? v as string : null;
        }

        static string Name(Dictionary<string, object> d)
        {
            var names = Get(d, "names");
            return Str(names, "en");
        }
    }
}
