using System;
using System.Security.Cryptography;
using System.Text;

namespace NetScope
{
    /// <summary>Payload inspectors that recover the real hostname behind a connection.</summary>
    static class Inspect
    {
        // ---------------------------------------------------------------- DNS

        public delegate void DnsAnswer(Addr ip, string name);

        /// <summary>Parses a DNS response and reports every A/AAAA answer mapped to the queried name.</summary>
        public static void ParseDnsResponse(byte[] b, int off, int len, DnsAnswer onAnswer)
        {
            try
            {
                int end = off + len;
                if (len < 12) return;
                if ((b[off + 2] & 0x80) == 0) return; // not a response
                if ((b[off + 3] & 0x0F) != 0) return; // rcode != NOERROR
                int qd = (b[off + 4] << 8) | b[off + 5];
                int an = (b[off + 6] << 8) | b[off + 7];
                if (qd != 1 || an == 0) return;
                int pos = off + 12;
                string qname = ReadName(b, off, end, ref pos);
                if (qname == null) return;
                pos += 4;
                for (int i = 0; i < an && pos < end; i++)
                {
                    if (ReadName(b, off, end, ref pos) == null) return;
                    if (pos + 10 > end) return;
                    int type = (b[pos] << 8) | b[pos + 1];
                    int rdlen = (b[pos + 8] << 8) | b[pos + 9];
                    pos += 10;
                    if (pos + rdlen > end) return;
                    if (type == 1 && rdlen == 4) onAnswer(Addr.FromV4(b, pos), qname);
                    else if (type == 28 && rdlen == 16) onAnswer(Addr.FromV6(b, pos), qname);
                    pos += rdlen;
                }
            }
            catch (IndexOutOfRangeException) { }
        }

        static string ReadName(byte[] b, int msg, int end, ref int pos)
        {
            var sb = new StringBuilder();
            int p = pos, jumps = 0;
            bool jumped = false;
            while (true)
            {
                if (p >= end) return null;
                int l = b[p];
                if (l == 0) { p++; break; }
                if ((l & 0xC0) == 0xC0)
                {
                    if (p + 1 >= end) return null;
                    int target = msg + (((l & 0x3F) << 8) | b[p + 1]);
                    if (!jumped) pos = p + 2;
                    jumped = true;
                    if (++jumps > 20 || target >= end) return null;
                    p = target;
                    continue;
                }
                if (p + 1 + l > end) return null;
                if (sb.Length > 0) sb.Append('.');
                for (int i = 0; i < l; i++) sb.Append((char)b[p + 1 + i]);
                p += 1 + l;
            }
            if (!jumped) pos = p;
            return sb.ToString().ToLowerInvariant();
        }

        // ---------------------------------------------------------------- HTTP

        public static bool LooksLikeHttpRequest(byte[] b, int off, int len)
        {
            if (len < 16) return false;
            string m = Encoding.ASCII.GetString(b, off, Math.Min(8, len));
            return m.StartsWith("GET ") || m.StartsWith("POST ") || m.StartsWith("HEAD ") || m.StartsWith("PUT ")
                || m.StartsWith("DELETE ") || m.StartsWith("OPTIONS") || m.StartsWith("PATCH ") || m.StartsWith("CONNECT ");
        }

        public static string ParseHttpHost(byte[] b, int off, int len)
        {
            int n = Math.Min(len, 2048);
            string s = Encoding.ASCII.GetString(b, off, n);
            int i = s.IndexOf("\r\nHost:", StringComparison.OrdinalIgnoreCase);
            if (i < 0) return null;
            int st = i + 7;
            int e = s.IndexOf("\r\n", st, StringComparison.Ordinal);
            if (e < 0) return null;
            string h = s.Substring(st, e - st).Trim();
            int colon = h.LastIndexOf(':');
            if (colon > 0 && h.IndexOf(']') < colon && !h.StartsWith("[")) h = h.Substring(0, colon);
            return h.Length > 0 ? h.ToLowerInvariant() : null;
        }

