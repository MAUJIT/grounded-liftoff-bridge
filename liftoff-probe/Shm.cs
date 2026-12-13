using System;
using System.IO;

namespace BridgeProbe
{
    /// <summary>Writer side of docs/protocol.md (v1). A plain shared-access file: Mono's MemoryMappedFile rejected the
    /// file-backed map in Liftoff, and a Lua reader only needs io.open. The seqlock (seq at both ends) lets readers
    /// reject torn reads.</summary>
    public sealed class Shm : IDisposable
    {
        public const int Size = 256;
        public const uint Magic = 0x47445242;
        public static readonly string Dir = Path.Combine(System.Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? Path.GetTempPath(), "grounded-liftoff-bridge");
        public static readonly string StatePath = Path.Combine(Dir, "state.bin");
        public static readonly string FlagPath = Path.Combine(Dir, "active.flag");

        readonly FileStream fs;
        readonly byte[] buf = new byte[Size];
        readonly MemoryStream ms;
        readonly BinaryWriter w;
        uint seq;

        public Shm()
        {
            Directory.CreateDirectory(Dir);
            fs = new FileStream(StatePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
            ms = new MemoryStream(buf);
            w = new BinaryWriter(ms);
            Flush(new Sample());
        }

        public struct Sample
        {
            public uint Flags; public double Time; public ulong Frame;
            public float CamX, CamY, CamZ, Pitch, Yaw, Roll, FovV;
            public float DX, DY, DZ, VX, VY, VZ, WX, WY, WZ, Mass;
        }

        public void Write(in Sample s) { Flush(s); }

        void Flush(in Sample s)
        {
            seq += 2;                       // always even: the whole block goes out in one write, seq at both ends
            ms.Position = 0;
            w.Write(Magic); w.Write(1u); w.Write(seq); w.Write(s.Flags);
            w.Write(s.Time); w.Write(s.Frame);
            w.Write(s.CamX); w.Write(s.CamY); w.Write(s.CamZ);
            w.Write(s.Pitch); w.Write(s.Yaw); w.Write(s.Roll); w.Write(s.FovV);
            w.Write(0f);
            w.Write(s.DX); w.Write(s.DY); w.Write(s.DZ);
            w.Write(s.VX); w.Write(s.VY); w.Write(s.VZ);
            w.Write(s.WX); w.Write(s.WY); w.Write(s.WZ);
            w.Write(s.Mass);
            ms.Position = 252; w.Write(seq);
            fs.Position = 0;
            fs.Write(buf, 0, Size);
            fs.Flush();
        }

        /// <summary>True if the Grounded mod touched the flag file in the last 3 s.</summary>
        public static bool BridgeActive()
        {
            try { var fi = new FileInfo(FlagPath); return fi.Exists && (DateTime.UtcNow - fi.LastWriteTimeUtc).TotalSeconds < 3.0; }
            catch { return false; }
        }

        public void Dispose() { w.Dispose(); fs.Dispose(); }
    }
}
