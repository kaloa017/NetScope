using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace NetScope
{
    /// <summary>
    /// Real-time consumer of the Microsoft-Windows-Kernel-Network ETW provider. Windows reports the owning
    /// process ID with every TCP/UDP send and receive, so even connections that last a few milliseconds
    /// are attributed to the right app (the socket tables alone can miss them).
    /// </summary>
    sealed class EtwNetwork
    {
        public struct Owner { public int Pid; public long Ticks; }

        const string SessionName = "NetScope-KernelNetwork";
        static readonly Guid Provider = new Guid("7DD42A49-5329-4832-8DFD-43D979153A88");

        public readonly ConcurrentDictionary<FlowKey, Owner> Owners = new ConcurrentDictionary<FlowKey, Owner>();
        public readonly ConcurrentQueue<int> NewPids = new ConcurrentQueue<int>();
        readonly HashSet<int> seenPids = new HashSet<int>();
        readonly Func<Addr, bool> isLocal;
        public volatile bool Running;
        public volatile string Error;
        public long Events;

        ulong session, trace;
        Thread thread;
        EventRecordCallback callback; // keep the delegate alive while ETW calls it

        public EtwNetwork(Func<Addr, bool> isLocal) { this.isLocal = isLocal; }

        // ------------------------------------------------------------------ native

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate void EventRecordCallback(IntPtr record);

        [StructLayout(LayoutKind.Sequential)]
        struct SYSTEMTIME { public ushort a, b, c, d, e, f, g, h; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct TIME_ZONE_INFORMATION
        {
            public int Bias;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string StandardName;
            public SYSTEMTIME StandardDate;
            public int StandardBias;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DaylightName;
            public SYSTEMTIME DaylightDate;
            public int DaylightBias;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct EVENT_TRACE_HEADER
        {
            public ushort Size; public byte HeaderType, MarkerFlags, Type, Level; public ushort Version;
            public uint ThreadId, ProcessId; public long TimeStamp; public Guid Guid; public uint KernelTime, UserTime;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct EVENT_TRACE
        {
            public EVENT_TRACE_HEADER Header; public uint InstanceId, ParentInstanceId; public Guid ParentGuid;
            public IntPtr MofData; public uint MofLength, ClientContext;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct TRACE_LOGFILE_HEADER
        {
            public uint BufferSize, VersionDetail, ProviderVersion, NumberOfProcessors;
            public long EndTime;
            public uint TimerResolution, MaximumFileSize, LogFileMode, BuffersWritten;
            public Guid LogInstanceGuid;
            public IntPtr LoggerName, LogFileName;
            public TIME_ZONE_INFORMATION TimeZone;
            public long BootTime, PerfFreq, StartTime;
            public uint ReservedFlags, BuffersLost;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct EVENT_TRACE_LOGFILE
        {
            [MarshalAs(UnmanagedType.LPWStr)] public string LogFileName;
            [MarshalAs(UnmanagedType.LPWStr)] public string LoggerName;
            public long CurrentTime;
            public uint BuffersRead;
            public uint ProcessTraceMode;
            public EVENT_TRACE CurrentEvent;
            public TRACE_LOGFILE_HEADER LogfileHeader;
            public IntPtr BufferCallback;
            public uint BufferSize, Filled, EventsLost;
            public EventRecordCallback EventRecordCallback;
            public uint IsKernelTrace;
            public IntPtr Context;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern uint StartTrace(out ulong handle, string name, IntPtr props);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern uint ControlTrace(ulong handle, string name, IntPtr props, uint code);

        [DllImport("advapi32.dll")]
        static extern uint EnableTraceEx2(ulong handle, ref Guid provider, uint control, byte level, ulong any, ulong all, uint timeout, IntPtr parameters);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern ulong OpenTrace(ref EVENT_TRACE_LOGFILE logfile);

        [DllImport("advapi32.dll")]
        static extern uint ProcessTrace(ulong[] handles, uint count, IntPtr start, IntPtr end);

        [DllImport("advapi32.dll")]
        static extern uint CloseTrace(ulong handle);

        const int PropsSize = 120; // sizeof(EVENT_TRACE_PROPERTIES) on 64-bit Windows

        static IntPtr NewProps()
        {
            int total = PropsSize + 2048;
            IntPtr p = Marshal.AllocHGlobal(total);
            for (int i = 0; i < total; i++) Marshal.WriteByte(p, i, 0);
            Marshal.WriteInt32(p, 0, total);            // Wnode.BufferSize
            Marshal.WriteInt32(p, 40, 1);               // Wnode.ClientContext = QPC
            Marshal.WriteInt32(p, 44, 0x00020000);      // Wnode.Flags = WNODE_FLAG_TRACED_GUID
            Marshal.WriteInt32(p, 48, 64);              // BufferSize (KB)
            Marshal.WriteInt32(p, 52, 4);               // MinimumBuffers
            Marshal.WriteInt32(p, 56, 32);              // MaximumBuffers
            Marshal.WriteInt32(p, 64, 0x00000100);      // LogFileMode = EVENT_TRACE_REAL_TIME_MODE
            Marshal.WriteInt32(p, 68, 1);               // FlushTimer (s)
            Marshal.WriteInt32(p, 116, PropsSize);      // LoggerNameOffset
            return p;
        }

        static void StopSession()
        {
            IntPtr p = NewProps();
            try { ControlTrace(0, SessionName, p, 1 /* EVENT_TRACE_CONTROL_STOP */); }
            finally { Marshal.FreeHGlobal(p); }
        }

        // ------------------------------------------------------------------ lifecycle

        public bool Start()
        {
            if (IntPtr.Size != 8) { Error = "needs 64-bit Windows"; return false; }
            try
            {
                StopSession(); // a previous run that crashed may have left it behind
                IntPtr props = NewProps();
                uint r;
                try { r = StartTrace(out session, SessionName, props); }
                finally { Marshal.FreeHGlobal(props); }
                if (r != 0) { Error = "StartTrace error " + r; return false; }

                var g = Provider;
                r = EnableTraceEx2(session, ref g, 1 /* ENABLE */, 4 /* info */, 0, 0, 0, IntPtr.Zero);
                if (r != 0) { Error = "EnableTraceEx2 error " + r; StopSession(); return false; }

                callback = OnEvent;
                var log = new EVENT_TRACE_LOGFILE
                {
                    LoggerName = SessionName,
                    ProcessTraceMode = 0x00000100 | 0x10000000, // REAL_TIME | EVENT_RECORD
                    EventRecordCallback = callback
                };
                trace = OpenTrace(ref log);
                if (trace == ulong.MaxValue) { Error = "OpenTrace error " + Marshal.GetLastWin32Error(); StopSession(); return false; }

                thread = new Thread(() =>
                {
                    Running = true;
                    try { ProcessTrace(new[] { trace }, 1, IntPtr.Zero, IntPtr.Zero); }
                    catch (Exception ex) { Error = ex.Message; }
                    Running = false;
                }) { IsBackground = true, Name = "etw network" };
                thread.Start();
                return true;
            }
            catch (Exception ex)
            {
                Error = ex.Message;
                return false;
            }
        }

        public void Stop()
        {
            try { if (trace != 0) CloseTrace(trace); } catch { }
            try { StopSession(); } catch { }
            Running = false;
        }

        // ------------------------------------------------------------------ events

        // EVENT_RECORD (x64): EventHeader.ProviderId @24, EventDescriptor.Id @40, UserDataLength @86, UserData @96
        unsafe void OnEvent(IntPtr rec)
        {
            try
            {
                byte* r = (byte*)rec;
                int id = *(ushort*)(r + 40);
                int len = *(ushort*)(r + 86);
                byte* d = *(byte**)(r + 96);
                if (d == null) return;

                bool v6;
                byte proto;
                switch (id)
                {
                    case 10: case 11: case 12: case 13: case 15: case 18: v6 = false; proto = 6; break;   // TCP IPv4: send, recv, connect, disconnect, accept, copy
                    case 26: case 27: case 28: case 29: case 31: case 34: v6 = true; proto = 6; break;    // TCP IPv6
                    case 42: case 43: v6 = false; proto = 17; break;                                      // UDP IPv4 send/recv
                    case 58: case 59: v6 = true; proto = 17; break;                                       // UDP IPv6 send/recv
                    default: return;
                }
                if (len < (v6 ? 44 : 20)) return;
                int pid = *(int*)d;
                if (pid <= 0) return;
                Addr da, sa;
                int dp, sp;
                if (!v6)
                {
                    da = V4(d + 8); sa = V4(d + 12);
                    dp = (d[16] << 8) | d[17]; sp = (d[18] << 8) | d[19];
                }
                else
                {
                    da = V6(d + 8); sa = V6(d + 24);
                    dp = (d[40] << 8) | d[41]; sp = (d[42] << 8) | d[43];
                }
                Interlocked.Increment(ref Events);

                Addr local, remote; int lp, rp;
                if (isLocal(sa)) { local = sa; lp = sp; remote = da; rp = dp; }
                else if (isLocal(da)) { local = da; lp = dp; remote = sa; rp = sp; }
                else return; // loopback or an address we are not capturing

                var key = new FlowKey { Local = local, Remote = remote, Proto = proto, Ports = (lp << 16) | rp };
                Owners[key] = new Owner { Pid = pid, Ticks = Environment.TickCount };
                lock (seenPids) if (seenPids.Add(pid)) NewPids.Enqueue(pid);
            }
            catch { }
        }

        static unsafe Addr V4(byte* p)
        {
            Addr a;
            a.Hi = 0;
            a.Lo = 0x0000FFFF00000000UL | ((ulong)p[0] << 24) | ((ulong)p[1] << 16) | ((ulong)p[2] << 8) | p[3];
            return a;
        }

        static unsafe Addr V6(byte* p)
        {
            Addr a;
            ulong hi = 0, lo = 0;
            for (int i = 0; i < 8; i++) { hi = (hi << 8) | p[i]; lo = (lo << 8) | p[8 + i]; }
            a.Hi = hi; a.Lo = lo;
            return a;
        }

        public int Lookup(FlowKey k)
        {
            Owner o;
            return Owners.TryGetValue(k, out o) ? o.Pid : -1;
        }

        /// <summary>Drops owners not seen for 3 minutes.</summary>
        public void Prune()
        {
            int now = Environment.TickCount;
            foreach (var kv in Owners)
                if (unchecked(now - (int)kv.Value.Ticks) > 180000) { Owner x; Owners.TryRemove(kv.Key, out x); }
            lock (seenPids) if (seenPids.Count > 5000) seenPids.Clear();
        }
    }
}