        // ---------------------------------------------------------------- TLS

        /// <summary>Total TLS record length if the buffer starts with a handshake record, else -1.</summary>
        public static int TlsRecordLength(byte[] b, int off, int len)
        {
            if (len < 6 || b[off] != 0x16 || b[off + 1] != 0x03 || b[off + 5] != 0x01) return -1;
            return 5 + ((b[off + 3] << 8) | b[off + 4]);
        }

        /// <summary>Extracts SNI from a TLS ClientHello handshake message (starting at the handshake type byte).</summary>
        public static string ParseClientHelloSni(byte[] b, int off, int len)
        {
            try
            {
                int end = off + len;
                if (len < 4 || b[off] != 0x01) return null;
                int p = off + 4;            // handshake header
                p += 2 + 32;                // version + random
                if (p >= end) return null;
                p += 1 + b[p];              // session id
                if (p + 2 > end) return null;
                p += 2 + ((b[p] << 8) | b[p + 1]); // cipher suites
                if (p >= end) return null;
                p += 1 + b[p];              // compression
                if (p + 2 > end) return null;
                int extEnd = p + 2 + ((b[p] << 8) | b[p + 1]);
                p += 2;
                if (extEnd > end) extEnd = end;
                while (p + 4 <= extEnd)
                {
                    int type = (b[p] << 8) | b[p + 1];
                    int elen = (b[p + 2] << 8) | b[p + 3];
                    p += 4;
                    if (type == 0)
                    {
                        if (p + elen > end || elen < 5) return null;
                        int q = p + 2;
                        if (b[q] != 0) return null;
                        int nlen = (b[q + 1] << 8) | b[q + 2];
                        if (q + 3 + nlen > end) return null;
                        return Encoding.ASCII.GetString(b, q + 3, nlen).ToLowerInvariant();
                    }
                    p += elen;
                }
            }
            catch (IndexOutOfRangeException) { }
            return null;
        }

        // ---------------------------------------------------------------- QUIC

        static readonly byte[] SaltV1 = Hex("38762cf7f55934b34d179ae6a4c80cadccbb7f0a");
        static readonly byte[] SaltV2 = Hex("0dede3def700a6db819381be6e269dcbf9bd2ed9");

        static byte[] Hex(string s)
        {
            var r = new byte[s.Length / 2];
            for (int i = 0; i < r.Length; i++) r[i] = Convert.ToByte(s.Substring(i * 2, 2), 16);
            return r;
        }

        static byte[] HkdfExpandLabel(byte[] secret, string label, int length)
        {
            byte[] full = Encoding.ASCII.GetBytes("tls13 " + label);
            var info = new byte[2 + 1 + full.Length + 1 + 1];
            info[0] = (byte)(length >> 8); info[1] = (byte)length;
            info[2] = (byte)full.Length;
            Buffer.BlockCopy(full, 0, info, 3, full.Length);
            info[3 + full.Length] = 0;
            info[info.Length - 1] = 1; // counter T(1)
            using (var h = new HMACSHA256(secret))
            {
                byte[] t = h.ComputeHash(info);
                var r = new byte[length];
                Buffer.BlockCopy(t, 0, r, 0, length);
                return r;
            }
        }


        /// <summary>Checks the QUIC Initial key schedule against RFC 9001 Appendix A.</summary>
        public static string SelfTestQuic()
        {
            var sb = new StringBuilder();
            byte[] dcid = Hex("8394c8f03e515708");
            byte[] initial;
            using (var h = new HMACSHA256(SaltV1)) initial = h.ComputeHash(dcid);
            byte[] client = HkdfExpandLabel(initial, "client in", 32);
            Check(sb, "client_initial_secret", client, "c00cf151ca5be075ed0ebfb5c80323c42d6b7db67881289af4008f1f6c357aea");
            Check(sb, "key", HkdfExpandLabel(client, "quic key", 16), "1f369613dd76d5467730efcbe3b1a22d");
            Check(sb, "iv", HkdfExpandLabel(client, "quic iv", 12), "fa044b2f42a3fd3b46fb255c");
            byte[] hp = HkdfExpandLabel(client, "quic hp", 16);
            Check(sb, "hp", hp, "9f50449e04a0e810283a1e9933adedd2");
            var mask = new byte[16];
            AesEcb(hp, Hex("d1b1c98dd7689fb8ec11d242b123dc9b"), 0, mask, 0);
            var m5 = new byte[5]; Buffer.BlockCopy(mask, 0, m5, 0, 5);
            Check(sb, "hp mask", m5, "437b9aec36");
            return sb.ToString();
        }

        static void Check(StringBuilder sb, string name, byte[] got, string want)
        {
            string g = BitConverter.ToString(got).Replace("-", "").ToLowerInvariant();
            sb.AppendLine((g == want ? "PASS " : "FAIL ") + name + " " + g);
        }
        static long ReadVarint(byte[] b, ref int p, int end)
        {
            if (p >= end) return -1;
            int prefix = b[p] >> 6;
            int n = 1 << prefix;
            if (p + n > end) return -1;
            long v = b[p] & 0x3F;
            for (int i = 1; i < n; i++) v = (v << 8) | b[p + i];
            p += n;
            return v;
        }

        static void AesEcb(byte[] key, byte[] input, int inOff, byte[] output, int outOff)
        {
            using (var aes = new AesManaged())
            {
                aes.Mode = CipherMode.ECB; aes.Padding = PaddingMode.None; aes.Key = key;
                using (var enc = aes.CreateEncryptor()) enc.TransformBlock(input, inOff, 16, output, outOff);
            }
        }

        /// <summary>
        /// Decrypts a client QUIC Initial packet (keys are derived from the public Destination Connection ID,
        /// RFC 9001 §5.2) and feeds its CRYPTO frames into the flow's reassembly buffer.
        /// Returns the SNI once the ClientHello is complete enough to read it.
        /// </summary>
        public static string FeedQuicInitial(QuicState st, byte[] b, int off, int len)
        {
            try
            {
                int end = off + len;
                int p = off;
                byte b0 = b[p];
                if ((b0 & 0x80) == 0 || len < 1200 - 64) return null; // client Initials are padded to >= 1200
                uint version = (uint)((b[p + 1] << 24) | (b[p + 2] << 16) | (b[p + 3] << 8) | b[p + 4]);
                byte[] salt; string pre;
                int ptype = (b0 & 0x30) >> 4;
                if (version == 1) { salt = SaltV1; pre = "quic "; if (ptype != 0) return null; }
                else if (version == 0x6b3343cf) { salt = SaltV2; pre = "quicv2 "; if (ptype != 1) return null; }
                else return null;
                p += 5;
                int dcidLen = b[p++];
                if (dcidLen > 20 || p + dcidLen > end) return null;
                var dcid = new byte[dcidLen];
                Buffer.BlockCopy(b, p, dcid, 0, dcidLen);
                p += dcidLen;
                int scidLen = b[p++];
                p += scidLen;
                long tokenLen = ReadVarint(b, ref p, end);
                if (tokenLen < 0) return null;
                p += (int)tokenLen;
                long plen = ReadVarint(b, ref p, end);
                if (plen < 20 || p + plen > end) return null;
                int pnOff = p;

                byte[] initial;
                using (var h = new HMACSHA256(salt)) initial = h.ComputeHash(dcid);
                byte[] client = HkdfExpandLabel(initial, "client in", 32);
                byte[] key = HkdfExpandLabel(client, pre + "key", 16);
                byte[] iv = HkdfExpandLabel(client, pre + "iv", 12);
                byte[] hp = HkdfExpandLabel(client, pre + "hp", 16);

                var mask = new byte[16];
                AesEcb(hp, b, pnOff + 4, mask, 0);
                byte fb = (byte)(b0 ^ (mask[0] & 0x0F));
                int pnLen = (fb & 3) + 1;
                long pn = 0;
                for (int i = 0; i < pnLen; i++) pn = (pn << 8) | (byte)(b[pnOff + i] ^ mask[1 + i]);

                int ctOff = pnOff + pnLen;
                int ctLen = (int)plen - pnLen - 16;
                if (ctLen <= 0) return null;
                var nonce = new byte[12];
                Buffer.BlockCopy(iv, 0, nonce, 0, 12);
                for (int i = 0; i < 8; i++) nonce[11 - i] ^= (byte)(pn >> (8 * i));

                // AES-GCM decryption without tag check = AES-CTR starting at counter 2
                var plain = new byte[ctLen];
                var ctr = new byte[16];
                var ks = new byte[16];
                Buffer.BlockCopy(nonce, 0, ctr, 0, 12);
                using (var aes = new AesManaged())
                {
                    aes.Mode = CipherMode.ECB; aes.Padding = PaddingMode.None; aes.Key = key;
                    using (var enc = aes.CreateEncryptor())
                    {
                        uint counter = 2;
                        for (int i = 0; i < ctLen; i += 16)
                        {
                            ctr[12] = (byte)(counter >> 24); ctr[13] = (byte)(counter >> 16); ctr[14] = (byte)(counter >> 8); ctr[15] = (byte)counter;
                            enc.TransformBlock(ctr, 0, 16, ks, 0);
                            int n = Math.Min(16, ctLen - i);
                            for (int j = 0; j < n; j++) plain[i + j] = (byte)(b[ctOff + i + j] ^ ks[j]);
                            counter++;
                        }
                    }
                }

                // Walk frames, collect CRYPTO data
                int q = 0;
                while (q < plain.Length)
                {
                    long ft = ReadVarint(plain, ref q, plain.Length);
                    if (ft < 0) break;
                    if (ft == 0x00 || ft == 0x01) continue; // PADDING, PING
                    if (ft == 0x06)
                    {
                        long co = ReadVarint(plain, ref q, plain.Length);
                        long cl = ReadVarint(plain, ref q, plain.Length);
                        if (co < 0 || cl < 0 || q + cl > plain.Length) break;
                        st.Add((int)co, plain, q, (int)cl);
                        q += (int)cl;
                        continue;
                    }
                    if (ft == 0x02 || ft == 0x03)
                    {
                        ReadVarint(plain, ref q, plain.Length); ReadVarint(plain, ref q, plain.Length);
                        long rc = ReadVarint(plain, ref q, plain.Length);
                        ReadVarint(plain, ref q, plain.Length);
                        for (long i = 0; i < rc && q < plain.Length; i++) { ReadVarint(plain, ref q, plain.Length); ReadVarint(plain, ref q, plain.Length); }
                        if (ft == 0x03) { ReadVarint(plain, ref q, plain.Length); ReadVarint(plain, ref q, plain.Length); ReadVarint(plain, ref q, plain.Length); }
                        continue;
                    }
                    break;
                }
                return st.TrySni();
            }
            catch (IndexOutOfRangeException) { return null; }
            catch (CryptographicException) { return null; }
        }
    }

    /// <summary>Reassembly buffer for the QUIC CRYPTO stream (ClientHello is often split and reordered).</summary>
    class QuicState
    {
        public int Packets;
        readonly byte[] buf = new byte[8192];
        readonly bool[] have = new bool[8192];

        public void Add(int offset, byte[] src, int off, int len)
        {
            for (int i = 0; i < len; i++)
            {
                int o = offset + i;
                if (o >= buf.Length) break;
                buf[o] = src[off + i];
                have[o] = true;
            }
        }

        public string TrySni()
        {
            int contiguous = 0;
            while (contiguous < have.Length && have[contiguous]) contiguous++;
            if (contiguous < 4) return null;
            return Inspect.ParseClientHelloSni(buf, 0, contiguous);
        }
    }
}
